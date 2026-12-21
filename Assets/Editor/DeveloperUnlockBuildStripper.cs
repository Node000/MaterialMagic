using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>Keep the unlock panel only for publisher and opt-in QA builds.</summary>
internal sealed class DeveloperUnlockBuildStripper : IProcessSceneWithReport
{
    private const string QaDefine = "MATERIALMAGIC_QA_UNLOCK";

    public int callbackOrder => 0;

    public void OnProcessScene(Scene scene, BuildReport report)
    {
        // Unity also processes scenes on entering Play Mode, without a player build report.
        if (report == null)
            return;

        if ((report.summary.options & BuildOptions.Development) == 0)
        {
            foreach (var root in scene.GetRootGameObjects())
                foreach (var panel in root.GetComponentsInChildren<DebugBattlePanelUI>(true))
                {
                    panel.gameObject.SetActive(false);
                    Debug.Log($"[Build] {scene.name}/{panel.name} active={panel.gameObject.activeSelf}");
                }
        }

        string defines = PlayerSettings.GetScriptingDefineSymbolsForGroup(report.summary.platformGroup);
        StripForBuild(scene, report.summary.options, defines);
    }

    internal static void StripForBuild(Scene scene, BuildOptions options, string defines)
    {
        string[] symbols = defines.Split(';');
        if (Array.Exists(symbols, define => define.Trim() == "OXY_PUBLISHER") ||
            ((options & BuildOptions.Development) != 0 &&
             Array.Exists(symbols, define => define.Trim() == QaDefine)))
            return;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (DeveloperUnlockPanelUI panel in root.GetComponentsInChildren<DeveloperUnlockPanelUI>(true))
            {
                if (panel != null)
                    UnityEngine.Object.DestroyImmediate(panel.gameObject);
            }
        }
    }
}
