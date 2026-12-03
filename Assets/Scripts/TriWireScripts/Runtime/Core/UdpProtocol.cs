using System;
using System.Collections.Generic;
using System.Linq;

namespace TriWire
{
    [Serializable]
    public sealed class UdpOptions
    {
        public TransportOptions Limits = new TransportOptions();
        public int DatagramBytes = 1200;
        public int MaxDatagramsPerTick = 64;
        public int MaxDatagramsPerSecond = 1000;
        public int RetryMilliseconds = 300;
        public int MaxRetries = 6;
        public int ReassemblyTimeoutMs = 15000;
        public int PeerIdleTimeoutMs = 120000;
        public void Validate()
        {
            Limits.Validate();
            if (DatagramBytes < 128 || DatagramBytes > 65507) throw new ArgumentOutOfRangeException(nameof(DatagramBytes));
            if (MaxDatagramsPerTick < 1 || MaxDatagramsPerSecond < 1 || RetryMilliseconds < 10 || MaxRetries < 0 || ReassemblyTimeoutMs < 100 || PeerIdleTimeoutMs < ReassemblyTimeoutMs) throw new ArgumentException("UDP 速率、重传或超时参数无效。");
        }
    }

    // Deterministic protocol engine: callers serialize access and supply a monotonic clock.
    public sealed class UdpProtocol
    {
        public const int HeaderBytes = 40;
        private const uint Magic = 0x54575531;
        private const byte Data = 0, Reliable = 1, Ack = 2, Hello = 3, HelloAck = 4, NeedHello = 5;
        private readonly UdpOptions options;
        private readonly Dictionary<string, Remote> remotes = new Dictionary<string, Remote>();
        private readonly Action<string, byte[]> transmit;
        private readonly Func<NetworkMessage, bool> receive;
        private readonly Action<DeliveryReport> delivery;
        private readonly Action<string> error;
        private long outgoingBytes;
        private long reassemblyBytes;
        private uint nextMessage;
        private double lastTick;
        private double tokens;
        private int roundRobin;
        public int PeerCount => remotes.Count;
        public string[] PeerIds => remotes.Keys.ToArray();
        public long PendingBytes => outgoingBytes;
        public long ReassemblyBytes => reassemblyBytes;
        public int PendingMessages => remotes.Values.Sum(p => p.Outgoing.Count);

        private sealed class Remote
        {
            public string Id;
            public ulong Session;
            public uint NextSequence = 1;
            public bool Established, Failed;
            public double LastSeen, LastHello = double.NegativeInfinity;
            public int HelloAttempts;
            public double Rtt;
            public readonly Queue<Outgoing> Outgoing = new Queue<Outgoing>();
            public readonly Dictionary<ulong, IncomingSession> Incoming = new Dictionary<ulong, IncomingSession>();
            public readonly Dictionary<string, Assembly> Assemblies = new Dictionary<string, Assembly>();
            public readonly Dictionary<string, double> Completed = new Dictionary<string, double>();
        }
        private sealed class Outgoing
        {
            public byte[] Body;
            public MessageKind Kind;
            public bool Reliable;
            public uint Id, Sequence;
            public int Count, NextFragment, Retries;
            public double LastPass, FirstPass;
        }
        private sealed class IncomingSession { public uint Expected; public double LastSeen; }
        private sealed class Assembly
        {
            public byte[] Body;
            public bool[] Received;
            public int[] Offsets, Lengths;
            public MessageKind Kind;
            public bool Reliable;
            public uint Sequence;
            public int Count;
            public double LastSeen;
            public long Cost;
        }

        public UdpProtocol(UdpOptions options, Action<string, byte[]> transmit, Func<NetworkMessage, bool> receive,
            Action<DeliveryReport> delivery = null, Action<string> error = null)
        {
            options.Validate(); this.options = options;
            this.transmit = transmit ?? throw new ArgumentNullException(nameof(transmit));
            this.receive = receive ?? throw new ArgumentNullException(nameof(receive)); this.delivery = delivery; this.error = error;
            tokens = options.MaxDatagramsPerTick;
        }

        private Remote GetRemote(string id, double now)
        {
            if (remotes.TryGetValue(id, out var existing)) return existing;
            if (remotes.Count >= options.Limits.MaxPeers) return null;
            var remote = new Remote { Id = id, Session = NewSession(), LastSeen = now };
            remotes.Add(id, remote); return remote;
        }
        private static ulong NewSession() => WireEncoding.Get64(Guid.NewGuid().ToByteArray(), 0);

