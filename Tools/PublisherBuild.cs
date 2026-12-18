// Copied into Assets/Editor only in the isolated Windows build project.
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

public sealed class PublisherBuild : IProcessSceneWithReport
{
    public int callbackOrder => 0;

    public static void Build()
    {
        string output = Environment.GetEnvironmentVariable("OXY_PUBLISHER_OUTPUT");
        if (string.IsNullOrEmpty(output) || Directory.Exists("Assets/Resources/LocalSettings"))
            throw new BuildFailedException("Use the isolated publisher project.");

        PlayerSettings.productName = "Oxy Dungeon";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Standalone, "com.WoShuoHaoPaiDuoZhua.OxyDungeonPublisher");
        EditorUserBuildSettings.development = false;
        // The scene stripper reads the target's symbols, not extraScriptingDefines.
        var target = UnityEditor.Build.NamedBuildTarget.Standalone;
        PlayerSettings.GetScriptingDefineSymbols(target, out string[] symbols);
        PlayerSettings.SetScriptingDefineSymbols(target, symbols.Append("OXY_PUBLISHER").Distinct().ToArray());
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { "Assets/Scenes/StartScene.unity", "Assets/Scenes/SampleScene_PC.unity" },
            locationPathName = Path.Combine(output, "OxyDungeon.exe"),
            target = BuildTarget.StandaloneWindows64,
            options = BuildOptions.StrictMode
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new BuildFailedException(report.summary.result.ToString());
        Debug.Log($"Publisher build succeeded: {report.summary.totalSize} bytes");
    }

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        if (report == null) return;
        if (scene.name == "StartScene")
        {
            var initializer = scene.GetRootGameObjects()
                .SelectMany(root => root.GetComponentsInChildren<GameInitializer>(true)).Single();
            var settings = new SerializedObject(initializer);
            settings.FindProperty("backend").intValue = (int)GameBackend.None;
            foreach (string field in new[] { "enableAnalytics", "autoLoginOnStartup", "requirePrivacyConsent" })
                settings.FindProperty(field).boolValue = false;
            settings.ApplyModifiedPropertiesWithoutUndo();

            FindUnique(scene, "DeveloperModeButton").SetActive(true);
            foreach (string name in new[] { "TestDataLabel", "TestDataToggle",
                         "FeedbackButton", "ForumButton" })
                UnityEngine.Object.DestroyImmediate(FindUnique(scene, name));
        }
        if (scene.name == "SampleScene_PC")
        {
            FindUnique(scene, "DebugPanel").SetActive(false);
        }
    }

    private static GameObject FindUnique(Scene scene, string name)
    {
        var matches = scene.GetRootGameObjects().SelectMany(root => root.GetComponentsInChildren<Transform>(true))
            .Where(t => t.name == name).ToArray();
        if (matches.Length != 1)
            throw new BuildFailedException($"{scene.name}: found {matches.Length} objects named {name}");
        return matches[0].gameObject;
    }
}
