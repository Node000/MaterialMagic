using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

// Compiled only in the isolated Windows project created by BuildWindows.py.
public sealed class OfflineWindowsBuild : IProcessSceneWithReport
{
    public int callbackOrder => 0;

    public static void Build()
    {
        var args = Environment.GetCommandLineArgs();
        var output = args[Array.IndexOf(args, "-packageOutput") + 1];
        if (Directory.Exists("Assets/Resources/LocalSettings") || EditorUserBuildSettings.activeBuildTarget != BuildTarget.StandaloneWindows64)
            throw new BuildFailedException("Expected isolated Windows project");
        PlayerSettings.fullScreenMode = FullScreenMode.FullScreenWindow;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            scenes = new[] { "Assets/Scenes/StartScene.unity", "Assets/Scenes/SampleScene_PC.unity" },
            locationPathName = output, target = BuildTarget.StandaloneWindows64, options = BuildOptions.CleanBuildCache
        });
        Debug.Log($"[Windows] {report.summary.result} version={PlayerSettings.bundleVersion} errors={report.summary.totalErrors} warnings={report.summary.totalWarnings}");
        if (report.summary.result != BuildResult.Succeeded) throw new BuildFailedException("Windows build failed");
    }

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null || scene.name != "StartScene") return;
        var roots = scene.GetRootGameObjects();
        var init = roots.SelectMany(r => r.GetComponentsInChildren<GameInitializer>(true)).Single();
        var so = new SerializedObject(init);
        so.FindProperty("backend").intValue = (int)GameBackend.None;
        foreach (var key in new[] { "enableAnalytics", "autoLoginOnStartup", "requirePrivacyConsent" })
            so.FindProperty(key).boolValue = false;
        so.ApplyModifiedPropertiesWithoutUndo();
        foreach (var t in roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true)))
            if (t.name == "TestDataLabel" || t.name == "TestDataToggle") t.gameObject.SetActive(false);
        Debug.Log("[Windows] backend=None autoLogin=false analytics=false");
    }
}
