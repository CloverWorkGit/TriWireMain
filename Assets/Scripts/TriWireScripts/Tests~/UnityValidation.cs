using System;
using System.IO;
using TriWire;
using TriWire.Samples;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class TriWireValidation
{
    public static void Run()
    {
        try
        {
            string tests = Path.GetFullPath(Path.Combine(Application.dataPath, "../.."));
            string root = Path.GetFullPath(Path.Combine(tests, ".."));
            SessionState.SetString("TriWire.ValidationResult", Path.Combine(tests, "UnityValidation.result"));
            if (!AssetDatabase.IsValidFolder("Assets/TriWire/Samples/Prefabs")) AssetDatabase.CreateFolder("Assets/TriWire/Samples", "Prefabs");
            Type[] types = { typeof(UdpCommunication), typeof(TcpCommunication), typeof(WebSocketCommunication), typeof(HttpCommunication), typeof(TriWireDemo) };
            foreach (Type type in types)
            {
                var go = new GameObject(type.Name); go.AddComponent(type);
                PrefabUtility.SaveAsPrefabAsset(go, "Assets/TriWire/Samples/Prefabs/" + type.Name + ".prefab"); UnityEngine.Object.DestroyImmediate(go);
            }
            var demoScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var camera = new GameObject("Main Camera").AddComponent<Camera>(); camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.15f, .16f, .17f);
            new GameObject("TriWire 网络示例").AddComponent<TriWireDemo>();
            EditorSceneManager.SaveScene(demoScene, "Assets/TriWire/Samples/TriWireDemo.unity");
            AssetDatabase.SaveAssets(); AssetDatabase.Refresh();
            string export = Path.Combine(root, "Distribution~/TriWire-1.0.0.unitypackage");
            AssetDatabase.ExportPackage("Assets/TriWire", export, ExportPackageOptions.Recurse);
            Debug.Log("TRIWIRE_EXPORT_OK " + export);
            var testScene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("TriWire Unity Smoke").AddComponent<TriWireUnitySmoke>();
            EditorSceneManager.SaveScene(testScene, "Assets/Validation/Smoke.unity");
            EditorApplication.isPlaying = true;
        }
        catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
    }
}
