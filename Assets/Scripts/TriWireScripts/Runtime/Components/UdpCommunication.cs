using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TriWire
{
    [Serializable]
    public sealed class UdpDestination
    {
        public string address = "127.0.0.1";
        [Range(1, 65535)] public int port = 19005;
        public bool reliable;
    }

    [AddComponentMenu("TriWire/UDP 通信")]
    public sealed class UdpCommunication : TriWireComponent
    {
        [Header("UDP 本地与目标")]
        public string bindAddress = "0.0.0.0";
        [Range(0, 65535)] public int localPort = 19000;
        public List<UdpDestination> destinations = new List<UdpDestination>();
        [Tooltip("允许同一端口共享绑定，组播接收通常需要启用。")]
        public bool reuseAddress;
        [Tooltip("允许发送广播；不影响普通单播。")]
        public bool enableBroadcast;
        [Tooltip("打开后自动加入组播地址列表。")]
        public bool enableMulticast;
        public List<string> multicastGroups = new List<string>();
        public string multicastInterface = "0.0.0.0";
        [Range(0, 255)] public int multicastTtl = 1;
        public bool multicastLoopback = true;
        [Tooltip("Android 启用组播时持有 Wi-Fi 组播锁；关闭通信时自动释放。")]
        public bool holdAndroidMulticastLock = true;
        [Header("UDP 分片与可靠发送")]
        [Tooltip("包含 40 字节协议头；1200 可减少 IP 层分片。")]
        [Range(128, 65507)] public int datagramBytes = 1200;
        [Min(1)] public int maxDatagramsPerSecond = 1000;
        [Min(1)] public int maxDatagramsPerTick = 64;
        [Min(10)] public int retryMilliseconds = 300;
        [Min(0)] public int maxRetries = 6;
        [Min(100)] public int reassemblyTimeoutMs = 15000;
        [Min(100)] public int peerIdleTimeoutMs = 120000;
        public event Action<DeliveryReport> DeliveryCompleted;
#if UNITY_ANDROID && !UNITY_EDITOR
        private AndroidJavaObject multicastLock;
#endif
#if !UNITY_WEBGL || UNITY_EDITOR
        private UdpTransport transport;
        public override bool IsRunning => transport != null && transport.IsRunning;
        public int BoundPort => transport?.LocalPort ?? 0;
        public string[] PeerIds => transport?.PeerIds ?? Array.Empty<string>();
#else
        public override bool IsRunning => false;
        public int BoundPort => 0;
        public string[] PeerIds => Array.Empty<string>();
#endif
        public override void Open()
        {
            Close(); int version = BeginGeneration();
#if !UNITY_WEBGL || UNITY_EDITOR
            try
            {
                var options = new UdpOptions { Limits = MakeOptions(), DatagramBytes = datagramBytes, MaxDatagramsPerSecond = maxDatagramsPerSecond,
                    MaxDatagramsPerTick = maxDatagramsPerTick, RetryMilliseconds = retryMilliseconds, MaxRetries = maxRetries,
                    ReassemblyTimeoutMs = reassemblyTimeoutMs, PeerIdleTimeoutMs = peerIdleTimeoutMs };
                transport = new UdpTransport(bindAddress, localPort, options, m => Received(version, m), reuseAddress, enableBroadcast, multicastTtl, multicastLoopback);
                transport.Delivery += d => Post(version, () => DeliveryCompleted?.Invoke(d));
                transport.Error += e => BackgroundError(version, e);
#if UNITY_ANDROID && !UNITY_EDITOR
                if (enableMulticast && holdAndroidMulticastLock) AcquireAndroidMulticastLock();
#endif
                if (enableMulticast) foreach (string group in multicastGroups) transport.JoinMulticast(group, multicastInterface);
                Log("UDP 已绑定端口 " + transport.LocalPort);
            }
            catch (Exception ex) { Close(); ReportError(ex.Message); }
#else
            ReportError("WebGL 不支持原生 UDP，请使用 WebSocket 或 HTTP。");
#endif
        }
        public bool SendTo(byte[] data, string address, int port, bool reliable = false, MessageKind kind = MessageKind.Binary)
            => SendTo(data, address, port, out _, reliable, kind);
        public bool SendTo(byte[] data, string address, int port, out uint messageId, bool reliable = false, MessageKind kind = MessageKind.Binary)
        {
            messageId = 0;
#if !UNITY_WEBGL || UNITY_EDITOR
            try { bool sent = transport != null && transport.SendTo(data, address, port, reliable, kind, out messageId); if (sent) SentBytes += data.Length; return sent; }
            catch (Exception ex) { ReportError(ex.Message); }
#endif
            return false;
        }
        public bool SendTextTo(string text, string address, int port, bool reliable = false)
            => SendTo(Encoding.UTF8.GetBytes(text ?? throw new ArgumentNullException(nameof(text))), address, port, reliable, MessageKind.Text);
        public override bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary)
        {
            if (peerId != null)
            {
                int separator = peerId.LastIndexOf(':');
                if (separator < 1 || !int.TryParse(peerId.Substring(separator + 1), out int port)) { ReportError("UDP 对端应为 IPv4地址:端口。"); return false; }
                return SendTo(data, peerId.Substring(0, separator), port, false, kind);
            }
            if (destinations.Count != 1) { ReportError("UDP 请明确指定目标；向全部配置目标发送时使用 SendToAll。"); return false; }
            var target = destinations[0]; return SendTo(data, target.address, target.port, target.reliable, kind);
        }
        public int SendToAll(byte[] data, MessageKind kind = MessageKind.Binary)
        {
            int count = 0; foreach (var target in destinations) if (SendTo(data, target.address, target.port, target.reliable, kind)) count++; return count;
        }
        public bool SendBroadcast(byte[] data, int port, string broadcastAddress = "255.255.255.255", MessageKind kind = MessageKind.Binary)
        {
            if (!enableBroadcast) { ReportError("请先启用广播，并重新打开 UDP。"); return false; }
            return SendTo(data, broadcastAddress, port, false, kind);
        }
        public bool SendMulticast(byte[] data, string group, int port, MessageKind kind = MessageKind.Binary)
        {
            if (!enableMulticast) { ReportError("请先启用组播，并重新打开 UDP。"); return false; }
            return SendTo(data, group, port, false, kind);
        }
        public void JoinMulticast(string group)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try { transport?.JoinMulticast(group, multicastInterface); } catch (Exception ex) { ReportError(ex.Message); }
#endif
        }
        public void LeaveMulticast(string group)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            try { transport?.LeaveMulticast(group); } catch (Exception ex) { ReportError(ex.Message); }
