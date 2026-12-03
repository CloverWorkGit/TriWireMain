#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    internal static class SocketTools
    {
        public static IPAddress BindAddress(string address)
        {
            if (string.IsNullOrWhiteSpace(address) || address == "*") return IPAddress.Any;
            if (address == "localhost") return IPAddress.Loopback;
            return IPAddress.Parse(address);
        }

        public static async Task ConnectAsync(TcpClient client, string host, int port, int timeoutMs, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                timeout.CancelAfter(timeoutMs);
                using (timeout.Token.Register(() => client.Close()))
                {
                    await client.ConnectAsync(host, port).ConfigureAwait(false);
                    timeout.Token.ThrowIfCancellationRequested();
                }
            }
        }

        public static async Task<T> WithTimeout<T>(Func<CancellationToken, Task<T>> operation, Action abort, int timeoutMs, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                if (timeoutMs > 0) timeout.CancelAfter(timeoutMs);
                using (timeout.Token.Register(abort)) return await operation(timeout.Token).ConfigureAwait(false);
            }
        }

        public static async Task WriteAsync(Stream stream, byte[] data, int timeoutMs, Action abort, CancellationToken token)
        {
            await WithTimeout(async ct => { await stream.WriteAsync(data, 0, data.Length, ct).ConfigureAwait(false); return true; }, abort, timeoutMs, token).ConfigureAwait(false);
        }
    }
}
#endif
