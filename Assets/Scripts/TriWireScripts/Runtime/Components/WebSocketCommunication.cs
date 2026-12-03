using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace TriWire
{
    [Serializable]
    public sealed class NetworkHeader { public string name; public string value; }

    [AddComponentMenu("TriWire/WebSocket 通信")]
    public sealed class WebSocketCommunication : TriWireComponent
    {
        [Header("WebSocket 客户端")]
        public bool connectOnOpen = true;
        public string url = "ws://127.0.0.1:19002/";
        public string subprotocol = "";
        [Tooltip("仅原生客户端支持自定义请求头；浏览器由浏览器管理请求头。")]
        public List<NetworkHeader> headers = new List<NetworkHeader>();
        public bool autoReconnect;
        [Min(0.1f)] public float reconnectDelaySeconds = 2;
        [Header("WebSocket 服务端（Windows / Android）")]
        public bool listen;
        public string bindAddress = "0.0.0.0";
        [Range(0, 65535)] public int listenPort = 19002;
        public string path = "/";
        [Tooltip("允许的浏览器 Origin，英文逗号分隔；空值表示不限制。")]
        public string allowedOrigins = "";
        [Tooltip("可选 PFX 证书文件的绝对路径；留空使用 ws，配置后使用 wss。")]
        public string certificatePath = "";
        public string certificatePassword = "";
        private bool wantsOpen, connecting;
        private string outgoingPeer;
        private float nextReconnect;
#if !UNITY_WEBGL || UNITY_EDITOR
        private WebSocketTransport transport;
        private System.Security.Cryptography.X509Certificates.X509Certificate2 certificate;
        public override bool IsRunning => transport != null && transport.IsRunning;
        public string[] PeerIds => transport?.PeerIds ?? Array.Empty<string>();
        public int ListeningPort => transport?.ListeningPort ?? 0;
#else
        private int browserSocket;
        private bool browserOpened;
        private float connectStarted;
        public override bool IsRunning => browserSocket != 0;
        public string[] PeerIds => browserOpened ? new[] { url } : Array.Empty<string>();
        public int ListeningPort => 0;
        [DllImport("__Internal")] private static extern int TW_WS_Create(string url, string protocol, int maximumBytes, int maximumBufferedBytes, int maximumMessages);
        [DllImport("__Internal")] private static extern int TW_WS_State(int id);
        [DllImport("__Internal")] private static extern int TW_WS_Error(int id, byte[] buffer, int capacity);
        [DllImport("__Internal")] private static extern int TW_WS_Peek(int id);
        [DllImport("__Internal")] private static extern int TW_WS_Kind(int id);
        [DllImport("__Internal")] private static extern int TW_WS_Pop(int id, byte[] buffer, int capacity);
        [DllImport("__Internal")] private static extern int TW_WS_Send(int id, byte[] buffer, int count, int kind);
        [DllImport("__Internal")] private static extern void TW_WS_Destroy(int id);
#endif
        public override void Open()
        {
            Close(); int version = BeginGeneration(); wantsOpen = true;
#if !UNITY_WEBGL || UNITY_EDITOR
            try
            {
                transport = new WebSocketTransport(MakeOptions());
                transport.MessageReceived += m => Received(version, m);
                transport.PeerConnected += p => Connected(version, p);
                transport.PeerDisconnected += p => { Disconnected(version, p); Post(version, () => { if (p == outgoingPeer) { outgoingPeer = null; nextReconnect = Time.unscaledTime + reconnectDelaySeconds; } }); };
                transport.Error += e => BackgroundError(version, e);
                if (listen)
                {
                    if (!string.IsNullOrEmpty(certificatePath)) certificate = new System.Security.Cryptography.X509Certificates.X509Certificate2(certificatePath, certificatePassword);
                    transport.Listen(bindAddress, listenPort, path, allowedOrigins, subprotocol, certificate);
                }
                if (connectOnOpen) Connect();
            }
            catch (Exception ex) { Close(); ReportError(ex.Message); }
#else
            try
            {
                MakeOptions();
                if (listen) ReportError("WebGL 不能作为 WebSocket 服务端监听端口。");
                if (headers.Count > 0) ReportError("浏览器 WebSocket 不支持自定义请求头，请使用子协议、Cookie 或应用层鉴权。");
                if (connectOnOpen) Connect();
            }
            catch (Exception ex) { Close(); ReportError(ex.Message); }
#endif
        }

        public async void Connect()
        {
            if (!wantsOpen || connecting || outgoingPeer != null) return;
            connecting = true;
#if !UNITY_WEBGL || UNITY_EDITOR
            var current = transport; int version = Generation;
            if (current == null) { connecting = false; return; }
            try
            {
                var requestHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in headers) requestHeaders[header.name] = header.value;
                string peer = await current.ConnectAsync(url, requestHeaders, subprotocol);
                if (current == transport && Array.IndexOf(current.PeerIds, peer) >= 0) outgoingPeer = peer;
            }
            catch (Exception ex) { BackgroundError(version, "WebSocket 连接失败：" + ex.Message); }
            finally { if (current == transport) { connecting = false; nextReconnect = Time.unscaledTime + Mathf.Max(0.1f, reconnectDelaySeconds); } }
#else
            try
            {
                if (browserSocket != 0) return;
                var uri = new Uri(url);
                if (uri.Scheme != "ws" && uri.Scheme != "wss") throw new ArgumentException("请输入 ws:// 或 wss:// 地址。");
                browserSocket = TW_WS_Create(url, subprotocol, maxMessageBytes, (int)Math.Min(int.MaxValue, (long)maxBufferedMiB * 1024 * 1024), maxPendingMessages);
                if (browserSocket <= 0) { browserSocket = 0; throw new InvalidOperationException("浏览器创建 WebSocket 失败。"); }
                connectStarted = Time.unscaledTime;
            }
            catch (Exception ex) { connecting = false; nextReconnect = Time.unscaledTime + Mathf.Max(0.1f, reconnectDelaySeconds); ReportError(ex.Message); }
            await System.Threading.Tasks.Task.CompletedTask;
#endif
        }
        public override bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
            try
            {
                bool sent;
#if !UNITY_WEBGL || UNITY_EDITOR
                sent = transport != null && transport.Send(data, peerId, kind);
#else
                if (data == null || data.Length > maxMessageBytes || (kind != MessageKind.Binary && kind != MessageKind.Text)) return false;
                if (peerId != null && peerId != url) return false;
                if (kind == MessageKind.Text) WireEncoding.StrictUtf8.GetCharCount(data);
                sent = browserOpened && TW_WS_Send(browserSocket, data, data.Length, (int)kind) == 1;
#endif
                if (sent) SentBytes += data.Length; return sent;
            }
            catch (Exception ex) { ReportError(ex.Message); return false; }
        }
        public int Broadcast(byte[] data, MessageKind kind = MessageKind.Binary)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try { int count = transport?.Broadcast(data, kind) ?? 0; SentBytes += (long)(data?.Length ?? 0) * count; return count; }
            catch (Exception ex) { ReportError(ex.Message); return 0; }
