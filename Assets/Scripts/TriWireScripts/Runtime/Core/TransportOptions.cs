using System;

namespace TriWire
{
    [Serializable]
    public sealed class TransportOptions
    {
        public int MaxMessageBytes = 4 * 1024 * 1024;
        public int MaxPeers = 32;
        public int MaxPendingMessages = 128;
        public long MaxBufferedBytes = 32 * 1024 * 1024;
        public int ConnectTimeoutMs = 10000;
        public int SendTimeoutMs = 15000;
        public int ReceiveTimeoutMs = 0;

        public void Validate()
        {
            if (MaxMessageBytes < 1 || MaxMessageBytes > 256 * 1024 * 1024) throw new ArgumentOutOfRangeException(nameof(MaxMessageBytes));
            if (MaxPeers < 1 || MaxPendingMessages < 1 || MaxBufferedBytes < MaxMessageBytes) throw new ArgumentException("连接数、队列长度必须为正，缓存上限不能小于消息上限。");
            if (ConnectTimeoutMs < 1 || SendTimeoutMs < 1 || ReceiveTimeoutMs < 0) throw new ArgumentException("连接和发送超时必须为正，接收超时不能为负。");
        }
    }
}
