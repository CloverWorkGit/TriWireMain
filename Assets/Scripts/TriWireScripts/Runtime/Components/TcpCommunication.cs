using System;
using UnityEngine;

namespace TriWire
{
    [AddComponentMenu("TriWire/TCP 通信")]
    public sealed class TcpCommunication : TriWireComponent
    {
        [Header("TCP 配置")]
        [Tooltip("启动监听，允许其他设备主动连接。")]
        public bool listen = true;
        [Tooltip("监听地址；0.0.0.0 监听所有 IPv4 网卡。")]
        public string bindAddress = "0.0.0.0";
        [Range(0, 65535)] public int listenPort = 19001;
        [Tooltip("打开时主动连接远程服务器，可与监听同时启用。")]
        public bool connectOnOpen;
        public string remoteHost = "127.0.0.1";
        [Range(1, 65535)] public int remotePort = 19001;
        [Tooltip("主动连接断开或失败后自动重连；不会重放发送过的消息。")]
        public bool autoReconnect;
        [Min(0.1f)] public float reconnectDelaySeconds = 2;
#if !UNITY_WEBGL || UNITY_EDITOR
        private TcpTransport transport;
        private string outgoingPeer;
        private bool connecting;
        private float nextReconnect;
        public override bool IsRunning => transport != null && transport.IsRunning;
        public string[] PeerIds => transport?.PeerIds ?? Array.Empty<string>();
        public int ListeningPort => transport?.ListeningPort ?? 0;
#else
        public override bool IsRunning => false;
        public string[] PeerIds => Array.Empty<string>();
        public int ListeningPort => 0;
#endif

        public override void Open()
        {
            Close(); int version = BeginGeneration();
#if !UNITY_WEBGL || UNITY_EDITOR
            try
            {
                transport = new TcpTransport(MakeOptions());
                transport.MessageReceived += m => Received(version, m);
                transport.PeerConnected += p => Connected(version, p);
                transport.PeerDisconnected += p => { Disconnected(version, p); Post(version, () => { if (outgoingPeer == p) { outgoingPeer = null; nextReconnect = Time.unscaledTime + reconnectDelaySeconds; } }); };
                transport.Error += e => BackgroundError(version, e);
                if (listen) transport.Listen(bindAddress, listenPort);
                if (connectOnOpen) Connect();
            }
            catch (Exception ex) { Close(); ReportError(ex.Message); }
#else
            ReportError("WebGL 不支持原生 TCP，请使用 WebSocket 或 HTTP。");
#endif
        }

        public async void Connect()
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            var current = transport;
            if (current == null || connecting || outgoingPeer != null) return;
            int version = Generation; connecting = true;
            try
            {
                string peer = await current.ConnectAsync(remoteHost, remotePort);
                if (transport == current && Array.IndexOf(current.PeerIds, peer) >= 0) outgoingPeer = peer;
            }
            catch (Exception ex) { BackgroundError(version, "TCP 连接失败：" + ex.Message); }
            finally { if (transport == current) { connecting = false; nextReconnect = Time.unscaledTime + Mathf.Max(0.1f, reconnectDelaySeconds); } }
#endif
        }

        public override bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try { bool sent = transport != null && transport.Send(data, peerId, kind); if (sent) SentBytes += data.Length; return sent; }
            catch (Exception ex) { ReportError(ex.Message); }
#endif
            return false;
        }
        public int Broadcast(byte[] data, MessageKind kind = MessageKind.Binary)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try { int count = transport?.Broadcast(data, kind) ?? 0; SentBytes += (long)(data?.Length ?? 0) * count; return count; }
            catch (Exception ex) { ReportError(ex.Message); }
#endif
            return 0;
        }
        public void Disconnect(string peerId)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            transport?.Disconnect(peerId);
#endif
        }
        public override void Close()
        {
            EndGeneration();
#if !UNITY_WEBGL || UNITY_EDITOR
            var old = transport; transport = null; outgoingPeer = null; connecting = false; old?.Dispose();
#endif
        }
        protected override void Update()
        {
            base.Update();
#if !UNITY_WEBGL || UNITY_EDITOR
            if (autoReconnect && connectOnOpen && IsRunning && outgoingPeer == null && !connecting && Time.unscaledTime >= nextReconnect) Connect();
#endif
        }
    }
}
