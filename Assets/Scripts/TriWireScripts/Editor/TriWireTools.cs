#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace TriWire.Editor
{
    public sealed class TriWireTools : EditorWindow
    {
        private readonly Queue<string> messages = new Queue<string>();
        private Vector2 scroll;
        private double nextRefresh;
        [MenuItem("工具/TriWire/网络调试窗口")]
        public static void ShowWindow() => GetWindow<TriWireTools>("TriWire 网络调试");
        private void OnEnable() { TriWireComponent.Diagnostic += Log; EditorApplication.update += Refresh; }
        private void OnDisable() { TriWireComponent.Diagnostic -= Log; EditorApplication.update -= Refresh; }
        private void Refresh() { if (EditorApplication.timeSinceStartup > nextRefresh) { nextRefresh = EditorApplication.timeSinceStartup + .25; Repaint(); } }
        private void Log(string text)
        {
            messages.Enqueue(DateTime.Now.ToString("HH:mm:ss.fff") + " " + text);
            while (messages.Count > 300) messages.Dequeue(); Repaint();
        }
        private void OnGUI()
        {
            EditorGUILayout.LabelField("场景通信组件", EditorStyles.boldLabel);
            foreach (var component in FindObjectsOfType<TriWireComponent>(true))
            {
                EditorGUILayout.BeginHorizontal();
                if (GUILayout.Button(component.name + " / " + component.GetType().Name, EditorStyles.linkLabel)) Selection.activeObject = component;
                GUILayout.Label(component.IsRunning ? "运行中" : "已关闭", GUILayout.Width(50));
                using (new EditorGUI.DisabledScope(!Application.isPlaying))
                {
                    if (GUILayout.Button("打开", GUILayout.Width(42))) component.Open();
                    if (GUILayout.Button("关闭", GUILayout.Width(42))) component.Close();
                }
                EditorGUILayout.EndHorizontal();
                EditorGUILayout.LabelField("发送 " + component.SentBytes + " B   接收 " + component.ReceivedBytes + " B   队列 " + component.QueuedEvents + "   丢弃 " + component.DroppedEvents);
                string[] peers = component is TcpCommunication tcp ? tcp.PeerIds : component is WebSocketCommunication ws ? ws.PeerIds : component is UdpCommunication udp ? udp.PeerIds : Array.Empty<string>();
                foreach (string peer in peers) EditorGUILayout.SelectableLabel("  " + peer, GUILayout.Height(EditorGUIUtility.singleLineHeight));
            }
            EditorGUILayout.Space(); EditorGUILayout.BeginHorizontal(); EditorGUILayout.LabelField("通信日志", EditorStyles.boldLabel);
            if (GUILayout.Button("清空", GUILayout.Width(50))) messages.Clear(); EditorGUILayout.EndHorizontal();
            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (string message in messages) EditorGUILayout.LabelField(message, EditorStyles.wordWrappedLabel);
            EditorGUILayout.EndScrollView();
        }

        internal static string PluginRoot()
        {
            foreach (string guid in AssetDatabase.FindAssets("TriWire.Runtime"))
            {
                string asset = AssetDatabase.GUIDToAssetPath(guid);
                const string suffix = "/Runtime/TriWire.Runtime.asmdef";
                if (asset.EndsWith(suffix, StringComparison.Ordinal)) return asset.Substring(0, asset.Length - suffix.Length);
            }
            throw new InvalidOperationException("没有找到 TriWire 插件目录。");
        }
        [MenuItem("工具/TriWire/导出 unitypackage")]
        public static void ExportPackage()
        {
            string output = EditorUtility.SaveFilePanel("导出 TriWire 插件", "", "TriWire-1.0.0", "unitypackage");
            if (string.IsNullOrEmpty(output)) return;
            AssetDatabase.ExportPackage(PluginRoot(), output, ExportPackageOptions.Recurse);
            Debug.Log("TriWire 已导出：" + output);
        }
        [MenuItem("工具/TriWire/创建示例对象")]
        public static void CreateDemo()
        {
            var go = new GameObject("TriWire 网络示例"); Undo.RegisterCreatedObjectUndo(go, "创建 TriWire 示例");
            // Samples are optional; avoiding a static reference keeps Editor independent of them.
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("TriWire.Samples.TriWireDemo")).FirstOrDefault(t => t != null);
            if (type == null) { DestroyImmediate(go); Debug.LogError("请先导入 TriWire Samples 目录。"); return; }
            go.AddComponent(type); Selection.activeGameObject = go; EditorSceneManager.MarkSceneDirty(go.scene);
        }
        [MenuItem("工具/TriWire/打开中文文档")]
        public static void OpenReadme()
        {
            var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(PluginRoot() + "/README.md");
            if (asset != null) AssetDatabase.OpenAsset(asset);
        }
    }
}
#endif