#else
            return Send(data, null, kind) ? 1 : 0;
#endif
        }
        public void Disconnect(string peerId)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            transport?.Disconnect(peerId);
#else
            if (peerId == url) { DestroyBrowserSocket(); connecting = false; outgoingPeer = null; nextReconnect = Time.unscaledTime + reconnectDelaySeconds; }
#endif
        }
        public override void Close()
        {
            wantsOpen = false; EndGeneration(); connecting = false; outgoingPeer = null;
#if !UNITY_WEBGL || UNITY_EDITOR
            var old = transport; transport = null; old?.Dispose(); certificate?.Dispose(); certificate = null;
#else
            DestroyBrowserSocket();
#endif
        }
#if UNITY_WEBGL && !UNITY_EDITOR
        private void DestroyBrowserSocket() { if (browserSocket != 0) TW_WS_Destroy(browserSocket); browserSocket = 0; browserOpened = false; }
        private void PollBrowser()
        {
            if (browserSocket == 0) return;
            int state = TW_WS_State(browserSocket); int version = Generation;
            if (state == 1 && !browserOpened) { browserOpened = true; connecting = false; outgoingPeer = url; Connected(version, url); }
            for (int i = 0; i < Mathf.Max(1, maxDispatchPerFrame); i++)
            {
                int length = TW_WS_Peek(browserSocket); if (length < 0) break;
                if (length > maxMessageBytes) { ReportError("浏览器 WebSocket 消息超过上限。"); DestroyBrowserSocket(); break; }
                var kind = (MessageKind)TW_WS_Kind(browserSocket); var bytes = new byte[length];
                TW_WS_Pop(browserSocket, bytes, bytes.Length); Received(version, new NetworkMessage(url, bytes, kind));
            }
            if (browserSocket == 0) return;
            if (state >= 2 || state < 0 || connecting && (Time.unscaledTime - connectStarted) * 1000 > connectTimeoutMs)
            {
                var error = new byte[2048]; int count = TW_WS_Error(browserSocket, error, error.Length);
                if (count > 0) ReportError(Encoding.UTF8.GetString(error, 0, count));
                else if (connecting) ReportError("WebSocket 连接失败或超时。");
                if (browserOpened) Disconnected(version, url);
                DestroyBrowserSocket(); connecting = false; outgoingPeer = null; nextReconnect = Time.unscaledTime + Mathf.Max(0.1f, reconnectDelaySeconds);
            }
        }
#endif
        protected override void Update()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            PollBrowser();
#endif
            base.Update();
            if (wantsOpen && autoReconnect && connectOnOpen && outgoingPeer == null && !connecting && Time.unscaledTime >= nextReconnect) Connect();
        }
    }
}
