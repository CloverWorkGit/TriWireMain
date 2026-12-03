using System;
using System.Text;

namespace TriWire
{
    public enum MessageKind { Binary, Text }

    public sealed class NetworkMessage
    {
        public string PeerId { get; }
        public byte[] Data { get; }
        public MessageKind Kind { get; }
        public string Text => Encoding.UTF8.GetString(Data);
        public DateTime ReceivedUtc { get; }

        public NetworkMessage(string peerId, byte[] data, MessageKind kind)
        {
            PeerId = peerId;
            Data = data;
            Kind = kind;
            ReceivedUtc = DateTime.UtcNow;
        }
    }

    public sealed class DeliveryReport
    {
        public string PeerId { get; }
        public uint MessageId { get; }
        public bool Success { get; }
        public string Reason { get; }
        public double RoundTripMilliseconds { get; }

        public DeliveryReport(string peerId, uint messageId, bool success, string reason, double rtt = 0)
        {
            PeerId = peerId;
            MessageId = messageId;
            Success = success;
            Reason = reason;
            RoundTripMilliseconds = rtt;
        }
    }

    internal static class WireEncoding
    {
        public static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        public static void Put16(byte[] b, int p, ushort n) { b[p] = (byte)(n >> 8); b[p + 1] = (byte)n; }
        public static ushort Get16(byte[] b, int p) => (ushort)((b[p] << 8) | b[p + 1]);
        public static void Put32(byte[] b, int p, uint n)
        {
            b[p] = (byte)(n >> 24); b[p + 1] = (byte)(n >> 16); b[p + 2] = (byte)(n >> 8); b[p + 3] = (byte)n;
        }
        public static uint Get32(byte[] b, int p) => (uint)(b[p] << 24 | b[p + 1] << 16 | b[p + 2] << 8 | b[p + 3]);
        public static void Put64(byte[] b, int p, ulong n) { Put32(b, p, (uint)(n >> 32)); Put32(b, p + 4, (uint)n); }
        public static ulong Get64(byte[] b, int p) => ((ulong)Get32(b, p) << 32) | Get32(b, p + 4);
    }
}
