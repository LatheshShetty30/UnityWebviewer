using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;

namespace VrWebView.EditorTools
{
    /// <summary>
    /// Configures the project for PCVR (Windows) and Quest (Android). Safe to run repeatedly.
    /// Batch mode: -executeMethod VrWebView.EditorTools.ProjectSetup.Configure
    /// </summary>
    public static class ProjectSetup
    {
        public const string ScenePath = "Assets/Scenes/Main.unity";
        const string PipelinePath = "Assets/Settings/VrWebView_URP.asset";
        const string RendererPath = "Assets/Settings/VrWebView_URP_Renderer.asset";
        const string XrSettingsPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";
        const string OpenXrLoader = "UnityEngine.XR.OpenXR.OpenXRLoader";

        static readonly string[] StandaloneFeatures =
        {
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.metaquestplus",
            "com.unity.openxr.feature.input.valveindex",
            "com.unity.openxr.feature.input.handtrackingsubsystem",
            "com.unity.openxr.feature.input.metahandtrackingaim",
            "com.unity.openxr.feature.input.handinteraction",
        };

        static readonly string[] AndroidFeatures =
        {
            "com.unity.openxr.feature.metaquest",
            "com.unity.openxr.feature.input.oculustouch",
            "com.unity.openxr.feature.input.metaquestplus",
            "com.unity.openxr.feature.input.handtrackingsubsystem",
            "com.unity.openxr.feature.input.metahandtrackingaim",
            "com.unity.openxr.feature.input.handinteraction",
        };

        [MenuItem("VR WebView/Configure Project", priority = 0)]
        public static void Configure()
        {
            ConfigurePlayer();
            ConfigureRenderPipeline();
            ConfigureXr(BuildTargetGroup.Standalone, StandaloneFeatures);
            ConfigureXr(BuildTargetGroup.Android, AndroidFeatures);
            IncludeShaders("Sprites/Default", "UI/Default");
            if (!File.Exists(ScenePath)) CreateScene();
            else AddSceneToBuild();
            FixedUrlScene.CreateIfMissing();
            var restartNeeded = EnableInputSystem();
            AssetDatabase.SaveAssets();

            Debug.Log("[VR WebView] Project configured.");
            if (restartNeeded && !Application.isBatchMode)
                EditorUtility.DisplayDialog("VR WebView", "Input handling changed. Restart the Unity editor before pressing Play or building.", "OK");
        }

        public static bool IsConfigured(BuildTargetGroup group) =>
            File.Exists(ScenePath) && XRPackageMetadataStore.IsLoaderAssigned(OpenXrLoader, group);

