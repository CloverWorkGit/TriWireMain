#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    public sealed class WebSocketTransport : IDisposable
    {
        private readonly object gate = new object();
        private readonly Dictionary<string, Peer> peers = new Dictionary<string, Peer>();
        private readonly HashSet<ClientWebSocket> connecting = new HashSet<ClientWebSocket>();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly TransportOptions options;
        private NativeListener listener;
        private bool disposed;
        private long sequence;
        public event Action<NetworkMessage> MessageReceived;
        public event Action<string> PeerConnected;
        public event Action<string> PeerDisconnected;
        public event Action<string> Error;
        public bool IsRunning { get { lock (gate) return !disposed; } }
        public string[] PeerIds { get { lock (gate) return peers.Keys.ToArray(); } }
        public int ListeningPort => listener?.Port ?? 0;
        public WebSocketTransport(TransportOptions options) { options.Validate(); this.options = options; }

        public void Listen(string address, int port, string path = "/", string allowedOrigins = "", string subprotocol = "", X509Certificate2 certificate = null)
        {
            if (string.IsNullOrEmpty(path) || path[0] != '/' || path.IndexOf('?') >= 0) throw new ArgumentException("WebSocket 路径必须以 / 开头，且不能包含查询串。");
            if (!string.IsNullOrEmpty(subprotocol) && !HttpWire.IsToken(subprotocol)) throw new ArgumentException("WebSocket 子协议无效。");
            lock (gate)
            {
                if (disposed || listener != null) throw new InvalidOperationException("WebSocket 已关闭或正在监听。");
                listener = new NativeListener(address, port, options.MaxPeers, options.ConnectTimeoutMs,
                    (client, stream, token) => Accept(client, stream, token, path, allowedOrigins, subprotocol), e => Error?.Invoke(e), certificate);
            }
        }

        private async Task Accept(TcpClient client, Stream stream, CancellationToken token, string path, string allowedOrigins, string subprotocol)
        {
            var head = await SocketTools.WithTimeout(ct => HttpWire.ReadHead(stream, 16384, ct), client.Close, options.ConnectTimeoutMs, token).ConfigureAwait(false);
            string key = null;
            bool validKey = head.Headers.TryGetValue("Sec-WebSocket-Key", out key);
            try { validKey = validKey && Convert.FromBase64String(key).Length == 16; } catch (FormatException) { validKey = false; }
            bool valid = head.Method == "GET" && head.Target.Split('?')[0] == path && validKey &&
                HasToken(head, "Upgrade", "websocket") && HasToken(head, "Connection", "Upgrade") &&
                head.Headers.TryGetValue("Sec-WebSocket-Version", out var version) && version == "13" &&
                !head.Headers.ContainsKey("Transfer-Encoding") && (!head.Headers.TryGetValue("Content-Length", out var length) || length == "0");
            if (!string.IsNullOrEmpty(allowedOrigins)) valid &= head.Headers.TryGetValue("Origin", out var origin) && allowedOrigins.Split(',').Select(s => s.Trim()).Contains(origin);
            if (!valid)
            {
                var invalid = HttpReply.Text("Invalid WebSocket handshake", 400);
                await SocketTools.WriteAsync(stream, HttpWire.ReplyHead(invalid, 0), options.SendTimeoutMs, client.Close, token).ConfigureAwait(false); return;
            }
            string selectedProtocol = !string.IsNullOrEmpty(subprotocol) && HasToken(head, "Sec-WebSocket-Protocol", subprotocol, false) ? subprotocol : null;
            string accept;
            using (var sha = SHA1.Create()) accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            string response = "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n";
            if (selectedProtocol != null) response += "Sec-WebSocket-Protocol: " + selectedProtocol + "\r\n";
            await SocketTools.WriteAsync(stream, Encoding.ASCII.GetBytes(response + "\r\n"), options.SendTimeoutMs, client.Close, token).ConfigureAwait(false);
            var socket = WebSocket.CreateFromStream(stream, true, selectedProtocol, TimeSpan.FromSeconds(20));
            var peer = Add(socket, client.Client.RemoteEndPoint.ToString());
            if (peer == null) { socket.Dispose(); return; }
            await peer.Completion.ConfigureAwait(false);
        }
        private static bool HasToken(HttpHead head, string name, string token, bool ignoreCase = true)
        {
            return head.Headers.TryGetValue(name, out var value) && value.Split(',').Any(part => string.Equals(part.Trim(), token, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        }

        public async Task<string> ConnectAsync(string url, IDictionary<string, string> headers = null, string subprotocol = "")
        {
            var uri = new Uri(url);
            if (uri.Scheme != "ws" && uri.Scheme != "wss") throw new ArgumentException("WebSocket 地址必须使用 ws:// 或 wss://。");
            var socket = new ClientWebSocket();
            lock (gate)
            {
                if (disposed || peers.Count + connecting.Count >= options.MaxPeers) { socket.Dispose(); throw new InvalidOperationException("WebSocket 已关闭或达到连接数上限。"); }
                connecting.Add(socket);
            }
            try
            {
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                if (headers != null) foreach (var header in headers) socket.Options.SetRequestHeader(header.Key, header.Value);
                if (!string.IsNullOrEmpty(subprotocol)) socket.Options.AddSubProtocol(subprotocol);
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token))
                {
                    timeout.CancelAfter(options.ConnectTimeoutMs);
                    await socket.ConnectAsync(uri, timeout.Token).ConfigureAwait(false);
                }
                Peer peer;
                lock (gate) { connecting.Remove(socket); peer = Add(socket, url); }
                if (peer == null) throw new OperationCanceledException("WebSocket 已关闭。");
                return peer.Id;
            }
            catch { lock (gate) connecting.Remove(socket); socket.Dispose(); throw; }
        }

        private Peer Add(WebSocket socket, string address)
        {
            lock (gate)
            {
                if (disposed || peers.Count >= options.MaxPeers) return null;
                string id = address + "#" + (++sequence);
                var peer = new Peer(this, id, socket); peers.Add(id, peer); PeerConnected?.Invoke(id); peer.Start(); return peer;
            }
        }
        public bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (data.Length > options.MaxMessageBytes) throw new ArgumentException("WebSocket 消息超过上限。");
            if (kind != MessageKind.Binary && kind != MessageKind.Text) throw new ArgumentOutOfRangeException(nameof(kind));
            if (kind == MessageKind.Text) WireEncoding.StrictUtf8.GetCharCount(data);
            lock (gate)
            {
                if (disposed) return false;
                if (peerId == null) return peers.Count == 1 && peers.Values.First().Send(data, kind);
                return peers.TryGetValue(peerId, out var peer) && peer.Send(data, kind);
            }
        }
        public int Broadcast(byte[] data, MessageKind kind = MessageKind.Binary)
        {
            if (data == null || data.Length > options.MaxMessageBytes) throw new ArgumentException("WebSocket 消息为空或超过上限。");
            lock (gate) { int count = 0; foreach (var peer in peers.Values) if (Send(data, peer.Id, kind)) count++; return count; }
        }
        public void Disconnect(string peerId) { Peer peer; lock (gate) peers.TryGetValue(peerId, out peer); peer?.Close(); }
        private void Remove(Peer peer) { lock (gate) peers.Remove(peer.Id); PeerDisconnected?.Invoke(peer.Id); }
        public void Dispose()
        {
            Peer[] snapshot;
            lock (gate)
            {
                if (disposed) return; disposed = true; stop.Cancel(); listener?.Dispose(); listener = null;
                foreach (var socket in connecting) { socket.Abort(); socket.Dispose(); } connecting.Clear(); snapshot = peers.Values.ToArray();
            }
            foreach (var peer in snapshot) peer.Close();
        }

        private sealed class Peer
        {
            internal string Id { get; }
            private readonly WebSocketTransport owner;
            private readonly WebSocket socket;
            private readonly CancellationTokenSource stop;
            private readonly object queueGate = new object();
            private readonly Queue<Tuple<byte[], MessageKind>> queue = new Queue<Tuple<byte[], MessageKind>>();
            private readonly SemaphoreSlim ready = new SemaphoreSlim(0);
            private int count, closed;
            private long bytes;
            private readonly TaskCompletionSource<bool> completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Task Completion => completion.Task;
            internal Peer(WebSocketTransport owner, string id, WebSocket socket)
            {
                this.owner = owner; Id = id; this.socket = socket; stop = CancellationTokenSource.CreateLinkedTokenSource(owner.stop.Token);
            }
            internal void Start() { _ = Read(); _ = Write(); }
            internal bool Send(byte[] data, MessageKind kind)
            {
                lock (queueGate)
                {
                    if (closed != 0 || count >= owner.options.MaxPendingMessages || bytes + data.Length > owner.options.MaxBufferedBytes) return false;
                    queue.Enqueue(Tuple.Create((byte[])data.Clone(), kind)); bytes += data.Length; count++; ready.Release(); return true;
                }
            }
            private async Task Read()
            {
                var buffer = new byte[16384];
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        using (var body = new MemoryStream())
                        {
                            WebSocketReceiveResult result;
                            WebSocketMessageType? type = null;
                            do
                            {
                                result = await SocketTools.WithTimeout(ct => socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct), socket.Abort, owner.options.ReceiveTimeoutMs, stop.Token).ConfigureAwait(false);
                                if (result.MessageType == WebSocketMessageType.Close) return;
                                if (type.HasValue && type.Value != result.MessageType) throw new InvalidDataException("WebSocket 分片类型不一致。");
                                type = result.MessageType;
                                if (body.Length + result.Count > owner.options.MaxMessageBytes) throw new InvalidDataException("WebSocket 消息超过上限。");
                                body.Write(buffer, 0, result.Count);
                            } while (!result.EndOfMessage);
                            owner.MessageReceived?.Invoke(new NetworkMessage(Id, body.ToArray(), type == WebSocketMessageType.Text ? MessageKind.Text : MessageKind.Binary));
                        }
                    }
                }
                catch (Exception ex) { if (!stop.IsCancellationRequested) owner.Error?.Invoke("WebSocket 接收 " + Id + "：" + ex.Message); }
                finally { Close(); }
            }
            private async Task Write()
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await ready.WaitAsync(stop.Token).ConfigureAwait(false);
                        Tuple<byte[], MessageKind> item; lock (queueGate) item = queue.Dequeue();
                        await SocketTools.WithTimeout(async ct => {
                            await socket.SendAsync(new ArraySegment<byte>(item.Item1), item.Item2 == MessageKind.Text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, true, ct).ConfigureAwait(false); return true;
                        }, socket.Abort, owner.options.SendTimeoutMs, stop.Token).ConfigureAwait(false);
                        lock (queueGate) { bytes -= item.Item1.Length; count--; }
                    }
                }
                catch (Exception ex) { if (!stop.IsCancellationRequested) owner.Error?.Invoke("WebSocket 发送 " + Id + "：" + ex.Message); }
                finally { Close(); }
            }
            internal void Close()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                stop.Cancel(); socket.Abort(); socket.Dispose();
                lock (queueGate) { queue.Clear(); bytes = 0; }
                owner.Remove(this); completion.TrySetResult(true);
            }
        }
    }
}
#endif
