using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VrWebView.EditorTools
{
    /// <summary>
    /// A scene and prefab showing one page whose address the user cannot edit.
    /// Set Home Url on the prefab before building; it is baked into the player.
    /// </summary>
    public static class FixedUrlScene
    {
        public const string ScenePath = "Assets/Scenes/FixedUrl.unity";
        public const string PrefabPath = "Assets/Prefabs/FixedUrlWebPanel.prefab";
        const string DefaultUrl = "https://www.youtube.com";

        /// <summary>Creates whatever is missing. An existing prefab, and so its URL, is never overwritten.</summary>
        [MenuItem("VR WebView/Create Fixed URL Scene", priority = 2)]
        public static void CreateIfMissing()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab == null) prefab = CreatePrefab();
            if (!File.Exists(ScenePath)) CreateScene(prefab);
        }

        static GameObject CreatePrefab()
        {
            Directory.CreateDirectory("Assets/Prefabs");
            var go = new GameObject("FixedUrlWebPanel");
            try
            {
                var panel = new SerializedObject(go.AddComponent<WebBrowserPanel>());
                panel.FindProperty("homeUrl").stringValue = DefaultUrl;
                panel.FindProperty("lockUrl").boolValue = true;
                panel.ApplyModifiedPropertiesWithoutUndo();

                var prefab = PrefabUtility.SaveAsPrefabAsset(go, PrefabPath);
                if (prefab == null) throw new InvalidOperationException("Could not save " + PrefabPath);
                return prefab;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        static void CreateScene(GameObject prefab)
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            Directory.CreateDirectory("Assets/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("VR Bootstrap").AddComponent<VrBootstrap>();
            PrefabUtility.InstantiatePrefab(prefab, scene);
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new InvalidOperationException("Could not save " + ScenePath);
        }
    }
}
