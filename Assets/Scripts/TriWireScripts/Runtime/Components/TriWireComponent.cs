using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace TriWire
{
    public abstract class TriWireComponent : MonoBehaviour
    {
        [Header("通用配置")]
        [Tooltip("启用组件时自动打开通信。")]
        public bool autoOpen;
        [Tooltip("单条消息最大字节数；大消息会占用对应内存。")]
        [Min(1)] public int maxMessageBytes = 4 * 1024 * 1024;
        [Tooltip("最大连接数或 UDP 对端数。")]
        [Min(1)] public int maxPeers = 32;
        [Tooltip("每个连接的待发送消息数量上限。")]
        [Min(1)] public int maxPendingMessages = 128;
        [Tooltip("通信缓存上限，单位 MiB。")]
        [Min(1)] public int maxBufferedMiB = 32;
        [Tooltip("等待主线程处理的事件数量上限。")]
        [Min(1)] public int maxQueuedEvents = 1024;
        [Tooltip("等待主线程处理的接收数据总量上限，单位 MiB。")]
        [Min(1)] public int maxQueuedReceiveMiB = 32;
        [Tooltip("每帧最多处理的回调数量。")]
        [Min(1)] public int maxDispatchPerFrame = 128;
        [Tooltip("连接超时，毫秒。")]
        [Min(1)] public int connectTimeoutMs = 10000;
        [Tooltip("发送超时，毫秒。")]
        [Min(1)] public int sendTimeoutMs = 15000;
        [Tooltip("接收空闲超时，毫秒；0 表示不限制。")]
        [Min(0)] public int receiveTimeoutMs;

        public event Action<NetworkMessage> MessageReceived;
        public event Action<string> PeerConnected;
        public event Action<string> PeerDisconnected;
        public event Action<string> Error;
        public static event Action<string> Diagnostic;
        public abstract bool IsRunning { get; }
        public long ReceivedBytes { get; private set; }
        public long SentBytes { get; protected set; }
        public long DroppedEvents { get { lock (eventGate) return dropped; } }
        public int QueuedEvents { get { lock (eventGate) return callbacks.Count; } }

        private readonly object eventGate = new object();
        private readonly Queue<QueuedCallback> callbacks = new Queue<QueuedCallback>();
        private long queuedBytes;
        private long dropped;
        private long reportedDropped;
        private int generation;
        private bool acceptsCallbacks;
        protected int Generation { get { lock (eventGate) return generation; } }
        private struct QueuedCallback { public Action Action; public int Bytes; }

        public abstract void Open();
        public abstract void Close();
        public abstract bool Send(byte[] data, string peerId = null, MessageKind kind = MessageKind.Binary);
        public bool SendText(string text, string peerId = null) => Send(Encoding.UTF8.GetBytes(text ?? throw new ArgumentNullException(nameof(text))), peerId, MessageKind.Text);
        public bool SendJson<T>(T value, string peerId = null) => SendText(JsonUtility.ToJson(value), peerId);
        public static T ParseJson<T>(NetworkMessage message) => JsonUtility.FromJson<T>(message.Text);

        protected virtual void OnEnable() { BeginGeneration(); if (autoOpen) Open(); }
        protected virtual void OnDisable() { Close(); EndGeneration(); }
        protected virtual void OnDestroy() { Close(); EndGeneration(); }

        protected int BeginGeneration()
        {
            lock (eventGate) { generation++; acceptsCallbacks = true; callbacks.Clear(); queuedBytes = 0; return generation; }
        }
        protected void EndGeneration()
        {
            lock (eventGate) { generation++; acceptsCallbacks = false; callbacks.Clear(); queuedBytes = 0; }
        }
        protected bool Post(int sourceGeneration, Action action, int bytes = 0)
        {
            lock (eventGate)
            {
                if (!acceptsCallbacks || generation != sourceGeneration) return false;
                if (callbacks.Count >= Math.Max(1, maxQueuedEvents) || queuedBytes + bytes > (long)Math.Max(1, maxQueuedReceiveMiB) * 1024 * 1024) { dropped++; return false; }
                callbacks.Enqueue(new QueuedCallback { Action = action, Bytes = bytes }); queuedBytes += bytes;
                return true;
            }
        }
        protected bool Received(int sourceGeneration, NetworkMessage message)
        {
            return Post(sourceGeneration, () => { ReceivedBytes += message.Data.Length; MessageReceived?.Invoke(message); }, message.Data.Length);
        }
        protected void Connected(int sourceGeneration, string peer) => Post(sourceGeneration, () => { Log("已连接 " + peer); PeerConnected?.Invoke(peer); });
        protected void Disconnected(int sourceGeneration, string peer) => Post(sourceGeneration, () => { Log("已断开 " + peer); PeerDisconnected?.Invoke(peer); });
        protected void BackgroundError(int sourceGeneration, string error) => Post(sourceGeneration, () => ReportError(error));
        protected void ReportError(string error)
        {
            Log(error);
            if (Error != null) Error.Invoke(error); else Debug.LogWarning("[TriWire] " + error, this);
        }
        protected void Log(string text) => Diagnostic?.Invoke(GetType().Name + ": " + text);

        protected TransportOptions MakeOptions()
        {
            var options = new TransportOptions {
                MaxMessageBytes = maxMessageBytes, MaxPeers = maxPeers, MaxPendingMessages = maxPendingMessages,
                MaxBufferedBytes = (long)maxBufferedMiB * 1024 * 1024, ConnectTimeoutMs = connectTimeoutMs,
                SendTimeoutMs = sendTimeoutMs, ReceiveTimeoutMs = receiveTimeoutMs
            };
            options.Validate();
            return options;
        }

        protected virtual void Update()
        {
            for (int i = 0; i < Math.Max(1, maxDispatchPerFrame); i++)
            {
                QueuedCallback callback;
                lock (eventGate)
                {
                    if (callbacks.Count == 0) break;
                    callback = callbacks.Dequeue(); queuedBytes -= callback.Bytes;
                }
                try { callback.Action(); } catch (Exception ex) { Debug.LogException(ex, this); }
            }
            long total = DroppedEvents;
            if (total != reportedDropped)
            {
                long difference = total - reportedDropped; reportedDropped = total;
                ReportError("主线程事件队列已满，丢弃 " + difference + " 个事件；请提高队列上限或加快消费。");
            }
        }
    }
}
