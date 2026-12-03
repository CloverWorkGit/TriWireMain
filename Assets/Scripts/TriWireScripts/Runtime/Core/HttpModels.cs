using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;

namespace TriWire
{
    public sealed class HttpResponse
    {
        public long StatusCode { get; }
        public byte[] Data { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public string Error { get; }
        public bool IsSuccess => Error == null && StatusCode >= 200 && StatusCode < 300;
        public string Text => Encoding.UTF8.GetString(Data);
        public HttpResponse(long statusCode, byte[] data, IDictionary<string, string> headers, string error = null)
        {
            StatusCode = statusCode; Data = data ?? Array.Empty<byte>();
            Headers = new Dictionary<string, string>(headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase); Error = error;
        }
    }

    public sealed class HttpReply
    {
        public int StatusCode { get; }
        public byte[] Data { get; }
        public string ContentType { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public HttpReply(int statusCode, byte[] data, string contentType = "application/octet-stream", IDictionary<string, string> headers = null)
        {
            if (statusCode < 200 || statusCode > 599) throw new ArgumentOutOfRangeException(nameof(statusCode));
            StatusCode = statusCode; Data = data == null ? Array.Empty<byte>() : (byte[])data.Clone(); ContentType = contentType;
            Headers = new Dictionary<string, string>(headers ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        }
        public static HttpReply Text(string text, int statusCode = 200) => new HttpReply(statusCode, Encoding.UTF8.GetBytes(text ?? ""), "text/plain; charset=utf-8");
        public static HttpReply Json(string json, int statusCode = 200) => new HttpReply(statusCode, Encoding.UTF8.GetBytes(json ?? "null"), "application/json; charset=utf-8");
    }

    public sealed class HttpServerRequest
    {
        public string Method { get; }
        public string Path { get; }
        public string RemoteAddress { get; }
        public IReadOnlyDictionary<string, string> Headers { get; }
        public byte[] Data { get; }
        public string Text => Encoding.UTF8.GetString(Data);
        private readonly TaskCompletionSource<HttpReply> response = new TaskCompletionSource<HttpReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsCompleted => response.Task.IsCompleted;
        internal Task<HttpReply> ResponseTask => response.Task;
        internal HttpServerRequest(string method, string path, string remote, IDictionary<string, string> headers, byte[] data)
        {
            Method = method; Path = path; RemoteAddress = remote; Headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase); Data = data;
        }
        public bool Respond(HttpReply reply) => response.TrySetResult(reply ?? throw new ArgumentNullException(nameof(reply)));
        public bool RespondText(string text, int statusCode = 200) => Respond(HttpReply.Text(text, statusCode));
        public bool RespondJson(string json, int statusCode = 200) => Respond(HttpReply.Json(json, statusCode));
    }
}
