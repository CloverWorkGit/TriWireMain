using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class TriWireImport
{
    static TriWireImport() { EditorApplication.update += Poll; AssetDatabase.importPackageCompleted += Imported; }
    public static void Run()
    {
        SessionState.SetBool("TriWire.ImportPending", true);
        SessionState.SetBool("TriWire.ImportExtracted", false);
        SessionState.SetString("TriWire.ImportStarted", DateTime.UtcNow.ToString("O"));
        string package = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../Distribution~/TriWire-1.0.0.unitypackage"));
        AssetDatabase.ImportPackage(package, false);
        AssetDatabase.Refresh();
    }
    private static void Imported(string name)
    {
        SessionState.SetBool("TriWire.ImportExtracted", true);
        SessionState.SetString("TriWire.ImportExtractedAt", DateTime.UtcNow.ToString("O"));
    }
    private static void Poll()
    {
        if (!SessionState.GetBool("TriWire.ImportPending", false) || EditorApplication.isCompiling || EditorApplication.isUpdating) return;
        if (!SessionState.GetBool("TriWire.ImportExtracted", false))
        {
            string manifest = Path.Combine(Application.dataPath, "TriWire/Plugins/Android/TriWire.androidlib/AndroidManifest.xml");
            var udp = Type.GetType("TriWire.UdpCommunication, TriWire.Runtime");
            if (!File.Exists(manifest) || udp?.GetField("holdAndroidMulticastLock") == null) return;
            Imported("TriWire");
        }
        if ((DateTime.UtcNow - DateTime.Parse(SessionState.GetString("TriWire.ImportExtractedAt", ""))).TotalSeconds < 2) return;
        if (Type.GetType("TriWire.UdpCommunication, TriWire.Runtime") == null)
        {
            if ((DateTime.UtcNow - DateTime.Parse(SessionState.GetString("TriWire.ImportStarted", ""))).TotalSeconds < 90) return;
        }
        SessionState.SetBool("TriWire.ImportPending", false); Verify();
    }
    public static void Verify()
    {
        try
        {
            foreach (string type in new[] { "UdpCommunication", "TcpCommunication", "WebSocketCommunication", "HttpCommunication" })
            {
                var componentType = Type.GetType("TriWire." + type + ", TriWire.Runtime");
                if (componentType == null) throw new Exception("Runtime type missing: " + type);
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/TriWire/Samples/Prefabs/" + type + ".prefab");
                if (prefab == null || prefab.GetComponent(componentType) == null || GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(prefab) != 0) throw new Exception("Prefab missing component: " + type);
            }
            if (Type.GetType("TriWire.Editor.TriWireTools, TriWire.Editor") == null) throw new Exception("Editor tools missing");
            if (Type.GetType("TriWire.UdpCommunication, TriWire.Runtime").GetField("holdAndroidMulticastLock") == null) throw new Exception("Latest Android multicast option missing");
            string manifest = Path.Combine(Application.dataPath, "TriWire/Plugins/Android/TriWire.androidlib/AndroidManifest.xml");
            if (!File.Exists(manifest) || !File.ReadAllText(manifest).Contains("CHANGE_WIFI_MULTICAST_STATE")) throw new Exception("Android library missing from import");
            var scene = EditorSceneManager.OpenScene("Assets/TriWire/Samples/TriWireDemo.unity");
            foreach (var go in scene.GetRootGameObjects()) if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go) != 0) throw new Exception("Demo scene has missing scripts");
            string result = "PASS clean Unity 2022.3.50f1c1 unitypackage import, component prefabs, editor assembly and demo scene";
            File.WriteAllText(Path.GetFullPath(Path.Combine(Application.dataPath, "../../UnityImport.result")), result);
            Debug.Log("TRIWIRE_IMPORT_PASS " + result); EditorApplication.Exit(0);
        }
        catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
    }
}
