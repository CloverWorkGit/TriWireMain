using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TriWire;

internal static partial class Program
{
    private static int passed;
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length > 0 && args[0] == "--verify-package") { VerifyPackage(Path.GetFullPath(args[1])); return 0; }
            await Test("TCP framing, coalesced and partial reads", Framing);
            await Test("TCP bidirectional, multiple clients and disconnect", TcpLoopback);
            await Test("UDP loss, duplication, reordering, long messages", () => { UdpLoss(); return Task.CompletedTask; });
            await Test("UDP queue pressure and channel failure", () => { UdpFailure(); return Task.CompletedTask; });
            await Test("UDP payload integrity, corrupt packets, empty and lost ACK", () => { UdpIntegrity(); return Task.CompletedTask; });
            await Test("UDP real loopback sockets", UdpLoopback);
            await Test("HTTP methods, binary, chunked, CORS, timeout", HttpLoopback);
            await Test("WebSocket native client, standard client and fragmentation", WebSocketLoopback);
            Console.WriteLine("PASS: " + passed + " test groups"); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static async Task Test(string name, Func<Task> test) { await test(); passed++; Console.WriteLine("PASS " + name); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Wait(Func<bool> condition, int timeout = 8000)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition()) { if (timer.ElapsedMilliseconds > timeout) throw new TimeoutException("Condition timed out"); await Task.Delay(10); }
    }
    private static TransportOptions Limits() => new TransportOptions { MaxMessageBytes = 1024 * 1024, MaxBufferedBytes = 8 * 1024 * 1024, MaxPeers = 8, SendTimeoutMs = 2000, ConnectTimeoutMs = 2000 };
    private static async Task Framing()
    {
        var content = Encoding.UTF8.GetBytes("消息\0边界");
        byte[] data = FrameCodec.Encode(content, MessageKind.Text, 100).Concat(FrameCodec.Encode(Array.Empty<byte>(), MessageKind.Binary, 100)).ToArray();
        using (var stream = new PartialStream(data))
        {
            var first = await FrameCodec.ReadAsync(stream, "test", 100, CancellationToken.None);
            Check(first.Data.SequenceEqual(content) && first.Kind == MessageKind.Text, "Partial frame corrupt");
            Check((await FrameCodec.ReadAsync(stream, "test", 100, CancellationToken.None)).Data.Length == 0, "Empty frame corrupt");
            Check(await FrameCodec.ReadAsync(stream, "test", 100, CancellationToken.None) == null, "EOF not returned");
        }
        using (var stream = new MemoryStream(new byte[] { 0x7f, 0xff, 0xff, 0xff }))
        {
            try { await FrameCodec.ReadAsync(stream, "test", 100, CancellationToken.None); throw new Exception("Oversize accepted"); } catch (InvalidDataException) { }
        }
    }
    private sealed class PartialStream : MemoryStream
    {
        internal PartialStream(byte[] body) : base(body) { }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token) => base.ReadAsync(buffer, offset, Math.Min(count, 2), token);
    }
    private static async Task TcpLoopback()
    {
        using (var server = new TcpTransport(Limits()))
        using (var first = new TcpTransport(Limits()))
        using (var second = new TcpTransport(Limits()))
        {
            int received = 0, echoes = 0;
            server.MessageReceived += m => { Interlocked.Increment(ref received); Check(server.Send(m.Data, m.PeerId, m.Kind), "Echo rejected"); };
            first.MessageReceived += m => Interlocked.Increment(ref echoes);
            second.MessageReceived += m => Interlocked.Increment(ref echoes);
            server.Listen("127.0.0.1", 0);
            await first.ConnectAsync("127.0.0.1", server.ListeningPort); await second.ConnectAsync("127.0.0.1", server.ListeningPort);
            for (int i = 0; i < 30; i++) Check(first.Send(Encoding.UTF8.GetBytes("msg" + i)), "TCP send rejected");
            Check(second.Send(new byte[100000]), "Large TCP rejected");
            await Wait(() => received == 31 && echoes == 31);
            Check(!server.Send(new byte[1]), "Ambiguous TCP target accepted");
            Check(server.Broadcast(new byte[] { 42 }) == 2, "Broadcast failed"); await Wait(() => echoes == 33);
            first.Dispose(); await Wait(() => server.PeerIds.Length == 1);
        }
    }

    private sealed class Flight { public bool ToB; public byte[] Bytes; public int Due; }
    private static void UdpLoss()
    {
        var random = new Random(20261203); var flights = new List<Flight>(); int now = 0, count = 0; var accepted = new List<byte[]>(); var reports = new List<DeliveryReport>(); var expected = new List<byte[]>();
        var settings = new UdpOptions { Limits = Limits(), DatagramBytes = 600, RetryMilliseconds = 50, MaxRetries = 12, ReassemblyTimeoutMs = 1000, PeerIdleTimeoutMs = 60000, MaxDatagramsPerSecond = 5000 };
        Action<bool, byte[]> network = (toB, packet) => {
            if (random.NextDouble() < .15) return;
            flights.Add(new Flight { ToB = toB, Bytes = packet, Due = now + random.Next(1, 65) });
            if (random.NextDouble() < .2) flights.Add(new Flight { ToB = toB, Bytes = (byte[])packet.Clone(), Due = now + random.Next(1, 90) });
        };
        var a = new UdpProtocol(settings, (peer, p) => network(true, p), m => true, d => reports.Add(d));
        var b = new UdpProtocol(settings, (peer, p) => network(false, p), m => { accepted.Add(m.Data); return true; });
        for (int i = 0; i < 8; i++) { var bytes = new byte[i == 0 ? 80000 : i * 2000]; random.NextBytes(bytes); bytes[0] = (byte)i; expected.Add(bytes); Check(a.Send("b", bytes, MessageKind.Binary, true, 0, out _), "UDP enqueue failed"); }
        while (now < 180000 && reports.Count < 8)
        {
            now += 5; a.Tick(now); b.Tick(now);
            var due = flights.Where(f => f.Due <= now).OrderBy(f => random.Next()).ToArray();
            foreach (var f in due) { flights.Remove(f); if (f.ToB) b.Input("a", f.Bytes, now); else a.Input("b", f.Bytes, now); count++; }
        }
        Check(reports.Count == 8 && reports.All(r => r.Success), "Reliable UDP did not recover losses; accepted=" + accepted.Count + " reports=" + reports.Count);
        Check(accepted.Count == 8, "Reliable duplicates delivered");
        for (int i = 0; i < 8; i++) Check(accepted[i].SequenceEqual(expected[i]), "UDP out of order or payload corrupt");
        Check(a.PendingBytes == 0 && b.ReassemblyBytes == 0, "UDP retained buffers");
        Console.WriteLine("  Simulated " + count + " arrivals with 15% loss, duplication and reordered fragments");
    }
    private static void UdpFailure()
    {
        var settings = new UdpOptions { Limits = Limits(), MaxRetries = 1, RetryMilliseconds = 10 };
        var reports = new List<DeliveryReport>();
        var a = new UdpProtocol(settings, (peer, data) => { }, m => true, d => reports.Add(d));
        Check(a.Send("peer", new byte[1], MessageKind.Binary, true, 0, out _), "Enqueue failed");
        for (int now = 0; now < 1000; now += 10) a.Tick(now);
        Check(reports.Count == 1 && !reports[0].Success && a.PendingBytes == 0, "Timeout not reported");
        Check(!a.Send("peer", new byte[1], MessageKind.Binary, true, 1000, out _), "Failed channel continued");
        a.ResetPeer("peer", 1000); Check(a.Send("peer", Array.Empty<byte>(), MessageKind.Binary, true, 1000, out _), "Reset failed");
        settings.Limits.MaxPendingMessages = 1;
        Check(!a.Send("peer", new byte[1], MessageKind.Binary, true, 1000, out _), "Queue overflow accepted");

        bool allowReceive = false; int delivered = 0; double clock = 0; UdpProtocol sender = null, receiver = null;
        sender = new UdpProtocol(new UdpOptions { Limits = Limits(), RetryMilliseconds = 10 }, (p, bytes) => receiver.Input("sender", bytes, clock), m => true);
        receiver = new UdpProtocol(new UdpOptions { Limits = Limits(), RetryMilliseconds = 10 }, (p, bytes) => sender.Input("receiver", bytes, clock), m => { if (!allowReceive) return false; delivered++; return true; });
        sender.Send("receiver", new byte[10000], MessageKind.Binary, true, clock, out _);
        for (clock = 0; clock < 50; clock += 5) sender.Tick(clock);
        Check(sender.PendingMessages == 1, "ACK sent before receive queue accepted payload");
        allowReceive = true;
        for (; clock < 2000 && sender.PendingMessages > 0; clock += 5) sender.Tick(clock);
        Check(delivered == 1 && sender.PendingMessages == 0, "Backpressure retry failed");
    }
    private static async Task UdpLoopback()
    {
        int arrived = 0, delivered = 0;
        using (var receiver = new UdpTransport("127.0.0.1", 0, new UdpOptions { Limits = Limits() }, m => { Interlocked.Increment(ref arrived); return m.Data.Length == 100000; }))
        using (var sender = new UdpTransport("127.0.0.1", 0, new UdpOptions { Limits = Limits() }, m => true))
        {
            sender.Delivery += d => { if (d.Success) Interlocked.Increment(ref delivered); };
            Check(sender.SendTo(new byte[100000], "127.0.0.1", receiver.LocalPort, true, MessageKind.Binary, out _), "UDP send failed");
            await Wait(() => arrived == 1 && delivered == 1);
            receiver.Dispose(); sender.Dispose(); await Task.WhenAll(receiver.Completion, sender.Completion);
        }
    }
    private static void UdpIntegrity()
    {
        var settings = new UdpOptions { Limits = Limits(), DatagramBytes = 600, RetryMilliseconds = 10, ReassemblyTimeoutMs = 100, PeerIdleTimeoutMs = 1000 };
        var packets = new List<byte[]>(); var received = new List<NetworkMessage>();
        var sender = new UdpProtocol(settings, (p, bytes) => packets.Add(bytes), m => true);
        var receiver = new UdpProtocol(settings, (p, bytes) => { }, m => { received.Add(m); return true; });
        var content = new byte[5000]; new Random(9).NextBytes(content);
        sender.Send("receiver", content, MessageKind.Binary, false, 0, out _);
        for (int i = 0; i < 100; i++) sender.Tick(i * 5);
        foreach (var packet in packets) { var corrupt = (byte[])packet.Clone(); corrupt[40] ^= 1; receiver.Input("sender", corrupt, 0); }
        Check(received.Count == 0 && receiver.ReassemblyBytes == 0, "Corrupt datagram accepted");
        foreach (var packet in packets.AsEnumerable().Reverse()) receiver.Input("sender", packet, 1);
        foreach (var packet in packets) receiver.Input("sender", packet, 2);
        Check(received.Count == 1 && received[0].Data.SequenceEqual(content), "Ordinary reassembly or duplicate suppression failed");
        packets.Clear(); sender.Send("receiver", Array.Empty<byte>(), MessageKind.Text, false, 500, out _); sender.Tick(500);
        foreach (var packet in packets) receiver.Input("sender", packet, 500);
        Check(received.Count == 2 && received[1].Data.Length == 0, "Empty UDP failed");
        packets.Clear(); sender.Send("receiver", content, MessageKind.Binary, false, 600, out _); sender.Tick(600);
        receiver.Input("sender", packets[0], 600); Check(receiver.ReassemblyBytes > 0, "Missing fragment not cached"); receiver.Tick(800);
        Check(receiver.ReassemblyBytes == 0, "Partial UDP cache not expired");

        UdpProtocol a = null, b = null; double now = 0; int delivered = 0, ackCount = 0, reports = 0;
        a = new UdpProtocol(settings, (p, bytes) => b.Input("a", bytes, now), m => true, d => { Check(d.Success, "Lost ACK failed delivery"); reports++; });
        b = new UdpProtocol(settings, (p, bytes) => { if (bytes[5] == 2 && ++ackCount <= 2) return; a.Input("b", bytes, now); }, m => { delivered++; return true; });
        a.Send("b", content, MessageKind.Binary, true, 0, out _);
        for (; now < 2000 && reports == 0; now += 5) a.Tick(now);
        Check(delivered == 1 && reports == 1 && ackCount >= 3, "Lost ACK caused duplicate delivery or missing report: delivered=" + delivered + " reports=" + reports + " ackCount=" + ackCount);
    }
    private static async Task HttpLoopback()
    {
        using (var server = new HttpServerTransport("127.0.0.1", 0, Limits(), r => {
            if (r.Path == "/wait") return true;
            r.Respond(new HttpReply(200, r.Data, "application/octet-stream")); return true;
        }, requestTimeoutMs: 1000))
        using (var client = new HttpClient())
        {
            string url = "http://127.0.0.1:" + server.Port;
            var bytes = new byte[] { 0, 1, 255, 50 };
            using (var response = await client.PostAsync(url + "/echo", new ByteArrayContent(bytes))) Check((await response.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes), "HTTP binary mismatch");
            using (var response = await client.GetAsync(url + "/wait")) Check((int)response.StatusCode == 504, "HTTP handler timeout failed");
            using (var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Options, url + "/echo"))) Check((int)response.StatusCode == 204 && response.Headers.Contains("Access-Control-Allow-Origin"), "CORS failed");
            using (var socket = new TcpClient())
            {
                await socket.ConnectAsync("127.0.0.1", server.Port);
                var wire = Encoding.ASCII.GetBytes("POST /chunk HTTP/1.1\r\nHost: localhost\r\nTransfer-Encoding: chunked\r\n\r\n3\r\nabc\r\n2\r\nde\r\n0\r\n\r\n");
                await socket.GetStream().WriteAsync(wire, 0, wire.Length);
                using (var reader = new StreamReader(socket.GetStream())) { string response = await reader.ReadToEndAsync(); Check(response.EndsWith("abcde"), "Chunked HTTP failed"); }
            }
        }
    }
    private static async Task WebSocketLoopback()
    {
        using (var server = new WebSocketTransport(Limits()))
        using (var client = new WebSocketTransport(Limits()))
        {
            int received = 0;
            server.MessageReceived += m => server.Send(m.Data, m.PeerId, m.Kind);
            client.MessageReceived += m => { Check(m.Text == "WebSocket 你好\0", "WS data mismatch"); Interlocked.Increment(ref received); };
            server.Listen("127.0.0.1", 0, "/wire"); string url = "ws://127.0.0.1:" + server.ListeningPort + "/wire";
            await client.ConnectAsync(url); Check(client.Send(Encoding.UTF8.GetBytes("WebSocket 你好\0"), null, MessageKind.Text), "WS send failed"); await Wait(() => received == 1);
            using (var standard = new ClientWebSocket())
            using (var timeout = new CancellationTokenSource(5000))
            {
                await standard.ConnectAsync(new Uri(url), timeout.Token);
                byte[] bytes = new byte[40000]; new Random(6).NextBytes(bytes);
                await standard.SendAsync(new ArraySegment<byte>(bytes, 0, 15000), WebSocketMessageType.Binary, false, timeout.Token);
                await standard.SendAsync(new ArraySegment<byte>(bytes, 15000, 25000), WebSocketMessageType.Binary, true, timeout.Token);
                var output = new byte[50000]; int length = 0; WebSocketReceiveResult result;
                do { result = await standard.ReceiveAsync(new ArraySegment<byte>(output, length, output.Length - length), timeout.Token); length += result.Count; } while (!result.EndOfMessage);
                Check(length == bytes.Length && output.Take(length).SequenceEqual(bytes), "Standard fragmented WS failed");
            }
        }
    }
}