        public bool Send(string peerId, byte[] payload, MessageKind kind, bool reliable, double now, out uint messageId)
        {
            messageId = 0;
            if (string.IsNullOrEmpty(peerId) || payload == null) throw new ArgumentNullException();
            if (kind != MessageKind.Binary && kind != MessageKind.Text) throw new ArgumentOutOfRangeException(nameof(kind));
            if (payload.Length > options.Limits.MaxMessageBytes) throw new ArgumentException("UDP 消息超过配置上限。");
            int count = Math.Max(1, (int)(((long)payload.Length + options.DatagramBytes - HeaderBytes - 1) / (options.DatagramBytes - HeaderBytes)));
            if (count > ushort.MaxValue) throw new ArgumentException("UDP 消息需要超过 65535 个分片，请调整消息或数据报大小。");
            var remote = GetRemote(peerId, now);
            if (remote == null || (reliable && remote.Failed) || remote.Outgoing.Count >= options.Limits.MaxPendingMessages || outgoingBytes + payload.Length > options.Limits.MaxBufferedBytes) return false;
            if (reliable && remote.NextSequence == uint.MaxValue) { error?.Invoke("UDP 序列号已耗尽，请 ResetPeer。"); return false; }
            uint id = ++nextMessage; if (id == 0) id = ++nextMessage;
            var message = new Outgoing { Body = (byte[])payload.Clone(), Kind = kind, Reliable = reliable, Id = id,
                Sequence = reliable ? remote.NextSequence++ : 0, Count = count, LastPass = double.NegativeInfinity };
            remote.Outgoing.Enqueue(message); remote.LastSeen = now; outgoingBytes += payload.Length; messageId = id; return true;
        }

        public void ResetPeer(string peerId, double now)
        {
            if (!remotes.TryGetValue(peerId, out var remote)) return;
            while (remote.Outgoing.Count > 0) Finish(remote, false, "用户重置了 UDP 通道。", now);
            remote.Session = NewSession(); remote.NextSequence = 1; remote.Failed = false;
            remote.Established = false; remote.HelloAttempts = 0; remote.LastHello = double.NegativeInfinity;
        }

        public void Tick(double now)
        {
            double elapsed = Math.Max(0, now - lastTick); lastTick = now;
            tokens = Math.Min(options.MaxDatagramsPerTick, tokens + elapsed * options.MaxDatagramsPerSecond / 1000.0);
            var snapshot = remotes.Values.ToArray();
            int budget = Math.Min((int)tokens, options.MaxDatagramsPerTick);
            int visits = 0;
            while (budget > 0 && snapshot.Length > 0 && visits < snapshot.Length * options.MaxDatagramsPerTick)
            {
                Remote peer = snapshot[roundRobin++ % snapshot.Length]; if (roundRobin == int.MaxValue) roundRobin = 0;
                visits++;
                if (SendOne(peer, now)) { budget--; tokens--; }
            }
            foreach (var peer in snapshot)
            {
                foreach (var item in peer.Assemblies.ToArray())
                    if (now - item.Value.LastSeen > options.ReassemblyTimeoutMs) RemoveAssembly(peer, item.Key);
                foreach (var item in peer.Completed.ToArray()) if (now - item.Value > options.PeerIdleTimeoutMs) peer.Completed.Remove(item.Key);
                foreach (var item in peer.Incoming.ToArray()) if (now - item.Value.LastSeen > options.PeerIdleTimeoutMs) peer.Incoming.Remove(item.Key);
                if (peer.Outgoing.Count == 0 && now - peer.LastSeen > options.PeerIdleTimeoutMs)
                {
                    foreach (string key in peer.Assemblies.Keys.ToArray()) RemoveAssembly(peer, key);
                    remotes.Remove(peer.Id);
                }
            }
        }

