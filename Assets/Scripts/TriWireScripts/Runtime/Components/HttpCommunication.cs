using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TriWire
{
    public sealed class HttpOperation
    {
        public int Id { get; }
        private readonly TaskCompletionSource<HttpResponse> source = new TaskCompletionSource<HttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action cancel;
        public Task<HttpResponse> Task => source.Task;
        public bool IsDone => source.Task.IsCompleted;
        public HttpResponse Response => IsDone ? source.Task.Result : null;
        internal HttpOperation(int id, Action cancel) { Id = id; this.cancel = cancel; }
        internal bool Complete(HttpResponse response) { cancel = null; return source.TrySetResult(response); }
        public void Cancel() => cancel?.Invoke();
    }

    [AddComponentMenu("TriWire/HTTP 通信")]
    public sealed class HttpCommunication : TriWireComponent
    {
        [Header("HTTP 客户端")]
        [Tooltip("Send / SendText 使用此地址发送 POST；也可以为每次请求指定地址。")]
        public string defaultUrl = "http://127.0.0.1:19003/";
        [Min(1)] public int requestTimeoutSeconds = 15;
        [Tooltip("默认请求头；WebGL 中仍受浏览器对请求头和跨域的限制。")]
        public List<NetworkHeader> headers = new List<NetworkHeader>();
        [Header("HTTP 服务端（Windows / Android）")]
        [Tooltip("监听外部 HTTP 请求，通过 RequestReceived 处理并响应。")]
        public bool listen;
        public string bindAddress = "0.0.0.0";
        [Range(0, 65535)] public int listenPort = 19003;
        [Min(256)] public int maxHeaderBytes = 16384;
        [Tooltip("请求完整处理时限；处理回调最多使用此值的一半，预留响应发送时间。")]
        [Min(1)] public int serverRequestTimeoutMs = 15000;
        [Tooltip("跨域允许的 Origin；* 允许无凭据跨域，空值不发送 CORS 响应头。")]
        public string allowedOrigin = "*";
        [Tooltip("可选 PFX 证书文件的绝对路径；留空使用 HTTP，配置后使用 HTTPS。")]
        public string certificatePath = "";
        public string certificatePassword = "";
        public event Action<HttpResponse> ResponseReceived;
        public event Action<HttpServerRequest> RequestReceived;
        private bool running;
        private int sequence;
        private readonly Dictionary<int, Job> active = new Dictionary<int, Job>();
        public override bool IsRunning => running;
        public int ActiveRequests => active.Count;
#if !UNITY_WEBGL || UNITY_EDITOR
        private HttpServerTransport server;
        private System.Security.Cryptography.X509Certificates.X509Certificate2 certificate;
        public int ListeningPort => server?.Port ?? 0;
#else
        public int ListeningPort => 0;
#endif
        private sealed class Job
        {
            public UnityWebRequest Request;
            public HttpOperation Operation;
            public Coroutine Coroutine;
        }

        public override void Open()
        {
            Close(); int version = BeginGeneration();
            try
            {
                var options = MakeOptions();
                if (requestTimeoutSeconds < 1) throw new ArgumentOutOfRangeException(nameof(requestTimeoutSeconds));
#if !UNITY_WEBGL || UNITY_EDITOR
                if (listen)
                {
                    if (!string.IsNullOrEmpty(certificatePath)) certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificatePath, certificatePassword);
                    server = new HttpServerTransport(bindAddress, listenPort, options, request => Post(version, () => {
                        if (request.IsCompleted) return;
                        try
                        {
                            if (RequestReceived == null) request.RespondText("Not Found", 404);
                            else RequestReceived.Invoke(request);
                        }
                        catch (Exception ex) { request.RespondText("Internal Server Error", 500); Debug.LogException(ex, this); }
                    }, request.Data.Length), maxHeaderBytes, serverRequestTimeoutMs, allowedOrigin, e => BackgroundError(version, e), certificate);
                }
#else
                if (listen) ReportError("WebGL 不能作为 HTTP 服务端监听端口，客户端请求仍可使用。");
#endif
                running = true;
            }
            catch (Exception ex) { Close(); ReportError(ex.Message); }
        }

        public HttpOperation Get(string url, Action<HttpResponse> completed = null) => Request("GET", url, null, null, completed);
        public HttpOperation PostText(string url, string text, Action<HttpResponse> completed = null) => Request("POST", url, Encoding.UTF8.GetBytes(text ?? ""), "text/plain; charset=utf-8", completed);
        public HttpOperation PostJson<T>(string url, T value, Action<HttpResponse> completed = null) => PostJsonString(url, JsonUtility.ToJson(value), completed);
        public HttpOperation PostJsonString(string url, string json, Action<HttpResponse> completed = null) => Request("POST", url, Encoding.UTF8.GetBytes(json ?? "null"), "application/json; charset=utf-8", completed);
        public HttpOperation PostBytes(string url, byte[] data, Action<HttpResponse> completed = null) => Request("POST", url, data, "application/octet-stream", completed);
        public Task<HttpResponse> GetAsync(string url) => Get(url).Task;
        public Task<HttpResponse> PostJsonAsync<T>(string url, T value) => PostJson(url, value).Task;

        public HttpOperation Request(string method, string url, byte[] body = null, string contentType = null,
            Action<HttpResponse> completed = null, IDictionary<string, string> requestHeaders = null)
        {
            if (!running) Open();
            int id = ++sequence;
            var operation = new HttpOperation(id, () => Cancel(id));
            UnityWebRequest request = null;
            try
            {
                if (!running || !isActiveAndEnabled) throw new InvalidOperationException("请在已启用的 HTTP 组件上发起请求。");
                if (active.Count >= maxPeers) throw new InvalidOperationException("HTTP 已达到并发请求数上限。");
                if ((long)(active.Count + 1) * maxMessageBytes > (long)maxBufferedMiB * 1024 * 1024) throw new InvalidOperationException("HTTP 接收缓存预算不足，请提高缓存或减少并发请求。");
                if (body != null && body.Length > maxMessageBytes) throw new ArgumentException("HTTP 请求体超过上限。");
                var uri = new Uri(url);
                if (uri.Scheme != "http" && uri.Scheme != "https") throw new ArgumentException("请输入 http:// 或 https:// 地址。");
                if (string.IsNullOrEmpty(method) || method.Any(c => c < 'A' || c > 'Z')) throw new ArgumentException("HTTP 方法请使用大写英文字母。");
                request = new UnityWebRequest(url, method) { timeout = requestTimeoutSeconds, redirectLimit = 8 };
                request.downloadHandler = new BoundedDownload(maxMessageBytes);
                if (body != null) request.uploadHandler = new UploadHandlerRaw((byte[])body.Clone());
                foreach (var header in headers) request.SetRequestHeader(header.name, header.value);
                if (requestHeaders != null) foreach (var header in requestHeaders) request.SetRequestHeader(header.Key, header.Value);
                if (!string.IsNullOrEmpty(contentType)) request.SetRequestHeader("Content-Type", contentType);
                var job = new Job { Request = request, Operation = operation };
                active.Add(id, job);
                SentBytes += body?.Length ?? 0;
                job.Coroutine = StartCoroutine(Perform(job, url, completed, Generation));
            }
            catch (Exception ex)
            {
                active.Remove(id); request?.Dispose();
                var response = new HttpResponse(0, null, null, ex.Message); operation.Complete(response);
                if (completed != null) { try { completed(response); } catch (Exception callbackError) { Debug.LogException(callbackError, this); } }
                ReportError(ex.Message);
            }
            return operation;
        }

        private IEnumerator Perform(Job job, string url, Action<HttpResponse> completed, int version)
        {
            // Yield once so StartCoroutine returns its handle before completion callbacks can run.
            yield return null;
            var request = job.Request;
            yield return request.SendWebRequest();
            var download = (BoundedDownload)request.downloadHandler;
            string error = download.LimitExceeded ? "HTTP 响应体超过配置上限。" : request.result == UnityWebRequest.Result.Success ? null : request.error;
            var response = new HttpResponse(request.responseCode, download.Bytes, request.GetResponseHeaders(), error);
            active.Remove(job.Operation.Id); request.Dispose();
            job.Operation.Complete(response);
            Post(version, () => {
                if (response.Error != null) ReportError(response.Error);
                ResponseReceived?.Invoke(response); completed?.Invoke(response);
            }, response.Data.Length);
            Received(version, new NetworkMessage(url, response.Data, MessageKind.Binary));
        }
        private void Cancel(int id)
        {
            if (!active.TryGetValue(id, out var job)) return;
            active.Remove(id);
            if (job.Coroutine != null) StopCoroutine(job.Coroutine);
            job.Request.Abort(); job.Request.Dispose(); job.Operation.Complete(new HttpResponse(0, null, null, "HTTP 请求已取消。"));
        }
        public override bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
            var operation = Request("POST", peerId ?? defaultUrl, data, kind == MessageKind.Text ? "text/plain; charset=utf-8" : "application/octet-stream");
            return !operation.IsDone || operation.Response.Error == null;
        }
        public override void Close()
        {
            running = false; EndGeneration(); foreach (int id in active.Keys.ToArray()) Cancel(id);
#if !UNITY_WEBGL || UNITY_EDITOR
            var old = server; server = null; old?.Dispose(); certificate?.Dispose(); certificate = null;
#endif
        }

        private sealed class BoundedDownload : DownloadHandlerScript
        {
            private readonly int maximum;
            private readonly MemoryStream buffer = new MemoryStream();
            public bool LimitExceeded { get; private set; }
            public byte[] Bytes => buffer.ToArray();
            public BoundedDownload(int maximum) : base(new byte[16384]) { this.maximum = maximum; }
            protected override bool ReceiveData(byte[] bytes, int length)
            {
                if (bytes == null || length == 0) return true;
                if (buffer.Length + length > maximum) { LimitExceeded = true; return false; }
                buffer.Write(bytes, 0, length); return true;
            }
            protected override byte[] GetData() => buffer.ToArray();
        }
    }
}
