using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace VrWebView.EditorTools
{
    /// <summary>
    /// Player builds. Run ProjectSetup.Configure in a separate editor session first.
    /// Batch mode: -executeMethod VrWebView.EditorTools.Builder.Windows (or .Android)
    /// </summary>
    public static class Builder
    {
        [MenuItem("VR WebView/Build Windows (PCVR)", priority = 20)]
        public static void Windows() =>
            Build(BuildTarget.StandaloneWindows64, BuildTargetGroup.Standalone, "Builds/Windows/VrWebView.exe", ProjectSetup.ScenePath);

        [MenuItem("VR WebView/Build Android (Quest)", priority = 21)]
        public static void Android() =>
            Build(BuildTarget.Android, BuildTargetGroup.Android, "Builds/Android/VrWebView.apk", ProjectSetup.ScenePath);

        [MenuItem("VR WebView/Build Windows (Fixed URL)", priority = 22)]
        public static void WindowsFixedUrl() =>
            Build(BuildTarget.StandaloneWindows64, BuildTargetGroup.Standalone, "Builds/WindowsFixedUrl/VrWebView.exe", FixedUrlScene.ScenePath);

        [MenuItem("VR WebView/Build Android (Fixed URL)", priority = 23)]
        public static void AndroidFixedUrl()
        {
            // Its own application ID and name, so that both apps can be installed on one headset.
            var target = NamedBuildTarget.Android;
            var id = PlayerSettings.GetApplicationIdentifier(target);
            var productName = PlayerSettings.productName;
            try
            {
                PlayerSettings.SetApplicationIdentifier(target, id + ".fixedurl");
                PlayerSettings.productName = productName + " Fixed URL";
                Build(BuildTarget.Android, BuildTargetGroup.Android, "Builds/Android/VrWebViewFixedUrl.apk", FixedUrlScene.ScenePath);
            }
            finally
            {
                PlayerSettings.SetApplicationIdentifier(target, id);
                PlayerSettings.productName = productName;
                AssetDatabase.SaveAssets();
            }
        }

        static void Build(BuildTarget target, BuildTargetGroup group, string output, string scene)
        {
            if (!ProjectSetup.IsConfigured(group))
                throw new InvalidOperationException("Run \"VR WebView > Configure Project\" first.");
            if (!System.IO.File.Exists(scene))
                throw new InvalidOperationException($"Missing {scene}. Run \"VR WebView > Configure Project\".");

            if (target == BuildTarget.Android)
                EditorUserBuildSettings.buildAppBundle = false;

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { scene },
                locationPathName = output,
                target = target,
                targetGroup = group,
            });

            // Throwing makes batch mode exit with a non-zero code.
            if (report.summary.result != BuildResult.Succeeded)
                throw new InvalidOperationException($"{target} build {report.summary.result} with {report.summary.totalErrors} error(s).");
            Debug.Log($"[VR WebView] Built {output}");
        }
    }
}