#endif
        }
        public void ResetPeer(string peerId)
        {
#if !UNITY_WEBGL || UNITY_EDITOR
            transport?.ResetPeer(peerId);
#endif
        }
        public override void Close()
        {
            EndGeneration();
#if !UNITY_WEBGL || UNITY_EDITOR
            var old = transport; transport = null; old?.Dispose();
#endif
#if UNITY_ANDROID && !UNITY_EDITOR
            ReleaseAndroidMulticastLock();
#endif
        }
#if UNITY_ANDROID && !UNITY_EDITOR
        private void AcquireAndroidMulticastLock()
        {
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var context = activity.Call<AndroidJavaObject>("getApplicationContext"))
            using (var wifi = context.Call<AndroidJavaObject>("getSystemService", "wifi"))
            {
                multicastLock = wifi.Call<AndroidJavaObject>("createMulticastLock", "TriWire.Multicast");
                multicastLock.Call("setReferenceCounted", false);
                multicastLock.Call("acquire");
            }
        }
        private void ReleaseAndroidMulticastLock()
        {
            var old = multicastLock; multicastLock = null;
            if (old == null) return;
            try { if (old.Call<bool>("isHeld")) old.Call("release"); }
            catch (Exception ex) { Debug.LogWarning("[TriWire] 释放 Android 组播锁：" + ex.Message, this); }
            finally { old.Dispose(); }
        }
#endif
    }
}
