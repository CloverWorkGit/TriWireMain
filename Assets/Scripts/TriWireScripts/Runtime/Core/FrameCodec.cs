using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace TriWire
{
    public static class FrameCodec
    {
        // TCP: 4-byte big-endian body length, 1-byte kind, then payload.
        public static byte[] Encode(byte[] payload, MessageKind kind, int maximumBytes)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (payload.Length > maximumBytes) throw new InvalidDataException("消息超过配置上限。");
            if (kind != MessageKind.Binary && kind != MessageKind.Text) throw new ArgumentOutOfRangeException(nameof(kind));
            var frame = new byte[checked(payload.Length + 5)];
            WireEncoding.Put32(frame, 0, (uint)(payload.Length + 1));
            frame[4] = (byte)kind;
            Buffer.BlockCopy(payload, 0, frame, 5, payload.Length);
            return frame;
        }

        public static async Task<NetworkMessage> ReadAsync(Stream stream, string peerId, int maximumBytes, CancellationToken token)
        {
            var header = new byte[4];
            if (!await ReadExactlyAsync(stream, header, 0, 4, true, token).ConfigureAwait(false)) return null;
            uint length = WireEncoding.Get32(header, 0);
            if (length < 1 || length > (long)maximumBytes + 1) throw new InvalidDataException("TCP 消息长度无效或超过上限。");
            var kind = new byte[1];
            await ReadExactlyAsync(stream, kind, 0, 1, false, token).ConfigureAwait(false);
            if (kind[0] > 1) throw new InvalidDataException("TCP 消息类型无效。");
            var body = new byte[(int)length - 1];
            await ReadExactlyAsync(stream, body, 0, body.Length, false, token).ConfigureAwait(false);
            return new NetworkMessage(peerId, body, (MessageKind)kind[0]);
        }

        internal static async Task<bool> ReadExactlyAsync(Stream stream, byte[] buffer, int offset, int count, bool allowEnd, CancellationToken token)
        {
            int read = 0;
            while (read < count)
            {
                int n = await stream.ReadAsync(buffer, offset + read, count - read, token).ConfigureAwait(false);
                if (n == 0)
                {
                    if (read == 0 && allowEnd) return false;
                    throw new EndOfStreamException("连接在消息接收完成前断开。");
                }
                read += n;
            }
            return true;
        }
    }
}
