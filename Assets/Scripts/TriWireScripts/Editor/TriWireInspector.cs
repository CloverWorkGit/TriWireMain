#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TriWire.Editor
{
    [CustomEditor(typeof(TriWireComponent), true)]
    public sealed class TriWireInspector : UnityEditor.Editor
    {
        private string text = "你好，TriWire";
        private string peer = "";
        private static readonly Dictionary<string, string> Labels = new Dictionary<string, string> {
            { "autoOpen", "启用时自动打开" }, { "maxMessageBytes", "单条消息上限（字节）" }, { "maxPeers", "最大对端 / 并发请求数" },
            { "maxPendingMessages", "每对端发送队列上限" }, { "maxBufferedMiB", "通信缓存上限（MiB）" },
            { "maxQueuedEvents", "主线程事件队列上限" }, { "maxQueuedReceiveMiB", "主线程接收缓存（MiB）" }, { "maxDispatchPerFrame", "每帧回调上限" },
            { "connectTimeoutMs", "连接超时（毫秒）" }, { "sendTimeoutMs", "发送超时（毫秒）" }, { "receiveTimeoutMs", "空闲接收超时（毫秒）" },
            { "bindAddress", "本地监听地址" }, { "localPort", "本地端口" }, { "destinations", "发送目标列表" },
            { "address", "目标 IPv4 地址" }, { "port", "目标端口" }, { "reliable", "可靠有序发送" },
            { "reuseAddress", "允许端口共享" }, { "enableBroadcast", "允许发送广播" }, { "enableMulticast", "启用组播" },
            { "multicastGroups", "自动加入的组播地址" }, { "multicastInterface", "组播网卡 IPv4 地址" },
            { "multicastTtl", "组播 TTL" }, { "multicastLoopback", "接收本机组播" }, { "datagramBytes", "数据报大小（字节）" },
            { "holdAndroidMulticastLock", "持有 Android Wi-Fi 组播锁" },
            { "maxDatagramsPerSecond", "每秒最大发送数据报数" }, { "maxDatagramsPerTick", "单次调度最大发送数" },
            { "retryMilliseconds", "初始重传间隔（毫秒）" }, { "maxRetries", "最大重传次数" },
            { "reassemblyTimeoutMs", "分片缓存超时（毫秒）" }, { "peerIdleTimeoutMs", "对端空闲回收（毫秒）" },
            { "listen", "开启服务端监听" }, { "listenPort", "监听端口" }, { "connectOnOpen", "打开时主动连接" },
            { "remoteHost", "远程主机" }, { "remotePort", "远程端口" }, { "autoReconnect", "主动连接自动重连" },
            { "reconnectDelaySeconds", "重连间隔（秒）" }, { "url", "WebSocket 地址" }, { "subprotocol", "WebSocket 子协议" },
            { "headers", "默认请求头" }, { "name", "名称" }, { "value", "值" }, { "path", "服务端路径" },
            { "allowedOrigins", "WebSocket 允许的 Origin" }, { "certificatePath", "PFX 证书路径" }, { "certificatePassword", "PFX 证书密码" },
            { "defaultUrl", "默认 HTTP 地址" }, { "requestTimeoutSeconds", "客户端请求超时（秒）" }, { "maxHeaderBytes", "请求头上限（字节）" },
            { "serverRequestTimeoutMs", "服务端请求时限（毫秒）" }, { "allowedOrigin", "HTTP 跨域允许的 Origin" }
        };

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            var property = serializedObject.GetIterator();
            bool enter = true;
            while (property.NextVisible(enter))
            {
                enter = false;
                if (property.name == "m_Script") { using (new EditorGUI.DisabledScope(true)) EditorGUILayout.PropertyField(property); continue; }
                DrawProperty(property);
            }
            serializedObject.ApplyModifiedProperties();
            var component = (TriWireComponent)target;
            EditorGUILayout.Space();
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button("打开通信")) component.Open();
                if (GUILayout.Button("关闭通信")) component.Close();
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField("运行状态", component.IsRunning ? "已打开" : "已关闭");
                EditorGUILayout.LabelField("累计发送 / 接收", component.SentBytes + " / " + component.ReceivedBytes + " 字节");
                EditorGUILayout.LabelField("等待回调 / 丢弃事件", component.QueuedEvents + " / " + component.DroppedEvents);
                peer = EditorGUILayout.TextField("目标对端（可留空）", peer);
                text = EditorGUILayout.TextField("消息文本", text);
                if (GUILayout.Button("发送文本"))
                {
                    bool sent = component.SendText(text, string.IsNullOrEmpty(peer) ? null : peer);
                    if (!sent) Debug.LogWarning("[TriWire] 发送未被接受，请检查连接、目标和队列上限。", component);
                }
            }
        }
        private static void DrawProperty(SerializedProperty property)
        {
            string label = Labels.TryGetValue(property.name, out var value) ? value : property.displayName;
            if (property.isArray && property.propertyType != SerializedPropertyType.String)
            {
                property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, new GUIContent(label, property.tooltip), true);
                if (!property.isExpanded) return;
                EditorGUI.indentLevel++;
                var size = property.FindPropertyRelative("Array.size");
                int count = Mathf.Max(0, EditorGUILayout.IntField("数量", size.intValue));
                if (count != size.intValue) property.arraySize = count;
                for (int i = 0; i < property.arraySize; i++)
                {
                    var item = property.GetArrayElementAtIndex(i);
                    if (item.propertyType == SerializedPropertyType.String) EditorGUILayout.PropertyField(item, new GUIContent("地址 " + (i + 1)));
                    else
                    {
                        item.isExpanded = EditorGUILayout.Foldout(item.isExpanded, "项目 " + (i + 1), true);
                        if (!item.isExpanded) continue;
                        EditorGUI.indentLevel++; var child = item.Copy(); var end = item.GetEndProperty(); bool first = true;
                        while (child.NextVisible(first) && !SerializedProperty.EqualContents(child, end)) { first = false; DrawProperty(child); }
                        EditorGUI.indentLevel--;
                    }
                }
                EditorGUI.indentLevel--; return;
            }
            if (property.name == "certificatePassword") property.stringValue = EditorGUILayout.PasswordField(new GUIContent(label, property.tooltip), property.stringValue);
            else EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
        }
    }
}
#endif