        private bool SendOne(Remote peer, double now)
        {
            if (peer.Outgoing.Count == 0) return false;
            Outgoing message = peer.Outgoing.Peek();
            if (message.Reliable && !peer.Established)
            {
                if (now - peer.LastHello < RetryDelay(peer, Math.Max(0, peer.HelloAttempts - 1))) return false;
                if (peer.HelloAttempts > options.MaxRetries) { FailChannel(peer, "UDP 握手超时。", now); return false; }
                peer.LastHello = now; peer.HelloAttempts++;
                Emit(peer, Hello, 0, peer.Session, message.Id, message.Sequence, 0, 0, 0, 0, null); return true;
            }
            if (message.NextFragment >= message.Count)
            {
                if (!message.Reliable) { Finish(peer, true, "数据报已交给本地套接字。", now); return false; }
                if (now - message.LastPass < RetryDelay(peer, message.Retries)) return false;
                if (message.Retries >= options.MaxRetries) { FailChannel(peer, "UDP 重传次数已达上限。", now); return false; }
                message.Retries++; message.NextFragment = 0;
            }
            int fragment = message.NextFragment++;
            int offset = fragment * (options.DatagramBytes - HeaderBytes);
            int size = Math.Min(options.DatagramBytes - HeaderBytes, message.Body.Length - offset);
            if (fragment == 0 && message.Retries == 0) message.FirstPass = now;
            var payload = new byte[size]; Buffer.BlockCopy(message.Body, offset, payload, 0, size);
            // Reserve the completed pass before transmit, allowing synchronous test adapters to ACK.
            if (message.NextFragment == message.Count) message.LastPass = now;
            Emit(peer, message.Reliable ? Reliable : Data, (byte)message.Kind, peer.Session, message.Id, message.Sequence,
                (ushort)fragment, (ushort)message.Count, (uint)message.Body.Length, (uint)offset, payload);
            return true;
        }

        private double RetryDelay(Remote peer, int retries)
        {
            double basis = peer.Rtt > 0 ? Math.Max(options.RetryMilliseconds, peer.Rtt * 2) : options.RetryMilliseconds;
            return Math.Min(10000, basis * Math.Pow(2, Math.Min(8, retries)));
        }
        private void Finish(Remote peer, bool success, string reason, double now)
        {
            var message = peer.Outgoing.Dequeue(); outgoingBytes -= message.Body.Length;
            if (message.Reliable)
            {
                double sample = Math.Max(0, now - message.FirstPass);
                if (success && message.Retries == 0) peer.Rtt = peer.Rtt == 0 ? sample : peer.Rtt * .875 + sample * .125;
                delivery?.Invoke(new DeliveryReport(peer.Id, message.Id, success, reason, success ? sample : 0));
            }
        }
        private void FailChannel(Remote peer, string reason, double now)
        {
            peer.Failed = true;
            // Fail queued messages too: continuing the sequence would create an ordering gap.
            while (peer.Outgoing.Count > 0) Finish(peer, false, reason, now);
            error?.Invoke(reason + " 对端：" + peer.Id + "；重新发送可靠消息前调用 ResetPeer。");
        }

        private void Emit(Remote peer, byte type, byte kind, ulong session, uint id, uint sequence, ushort index, ushort count, uint total, uint offset, byte[] body)
        {
            var packet = new byte[HeaderBytes + (body?.Length ?? 0)];
            WireEncoding.Put32(packet, 0, Magic); packet[4] = 1; packet[5] = type; packet[6] = kind;
            WireEncoding.Put64(packet, 8, session); WireEncoding.Put32(packet, 16, id); WireEncoding.Put32(packet, 20, sequence);
            WireEncoding.Put16(packet, 24, index); WireEncoding.Put16(packet, 26, count); WireEncoding.Put32(packet, 28, total); WireEncoding.Put32(packet, 32, offset);
            if (body != null) Buffer.BlockCopy(body, 0, packet, HeaderBytes, body.Length);
            WireEncoding.Put32(packet, 36, Checksum(packet)); transmit(peer.Id, packet);
        }

