using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TriWire;
using UnityEngine;

public sealed class TriWireUnitySmoke : MonoBehaviour
{
    private int mainThread;
    private async void Start()
    {
        mainThread = Thread.CurrentThread.ManagedThreadId;
        try
        {
            await Udp(); await Tcp(); await WebSocket(); await Http();
            string result = "PASS Unity 2022.3.50f1c1 Play Mode: UDP/TCP/WebSocket/HTTP, main-thread callbacks, reconnect, cancellation and lifecycle";
            Debug.Log("TRIWIRE_UNITY_SMOKE_PASS " + result);
#if UNITY_EDITOR
            File.WriteAllText(UnityEditor.SessionState.GetString("TriWire.ValidationResult", ""), result);
            UnityEditor.EditorApplication.Exit(0);
#endif
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
#if UNITY_EDITOR
            File.WriteAllText(UnityEditor.SessionState.GetString("TriWire.ValidationResult", ""), "FAIL " + ex);
            UnityEditor.EditorApplication.Exit(1);
#endif
        }
    }
    private static void Check(bool success, string reason) { if (!success) throw new Exception(reason); }
    private void CheckThread() => Check(Thread.CurrentThread.ManagedThreadId == mainThread, "Callback was not on Unity main thread");
    private static async Task Wait(Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done()) { if (clock.ElapsedMilliseconds > 12000) throw new TimeoutException("Unity smoke timed out"); await Task.Delay(10); }
    }
    private T Create<T>() where T : Component { var go = new GameObject(typeof(T).Name); go.transform.SetParent(transform); return go.AddComponent<T>(); }
    private async Task Udp()
    {
        var a = Create<UdpCommunication>(); var b = Create<UdpCommunication>(); a.localPort = b.localPort = 0;
        int received = 0, delivered = 0;
        b.MessageReceived += m => { CheckThread(); Check(m.Data.Length == 100000, "UDP length"); received++; b.SendText("回复", m.PeerId); };
        a.MessageReceived += m => { CheckThread(); Check(m.Text == "回复", "UDP reply"); received++; };
        a.DeliveryCompleted += d => { CheckThread(); if (d.Success) delivered++; };
        a.Open(); b.Open(); Check(a.IsRunning && b.IsRunning, "UDP open");
        Check(a.SendTo(new byte[100000], "127.0.0.1", b.BoundPort, true), "UDP send");
        await Wait(() => received == 2 && delivered == 1);
        b.enabled = false; Check(!b.IsRunning, "UDP disable"); b.enabled = true; b.Open(); Check(b.IsRunning, "UDP reopen");
        a.Close(); b.Close(); Debug.Log("TRIWIRE_UNITY_UDP_PASS");
    }
    private async Task Tcp()
    {
        var server = Create<TcpCommunication>(); server.listen = true; server.listenPort = 0; server.Open();
        var client = Create<TcpCommunication>(); client.listen = false; client.connectOnOpen = true; client.remotePort = server.ListeningPort;
        client.autoReconnect = true; client.reconnectDelaySeconds = .1f;
        int replies = 0;
        server.MessageReceived += m => { CheckThread(); server.SendText(m.Text, m.PeerId); };
        client.PeerConnected += p => { CheckThread(); client.SendText("TCP\0中文", p); };
        client.MessageReceived += m => { CheckThread(); Check(m.Text == "TCP\0中文", "TCP reply"); replies++; };
        client.Open(); await Wait(() => replies == 1); server.Disconnect(server.PeerIds[0]); await Wait(() => replies >= 2);
        client.Close(); server.Close(); Debug.Log("TRIWIRE_UNITY_TCP_PASS");
    }
    private async Task WebSocket()
    {
        var server = Create<WebSocketCommunication>(); server.listen = true; server.listenPort = 0; server.connectOnOpen = false; server.Open();
        var client = Create<WebSocketCommunication>(); client.url = "ws://127.0.0.1:" + server.ListeningPort + "/";
        int replies = 0;
        server.MessageReceived += m => { CheckThread(); server.Send(m.Data, m.PeerId, m.Kind); };
        client.PeerConnected += p => { CheckThread(); client.SendText("WS\0中文", p); };
        client.MessageReceived += m => { CheckThread(); Check(m.Text == "WS\0中文", "WS reply"); replies++; };
        client.Open(); await Wait(() => replies == 1); client.Close(); server.Close(); Debug.Log("TRIWIRE_UNITY_WS_PASS");
    }
    private async Task Http()
    {
        var server = Create<HttpCommunication>(); server.listen = true; server.listenPort = 0;
        server.RequestReceived += request => { CheckThread(); if (request.Path != "/wait") request.Respond(new HttpReply(200, request.Data, "application/octet-stream")); };
        server.Open();
        var client = Create<HttpCommunication>(); string url = "http://127.0.0.1:" + server.ListeningPort;
        int callbacks = 0; client.ResponseReceived += r => { CheckThread(); callbacks++; };
        var operation = client.PostText(url + "/echo", "HTTP\0中文", response => CheckThread());
        await Wait(() => operation.IsDone && callbacks == 1);
        Check(operation.Response.IsSuccess && operation.Response.Text == "HTTP\0中文", "UnityWebRequest response");
        var canceled = client.Get(url + "/wait"); canceled.Cancel(); Check(canceled.IsDone && canceled.Response.Error != null, "HTTP cancellation");
        var closed = client.Get(url + "/wait"); client.Close(); Check(closed.IsDone && closed.Response.Error != null, "HTTP close cancellation");
        server.Close(); Debug.Log("TRIWIRE_UNITY_HTTP_PASS");
    }
}