        static void ConfigurePlayer()
        {
            PlayerSettings.companyName = "VrWebView";
            PlayerSettings.productName = "VR WebView";
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.runInBackground = true;

            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.Mono2x);
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });

            var android = UnityEditor.Build.NamedBuildTarget.Android;
            PlayerSettings.SetApplicationIdentifier(android, "com.vrwebview.viewer");
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
            PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)34;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ASTC;
        }

        static void ConfigureRenderPipeline()
        {
            var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath);
            if (pipeline == null)
            {
                Directory.CreateDirectory("Assets/Settings");
                var renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
                AssetDatabase.CreateAsset(renderer, RendererPath);
                ResourceReloader.ReloadAllNullIn(renderer, UniversalRenderPipelineAsset.packagePath);
                EditorUtility.SetDirty(renderer);

                pipeline = UniversalRenderPipelineAsset.Create(renderer);
                pipeline.msaaSampleCount = 4;
                pipeline.supportsHDR = false;
                pipeline.shadowDistance = 0f;
                AssetDatabase.CreateAsset(pipeline, PipelinePath);
            }

            GraphicsSettings.defaultRenderPipeline = pipeline;
            var current = QualitySettings.GetQualityLevel();
            for (var i = 0; i < QualitySettings.names.Length; i++)
            {
                QualitySettings.SetQualityLevel(i, false);
                QualitySettings.renderPipeline = pipeline;
            }
            QualitySettings.SetQualityLevel(current, false);
        }

        static void ConfigureXr(BuildTargetGroup group, string[] featureIds)
        {
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.settingsKey, out XRGeneralSettingsPerBuildTarget perTarget) || perTarget == null)
            {
                Directory.CreateDirectory("Assets/XR");
                perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(XrSettingsPath);
                if (perTarget == null)
                {
                    perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(perTarget, XrSettingsPath);
                }
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.settingsKey, perTarget, true);
            }

            if (!perTarget.HasSettingsForBuildTarget(group))
                perTarget.CreateDefaultSettingsForBuildTarget(group);
            if (!perTarget.HasManagerSettingsForBuildTarget(group))
                perTarget.CreateDefaultManagerSettingsForBuildTarget(group);

            var general = perTarget.SettingsForBuildTarget(group);
            general.InitManagerOnStart = true;
            if (!XRPackageMetadataStore.IsLoaderAssigned(OpenXrLoader, group) &&
                !XRPackageMetadataStore.AssignLoader(general.Manager, OpenXrLoader, group))
                throw new InvalidOperationException($"Could not assign the OpenXR loader for {group}.");
            EditorUtility.SetDirty(general);
            EditorUtility.SetDirty(general.Manager);
            EditorUtility.SetDirty(perTarget);

            FeatureHelpers.RefreshFeatures(group);
            var openXr = OpenXRSettings.GetSettingsForBuildTargetGroup(group);
            if (openXr == null)
                throw new InvalidOperationException($"No OpenXR settings for {group}.");
            openXr.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;

            foreach (var id in featureIds)
            {
                var feature = FeatureHelpers.GetFeatureWithIdForBuildTarget(group, id);
                if (feature == null)
                {
                    Debug.LogWarning($"[VR WebView] OpenXR feature not found for {group}: {id}");
                    continue;
                }
                feature.enabled = true;
                EditorUtility.SetDirty(feature);
            }
            EditorUtility.SetDirty(openXr);
        }

        static void IncludeShaders(params string[] names)
        {
            var settings = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
            var list = settings.FindProperty("m_AlwaysIncludedShaders");
            foreach (var shader in names.Select(Shader.Find).Where(s => s != null))
            {
                if (Enumerable.Range(0, list.arraySize).Any(i => list.GetArrayElementAtIndex(i).objectReferenceValue == shader))
                    continue;
                list.arraySize++;
                list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
            }
            settings.ApplyModifiedPropertiesWithoutUndo();
        }

        /// <summary>Selects the Input System package as the only input backend. Returns true if it changed.</summary>
        static bool EnableInputSystem()
        {
            var assets = AssetDatabase.LoadAllAssetsAtPath("ProjectSettings/ProjectSettings.asset");
            var settings = new SerializedObject(assets[0]);
            var handler = settings.FindProperty("activeInputHandler");
            if (handler == null || handler.intValue == 1) return false;
            handler.intValue = 1;
            settings.ApplyModifiedPropertiesWithoutUndo();
            return true;
        }

        [MenuItem("VR WebView/Recreate Main Scene", priority = 1)]
        public static void CreateScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            Directory.CreateDirectory("Assets/Scenes");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            new GameObject("VR Bootstrap").AddComponent<VrBootstrap>();
            // Left at the origin, the panel places itself in front of the headset on start.
            new GameObject("Web Browser").AddComponent<WebBrowserPanel>();
            if (!EditorSceneManager.SaveScene(scene, ScenePath))
                throw new InvalidOperationException("Could not save " + ScenePath);
            AddSceneToBuild();
        }

        internal static void AddSceneToBuild()
        {
            var others = EditorBuildSettings.scenes.Where(s => s.path != ScenePath);
            EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) }.Concat(others).ToArray();
        }
    }
}
