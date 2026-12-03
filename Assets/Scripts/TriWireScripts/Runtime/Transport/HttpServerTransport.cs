#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    public sealed class HttpServerTransport : IDisposable
    {
        private readonly TransportOptions options;
        private readonly Func<HttpServerRequest, bool> handler;
        private readonly NativeListener listener;
        private readonly int maximumHeaderBytes, requestTimeoutMs;
        private readonly string corsOrigin;
        private readonly Action<string> error;
        private long reservedRequestBytes;
        public int Port => listener.Port;
        public HttpServerTransport(string address, int port, TransportOptions options, Func<HttpServerRequest, bool> handler,
            int maximumHeaderBytes = 16384, int requestTimeoutMs = 15000, string corsOrigin = "*", Action<string> error = null, X509Certificate2 certificate = null)
        {
            options.Validate(); if (maximumHeaderBytes < 256 || requestTimeoutMs < 1) throw new ArgumentException("HTTP 请求头上限或超时无效。");
            if (!string.IsNullOrEmpty(corsOrigin)) HttpWire.ValidateHeader("Access-Control-Allow-Origin", corsOrigin);
            this.options = options; this.handler = handler; this.maximumHeaderBytes = maximumHeaderBytes;
            this.requestTimeoutMs = requestTimeoutMs; this.corsOrigin = corsOrigin; this.error = error;
            listener = new NativeListener(address, port, options.MaxPeers, options.ConnectTimeoutMs, Handle, error, certificate);
        }
        private async Task Handle(TcpClient client, Stream stream, CancellationToken stop)
        {
            long reservation = options.MaxMessageBytes;
            long current;
            do
            {
                current = Interlocked.Read(ref reservedRequestBytes);
                if (current + reservation > options.MaxBufferedBytes)
                {
                    await WriteReply(stream, HttpReply.Text("Request buffer full", 503), false, client, stop).ConfigureAwait(false); return;
                }
            } while (Interlocked.CompareExchange(ref reservedRequestBytes, current + reservation, current) != current);
            try { await HandleReserved(client, stream, stop).ConfigureAwait(false); }
            finally { Interlocked.Add(ref reservedRequestBytes, -reservation); }
        }
        private async Task HandleReserved(TcpClient client, Stream stream, CancellationToken stop)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                deadline.CancelAfter(requestTimeoutMs);
                using (deadline.Token.Register(client.Close))
                {
                    HttpHead head;
                    byte[] body;
                    try
                    {
                        head = await HttpWire.ReadHead(stream, maximumHeaderBytes, deadline.Token).ConfigureAwait(false);
                        if (head.Headers.TryGetValue("Expect", out var expect))
                        {
                            if (!expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("不支持此 Expect 请求头。");
                            byte[] interim = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                            await stream.WriteAsync(interim, 0, interim.Length, deadline.Token).ConfigureAwait(false);
                        }
                        body = await HttpWire.ReadBody(stream, head, options.MaxMessageBytes, maximumHeaderBytes, deadline.Token).ConfigureAwait(false);
                    }
                    catch (InvalidDataException ex)
                    {
                        error?.Invoke("HTTP 请求无效：" + ex.Message);
                        await WriteReply(stream, HttpReply.Text("Bad Request", 400), false, client, deadline.Token).ConfigureAwait(false); return;
                    }
                    if (head.Method == "OPTIONS" && !string.IsNullOrEmpty(corsOrigin))
                    {
                        await WriteReply(stream, new HttpReply(204, null), false, client, deadline.Token).ConfigureAwait(false); return;
                    }
                    var request = new HttpServerRequest(head.Method, head.Target, client.Client.RemoteEndPoint.ToString(), head.Headers, body);
                    // Leave time to write a 504 response before the connection deadline closes.
                    using (var responseDeadline = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token))
                    {
                        responseDeadline.CancelAfter(Math.Max(1, requestTimeoutMs / 2));
                        using (responseDeadline.Token.Register(() => request.RespondText("Request handler timed out", 504)))
                        {
                            if (handler == null) request.RespondText("Not Found", 404);
                            else if (!handler(request)) request.RespondText("Request queue full", 503);
                            HttpReply reply = await request.ResponseTask.ConfigureAwait(false);
                            if (reply.Data.Length > options.MaxMessageBytes) reply = HttpReply.Text("Response too large", 500);
                            await WriteReply(stream, reply, head.Method == "HEAD", client, deadline.Token).ConfigureAwait(false);
                        }
                    }
                }
            }
        }
        private async Task WriteReply(Stream stream, HttpReply reply, bool headOnly, TcpClient client, CancellationToken token)
        {
            bool noBody = reply.StatusCode == 204 || reply.StatusCode == 304;
            byte[] head = HttpWire.ReplyHead(reply, noBody ? 0 : reply.Data.Length, corsOrigin);
            await SocketTools.WriteAsync(stream, head, options.SendTimeoutMs, client.Close, token).ConfigureAwait(false);
            if (!headOnly && !noBody && reply.Data.Length > 0) await SocketTools.WriteAsync(stream, reply.Data, options.SendTimeoutMs, client.Close, token).ConfigureAwait(false);
        }
        public void Dispose() => listener.Dispose();
    }
}
#endif
