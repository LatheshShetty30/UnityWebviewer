using System;
using UnityEditor;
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
            Build(BuildTarget.StandaloneWindows64, BuildTargetGroup.Standalone, "Builds/Windows/VrWebView.exe");

        [MenuItem("VR WebView/Build Android (Quest)", priority = 21)]
        public static void Android() =>
            Build(BuildTarget.Android, BuildTargetGroup.Android, "Builds/Android/VrWebView.apk");

        static void Build(BuildTarget target, BuildTargetGroup group, string output)
        {
            if (!ProjectSetup.IsConfigured(group))
                throw new InvalidOperationException("Run \"VR WebView > Configure Project\" first.");

            if (target == BuildTarget.Android)
                EditorUserBuildSettings.buildAppBundle = false;

            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { ProjectSetup.ScenePath },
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
