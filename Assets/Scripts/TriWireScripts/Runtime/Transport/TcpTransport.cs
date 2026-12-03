#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    public sealed class TcpTransport : IDisposable
    {
        private readonly object gate = new object();
        private readonly Dictionary<string, Peer> peers = new Dictionary<string, Peer>();
        private readonly HashSet<TcpClient> connecting = new HashSet<TcpClient>();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly TransportOptions options;
        private TcpListener listener;
        private bool disposed;
        private long nextId;
        public event Action<NetworkMessage> MessageReceived;
        public event Action<string> PeerConnected;
        public event Action<string> PeerDisconnected;
        public event Action<string> Error;
        public bool IsRunning { get { lock (gate) return !disposed; } }
        public string[] PeerIds { get { lock (gate) return peers.Keys.ToArray(); } }
        public int ListeningPort => (listener?.LocalEndpoint as System.Net.IPEndPoint)?.Port ?? 0;

        public TcpTransport(TransportOptions options) { options.Validate(); this.options = options; }

        public void Listen(string address, int port)
        {
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException(nameof(TcpTransport));
                if (listener != null) throw new InvalidOperationException("TCP 已在监听。");
                var candidate = new TcpListener(SocketTools.BindAddress(address), port);
                candidate.Start(options.MaxPeers); listener = candidate;
                _ = AcceptLoop(candidate);
            }
        }

        public async Task<string> ConnectAsync(string host, int port)
        {
            var client = new TcpClient();
            lock (gate)
            {
                if (disposed || peers.Count + connecting.Count >= options.MaxPeers) { client.Close(); throw new InvalidOperationException("TCP 已关闭或达到连接数上限。"); }
                connecting.Add(client);
            }
            try
            {
                await SocketTools.ConnectAsync(client, host, port, options.ConnectTimeoutMs, lifetime.Token).ConfigureAwait(false);
                lock (gate) { connecting.Remove(client); return AddPeer(client); }
            }
            catch { lock (gate) connecting.Remove(client); client.Close(); throw; }
        }

        private async Task AcceptLoop(TcpListener source)
        {
            try
            {
                while (!lifetime.IsCancellationRequested)
                {
                    var client = await source.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (gate)
                    {
                        if (disposed || peers.Count + connecting.Count >= options.MaxPeers) client.Close();
                        else AddPeer(client);
                    }
                }
            }
            catch (Exception ex) { if (!lifetime.IsCancellationRequested) Error?.Invoke("TCP 监听失败：" + ex.Message); }
        }

        private string AddPeer(TcpClient client)
        {
            if (disposed) { client.Close(); throw new OperationCanceledException("TCP 已关闭。"); }
            client.NoDelay = true;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
            string id = client.Client.RemoteEndPoint + "#" + (++nextId);
            var peer = new Peer(this, id, client);
            peers.Add(id, peer);
            PeerConnected?.Invoke(id);
            peer.Start();
            return id;
        }

        public bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
            byte[] frame = FrameCodec.Encode(data, kind, options.MaxMessageBytes);
            lock (gate)
            {
                if (disposed) return false;
                if (peerId == null)
                {
                    if (peers.Count != 1) return false;
                    return peers.Values.First().Send(frame);
                }
                return peers.TryGetValue(peerId, out var peer) && peer.Send(frame);
            }
        }

        public int Broadcast(byte[] data, MessageKind kind = MessageKind.Binary)
        {
            byte[] frame = FrameCodec.Encode(data, kind, options.MaxMessageBytes);
            lock (gate) return disposed ? 0 : peers.Values.Count(p => p.Send(frame));
        }

        public void Disconnect(string peerId)
        {
            Peer peer; lock (gate) peers.TryGetValue(peerId, out peer); peer?.Close();
        }

        private void Removed(Peer peer)
        {
            lock (gate) peers.Remove(peer.Id);
            PeerDisconnected?.Invoke(peer.Id);
        }

        public void Dispose()
        {
            Peer[] snapshot;
            lock (gate)
            {
                if (disposed) return;
                disposed = true; lifetime.Cancel(); listener?.Stop(); listener = null;
                foreach (var client in connecting) client.Close(); connecting.Clear();
                snapshot = peers.Values.ToArray();
            }
            foreach (var peer in snapshot) peer.Close();
        }

        private sealed class Peer
        {
            public readonly string Id;
            private readonly TcpTransport owner;
            private readonly TcpClient client;
            private readonly NetworkStream stream;
            private readonly object queueGate = new object();
            private readonly Queue<byte[]> pending = new Queue<byte[]>();
            private readonly SemaphoreSlim ready = new SemaphoreSlim(0);
            private readonly CancellationTokenSource stop;
            private long bufferedBytes;
            private int pendingCount;
            private int closed;
            public Peer(TcpTransport owner, string id, TcpClient client)
            {
                this.owner = owner; Id = id; this.client = client; stream = client.GetStream();
                stop = CancellationTokenSource.CreateLinkedTokenSource(owner.lifetime.Token);
            }
            public void Start() { _ = ReadLoop(); _ = WriteLoop(); }
            public bool Send(byte[] frame)
            {
                lock (queueGate)
                {
                    if (closed != 0 || pendingCount >= owner.options.MaxPendingMessages || bufferedBytes + frame.Length > owner.options.MaxBufferedBytes) return false;
                    pending.Enqueue(frame); pendingCount++; bufferedBytes += frame.Length; ready.Release(); return true;
                }
            }
            private async Task ReadLoop()
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        var message = await SocketTools.WithTimeout(ct => FrameCodec.ReadAsync(stream, Id, owner.options.MaxMessageBytes, ct), client.Close, owner.options.ReceiveTimeoutMs, stop.Token).ConfigureAwait(false);
                        if (message == null) break;
                        owner.MessageReceived?.Invoke(message);
                    }
                }
                catch (Exception ex) { if (!stop.IsCancellationRequested) owner.Error?.Invoke("TCP 接收 " + Id + "：" + ex.Message); }
                finally { Close(); }
            }
            private async Task WriteLoop()
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await ready.WaitAsync(stop.Token).ConfigureAwait(false);
                        byte[] frame; lock (queueGate) frame = pending.Dequeue();
                        await SocketTools.WriteAsync(stream, frame, owner.options.SendTimeoutMs, client.Close, stop.Token).ConfigureAwait(false);
                        lock (queueGate) { bufferedBytes -= frame.Length; pendingCount--; }
                    }
                }
                catch (Exception ex) { if (!stop.IsCancellationRequested) owner.Error?.Invoke("TCP 发送 " + Id + "：" + ex.Message); }
                finally { Close(); }
            }
            public void Close()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                stop.Cancel(); client.Close();
                lock (queueGate) { pending.Clear(); bufferedBytes = 0; }
                owner.Removed(this);
            }
        }
    }
}
#endif