        public void Input(string peerId, byte[] packet, double now)
        {
            if (packet == null || packet.Length < HeaderBytes || packet.Length > options.DatagramBytes || WireEncoding.Get32(packet, 0) != Magic || packet[4] != 1 || packet[7] != 0 || packet[5] > NeedHello || packet[6] > 1 || WireEncoding.Get32(packet, 36) != Checksum(packet)) return;
            byte type = packet[5]; ulong session = WireEncoding.Get64(packet, 8); uint id = WireEncoding.Get32(packet, 16), sequence = WireEncoding.Get32(packet, 20);
            var peer = GetRemote(peerId, now); if (peer == null) return; peer.LastSeen = now;
            if (type >= Ack)
            {
                if (packet.Length != HeaderBytes) return;
                if (type == Hello)
                {
                    if (sequence == 0 || sequence == uint.MaxValue) return;
                    if (!peer.Incoming.TryGetValue(session, out var incoming))
                    {
                        if (peer.Incoming.Count >= 8) return;
                        incoming = new IncomingSession { Expected = sequence }; peer.Incoming.Add(session, incoming);
                    }
                    incoming.LastSeen = now;
                    Emit(peer, HelloAck, 0, session, id, sequence, 0, 0, 0, 0, null);
                }
                else if (session == peer.Session && peer.Outgoing.Count > 0)
                {
                    var head = peer.Outgoing.Peek();
                    if (!head.Reliable || head.Id != id || head.Sequence != sequence) return;
                    if (type == HelloAck) { peer.Established = true; peer.HelloAttempts = 0; }
                    else if (type == NeedHello) { peer.Established = false; peer.LastHello = double.NegativeInfinity; peer.HelloAttempts = 0; }
                    else if (type == Ack && head.NextFragment == head.Count) Finish(peer, true, "对端已完整接收。", now);
                }
                return;
            }
            bool reliable = type == Reliable;
            if (reliable)
            {
                if (!peer.Incoming.TryGetValue(session, out var incoming)) { Emit(peer, NeedHello, 0, session, id, sequence, 0, 0, 0, 0, null); return; }
                incoming.LastSeen = now;
                if (sequence < incoming.Expected) { Emit(peer, Ack, 0, session, id, sequence, 0, 0, 0, 0, null); return; }
                if (sequence != incoming.Expected) return;
            }
            else if (sequence != 0) return;
            int index = WireEncoding.Get16(packet, 24), count = WireEncoding.Get16(packet, 26);
            uint totalValue = WireEncoding.Get32(packet, 28), offsetValue = WireEncoding.Get32(packet, 32);
            int length = packet.Length - HeaderBytes;
            if (count == 0 || index >= count || totalValue > options.Limits.MaxMessageBytes || offsetValue > totalValue || length > totalValue - offsetValue ||
                (totalValue == 0 ? (count != 1 || index != 0 || length != 0) : (length == 0 || count > totalValue))) return;
            int total = (int)totalValue, offset = (int)offsetValue;
            string key = session.ToString("X16") + ":" + id;
            if (peer.Completed.ContainsKey(key)) return;
            if (!peer.Assemblies.TryGetValue(key, out var assembly))
            {
                long cost = total + (long)count * 12 + 128;
                if (peer.Assemblies.Count >= options.Limits.MaxPendingMessages || reassemblyBytes + cost > options.Limits.MaxBufferedBytes) return;
                assembly = new Assembly { Body = new byte[total], Received = new bool[count], Offsets = new int[count], Lengths = new int[count],
                    Kind = (MessageKind)packet[6], Reliable = reliable, Sequence = sequence, LastSeen = now, Cost = cost };
                peer.Assemblies.Add(key, assembly); reassemblyBytes += cost;
            }
            if (assembly.Body.Length != total || assembly.Received.Length != count || assembly.Kind != (MessageKind)packet[6] || assembly.Reliable != reliable || assembly.Sequence != sequence) return;
            assembly.LastSeen = now;
            if (assembly.Received[index])
            {
                if (assembly.Offsets[index] != offset || assembly.Lengths[index] != length) return;
            }
            else
            {
                Buffer.BlockCopy(packet, HeaderBytes, assembly.Body, offset, length);
                assembly.Received[index] = true; assembly.Offsets[index] = offset; assembly.Lengths[index] = length; assembly.Count++;
            }
            if (assembly.Count != count) return;
            int end = 0;
            for (int i = 0; i < count; i++)
            {
                if (assembly.Offsets[i] != end) { RemoveAssembly(peer, key); return; }
                end += assembly.Lengths[i];
            }
            if (end != total) { RemoveAssembly(peer, key); return; }
            if (!receive(new NetworkMessage(peerId, assembly.Body, assembly.Kind))) return;
            RemoveAssembly(peer, key);
            if (reliable)
            {
                peer.Incoming[session].Expected++;
                Emit(peer, Ack, 0, session, id, sequence, 0, 0, 0, 0, null);
            }
            else
            {
                if (peer.Completed.Count >= options.Limits.MaxPendingMessages) peer.Completed.Remove(peer.Completed.OrderBy(p => p.Value).First().Key);
                peer.Completed[key] = now;
            }
        }

        private void RemoveAssembly(Remote peer, string key)
        {
            if (peer.Assemblies.TryGetValue(key, out var value)) { reassemblyBytes -= value.Cost; peer.Assemblies.Remove(key); }
        }
        private static readonly uint[] CrcTable = MakeTable();
        private static uint[] MakeTable()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++) { uint c = n; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? 0xEDB88320U ^ (c >> 1) : c >> 1; table[n] = c; }
            return table;
        }
        private static uint Checksum(byte[] packet)
        {
            uint crc = uint.MaxValue;
            for (int i = 0; i < packet.Length; i++) if (i < 36 || i >= 40) crc = CrcTable[(crc ^ packet[i]) & 255] ^ (crc >> 8);
            return ~crc;
        }
    }
}
