#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    public sealed class UdpTransport : IDisposable
    {
        private readonly object gate = new object();
        private readonly UdpClient socket;
        private readonly UdpProtocol protocol;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private bool disposed;
        public event Action<DeliveryReport> Delivery;
        public event Action<string> Error;
        public bool IsRunning { get { lock (gate) return !disposed; } }
        public int LocalPort { get; }
        public Task Completion { get; }
        public string[] PeerIds { get { lock (gate) return protocol.PeerIds; } }
        public long PendingBytes { get { lock (gate) return protocol.PendingBytes; } }

        public UdpTransport(string bindAddress, int port, UdpOptions options, Func<NetworkMessage, bool> receive,
            bool reuseAddress = false, bool broadcast = false, int multicastTtl = 1, bool multicastLoopback = true)
        {
            options.Validate();
            socket = new UdpClient(AddressFamily.InterNetwork);
            try
            {
                if (reuseAddress) { socket.ExclusiveAddressUse = false; socket.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true); }
                socket.EnableBroadcast = broadcast; socket.MulticastLoopback = multicastLoopback;
                socket.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, multicastTtl);
                socket.Client.Bind(new IPEndPoint(SocketTools.BindAddress(bindAddress), port));
                LocalPort = ((IPEndPoint)socket.Client.LocalEndPoint).Port;
                protocol = new UdpProtocol(options, (peer, bytes) => {
                    var endpoint = ParseEndpoint(peer);
                    socket.Send(bytes, bytes.Length, endpoint);
                }, receive, report => Delivery?.Invoke(report), text => Error?.Invoke(text));
                Completion = Task.Run(ReceiveLoop);
            }
            catch { socket.Close(); throw; }
        }
        private static IPEndPoint ParseEndpoint(string peer)
        {
            int separator = peer.LastIndexOf(':');
            if (separator < 1) throw new ArgumentException("UDP 对端格式必须为 IPv4地址:端口。");
            return Endpoint(peer.Substring(0, separator), int.Parse(peer.Substring(separator + 1)));
        }
        private static IPEndPoint Endpoint(string address, int port)
        {
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            var ip = IPAddress.Parse(address);
            if (ip.AddressFamily != AddressFamily.InterNetwork) throw new ArgumentException("UDP 当前仅支持 IPv4。");
            return new IPEndPoint(ip, port);
        }
        public bool SendTo(byte[] data, string address, int port, bool reliable, MessageKind kind, out uint messageId)
        {
            var endpoint = Endpoint(address, port);
            byte first = endpoint.Address.GetAddressBytes()[0];
            if (reliable && (first >= 224 || endpoint.Address.Equals(IPAddress.Broadcast))) throw new ArgumentException("广播和组播必须使用普通发送模式。");
            lock (gate)
            {
                if (disposed) { messageId = 0; return false; }
                return protocol.Send(endpoint.ToString(), data, kind, reliable, clock.Elapsed.TotalMilliseconds, out messageId);
            }
        }
        public void ResetPeer(string peerId) { lock (gate) if (!disposed) protocol.ResetPeer(peerId, clock.Elapsed.TotalMilliseconds); }
        public void JoinMulticast(string group, string localAddress = "0.0.0.0")
        {
            IPAddress address = IPAddress.Parse(group);
            byte first = address.GetAddressBytes()[0];
            if (address.AddressFamily != AddressFamily.InterNetwork || first < 224 || first > 239) throw new ArgumentException("请输入有效的 IPv4 组播地址。");
            lock (gate) { if (disposed) throw new ObjectDisposedException(nameof(UdpTransport)); socket.JoinMulticastGroup(address, IPAddress.Parse(localAddress)); }
        }
        public void LeaveMulticast(string group) { lock (gate) if (!disposed) socket.DropMulticastGroup(IPAddress.Parse(group)); }
        private void ReceiveLoop()
        {
            var endpoint = new IPEndPoint(IPAddress.Any, 0);
            double lastError = double.NegativeInfinity;
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (socket.Client.Poll(5000, SelectMode.SelectRead))
                    {
                        byte[] packet = socket.Receive(ref endpoint);
                        lock (gate) if (!disposed) protocol.Input(endpoint.ToString(), packet, clock.Elapsed.TotalMilliseconds);
                    }
                    lock (gate) if (!disposed) protocol.Tick(clock.Elapsed.TotalMilliseconds);
                }
                catch (Exception ex)
                {
                    if (stop.IsCancellationRequested) break;
                    if (clock.Elapsed.TotalMilliseconds - lastError > 1000) { lastError = clock.Elapsed.TotalMilliseconds; Error?.Invoke("UDP 套接字：" + ex.Message); }
                    stop.Token.WaitHandle.WaitOne(5);
                }
            }
        }
        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; stop.Cancel(); socket.Close(); }
        }
    }
}
#endif
