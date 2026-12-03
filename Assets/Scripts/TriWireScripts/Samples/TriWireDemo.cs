using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TriWire.Samples
{
    [AddComponentMenu("TriWire/示例/网络收发面板")]
    public sealed class TriWireDemo : MonoBehaviour
    {
        private int protocol;
        private bool serverMode;
        private string host = "127.0.0.1", port = "19000", text = "你好，TriWire";
        private bool reliableUdp = true;
        private TriWireComponent current;
        private readonly Queue<string> logs = new Queue<string>();
        private Vector2 scroll;
        private void OnDisable() { if (current != null) { current.Close(); Destroy(current.gameObject); current = null; } }
        private void Log(string value) { logs.Enqueue(DateTime.Now.ToString("HH:mm:ss") + " " + value); while (logs.Count > 60) logs.Dequeue(); }
        private void Open()
        {
            if (!int.TryParse(port, out int number) || number < 1 || number > 65535) { Log("请输入有效端口。"); return; }
            if (current != null) { current.Close(); Destroy(current.gameObject); }
            var go = new GameObject("TriWire 示例连接"); go.transform.SetParent(transform);
            if (protocol == 0)
            {
                var udp = go.AddComponent<UdpCommunication>(); udp.localPort = serverMode ? number : 0;
                udp.destinations.Add(new UdpDestination { address = host, port = number, reliable = reliableUdp }); current = udp;
                udp.DeliveryCompleted += report => Log("可靠发送 " + report.MessageId + "：" + (report.Success ? "成功" : report.Reason));
            }
            else if (protocol == 1)
            {
                var tcp = go.AddComponent<TcpCommunication>(); tcp.listen = serverMode; tcp.listenPort = number;
                tcp.connectOnOpen = !serverMode; tcp.remoteHost = host; tcp.remotePort = number; current = tcp;
            }
            else if (protocol == 2)
            {
                var ws = go.AddComponent<WebSocketCommunication>(); ws.listen = serverMode; ws.listenPort = number;
                ws.connectOnOpen = !serverMode; ws.url = "ws://" + host + ":" + number + "/"; current = ws;
            }
            else
            {
                var http = go.AddComponent<HttpCommunication>(); http.listen = serverMode; http.listenPort = number;
                http.defaultUrl = "http://" + host + ":" + number + "/echo";
                http.RequestReceived += request => { Log("请求 " + request.Method + " " + request.Path + "：" + request.Text); request.Respond(new HttpReply(200, request.Data, "application/octet-stream")); };
                http.ResponseReceived += response => Log("响应 " + response.StatusCode + "：" + response.Text); current = http;
            }
            current.Error += Log;
            current.PeerConnected += peer => Log("已连接 " + peer);
            current.PeerDisconnected += peer => Log("已断开 " + peer);
            current.MessageReceived += message => {
                Log("收到 " + message.PeerId + "：" + message.Text);
                if (serverMode && !(current is HttpCommunication)) current.Send(message.Data, message.PeerId, message.Kind);
            };
            current.Open(); Log(current.IsRunning ? "通信已打开" : "通信打开失败");
        }
        private void Send()
        {
            if (current == null || !current.IsRunning) { Log("请先打开通信。"); return; }
            bool sent;
            byte[] data = Encoding.UTF8.GetBytes(text);
            if (current is TcpCommunication tcp && serverMode) sent = tcp.Broadcast(data, MessageKind.Text) > 0;
            else if (current is WebSocketCommunication ws && serverMode) sent = ws.Broadcast(data, MessageKind.Text) > 0;
            else sent = current.SendText(text);
            Log(sent ? "已提交发送：" + text : "未提交发送，请检查目标、连接和队列。");
        }
        private void OnGUI()
        {
            float width = Mathf.Max(100, Mathf.Min(760, Screen.width - 24));
            GUILayout.BeginArea(new Rect(12, 12, width, Mathf.Max(100, Screen.height - 24)), GUI.skin.box);
            scroll = GUILayout.BeginScrollView(scroll);
            GUILayout.Label("TriWire 网络收发");
            using (new DisabledGui(current != null && current.IsRunning))
            {
                int selection = GUILayout.Toolbar(protocol, new[] { "UDP", "TCP", "WebSocket", "HTTP" });
                if (selection != protocol) { protocol = selection; port = (19000 + protocol).ToString(); }
                serverMode = GUILayout.Toggle(serverMode, "服务端 / 自动回复");
                GUILayout.Label("远程主机"); host = GUILayout.TextField(host);
                GUILayout.Label("端口"); port = GUILayout.TextField(port);
                if (protocol == 0) reliableUdp = GUILayout.Toggle(reliableUdp, "可靠有序 UDP");
            }
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("打开")) Open();
            if (GUILayout.Button("关闭")) { if (current != null) current.Close(); Log("通信已关闭"); }
            if (GUILayout.Button("清空日志")) logs.Clear();
            GUILayout.EndHorizontal();
            GUILayout.Label("消息"); text = GUILayout.TextField(text);
            if (GUILayout.Button("发送")) Send();
            if (current != null) GUILayout.Label("发送 " + current.SentBytes + " B   接收 " + current.ReceivedBytes + " B");
            var logStyle = new GUIStyle(GUI.skin.label) { wordWrap = true };
            foreach (string value in logs) GUILayout.Label(value, logStyle);
            GUILayout.EndScrollView(); GUILayout.EndArea();
        }
        private sealed class DisabledGui : IDisposable
        {
            private readonly bool previous;
            internal DisabledGui(bool disabled) { previous = GUI.enabled; GUI.enabled = previous && !disabled; }
            public void Dispose() { GUI.enabled = previous; }
        }
    }
}
