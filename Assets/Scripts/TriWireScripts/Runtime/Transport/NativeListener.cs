#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    internal sealed class NativeListener : IDisposable
    {
        private readonly object gate = new object();
        private readonly HashSet<TcpClient> clients = new HashSet<TcpClient>();
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly TcpListener listener;
        private readonly X509Certificate2 certificate;
        private readonly int maximum, handshakeTimeout;
        private readonly Func<TcpClient, Stream, CancellationToken, Task> handler;
        private readonly Action<string> error;
        private bool disposed;
        public int Port => ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        public NativeListener(string address, int port, int maximum, int handshakeTimeout,
            Func<TcpClient, Stream, CancellationToken, Task> handler, Action<string> error, X509Certificate2 certificate = null)
        {
            this.maximum = maximum; this.handshakeTimeout = handshakeTimeout; this.handler = handler; this.error = error; this.certificate = certificate;
            listener = new TcpListener(SocketTools.BindAddress(address), port); listener.Start(maximum); _ = AcceptLoop();
        }
        private async Task AcceptLoop()
        {
            try
            {
                while (!stop.IsCancellationRequested)
                {
                    var client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (gate)
                    {
                        if (disposed || clients.Count >= maximum) { client.Close(); continue; }
                        clients.Add(client);
                    }
                    _ = Handle(client);
                }
            }
            catch (Exception ex) { if (!stop.IsCancellationRequested) error?.Invoke("监听失败：" + ex.Message); }
        }
        private async Task Handle(TcpClient client)
        {
            try
            {
                client.NoDelay = true; client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                Stream stream = client.GetStream();
                if (certificate != null)
                {
                    var ssl = new SslStream(stream, false);
                    await SocketTools.WithTimeout(async ct => { await ssl.AuthenticateAsServerAsync(certificate, false, SslProtocols.Tls12, false).ConfigureAwait(false); return true; }, client.Close, handshakeTimeout, stop.Token).ConfigureAwait(false);
                    stream = ssl;
                }
                using (stream) await handler(client, stream, stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) { if (!stop.IsCancellationRequested) error?.Invoke("连接处理失败：" + ex.Message); }
            finally { client.Close(); lock (gate) clients.Remove(client); }
        }
        public void Dispose()
        {
            TcpClient[] snapshot;
            lock (gate) { if (disposed) return; disposed = true; stop.Cancel(); listener.Stop(); snapshot = clients.ToArray(); }
            foreach (var client in snapshot) client.Close();
        }
    }
}
#endif
