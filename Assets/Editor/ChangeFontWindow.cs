using System.Collections.Generic;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public class ChangeFontWindow : EditorWindow
{
    [SerializeField] private TMP_FontAsset replacedFont;
    [SerializeField] private TMP_FontAsset targetFont;

    [MenuItem("Tools/Change Font")]
    public static void ShowToolWindow()
    {
        GetWindow<ChangeFontWindow>("字体工具").Show();
    }

    private void OnGUI()
    {
        Scene scene = SceneManager.GetActiveScene();
        if (EditorApplication.isPlayingOrWillChangePlaymode || PrefabStageUtility.GetCurrentPrefabStage() != null ||
            !scene.IsValid() || !scene.isLoaded)
        {
            EditorGUILayout.HelpBox("请在场景编辑模式下使用字体工具。", MessageType.Info);
            return;
        }

        EditorGUILayout.LabelField("当前场景", scene.name);
        EditorGUILayout.HelpBox("留空原字体会匹配所有 TMP 文本，包括未激活对象。只修改当前场景，不自动保存。", MessageType.Info);
        replacedFont = (TMP_FontAsset)EditorGUILayout.ObjectField("原字体（可选）", replacedFont, typeof(TMP_FontAsset), false);
        targetFont = (TMP_FontAsset)EditorGUILayout.ObjectField("新字体", targetFont, typeof(TMP_FontAsset), false);
        using (new EditorGUI.DisabledScope(targetFont == null || targetFont == replacedFont))
        {
            if (GUILayout.Button("检查并替换"))
                ChangeCurrentFont(scene);
        }
    }

    private void ChangeCurrentFont(Scene scene)
    {
        var matches = new List<TMP_Text>();
        foreach (var root in scene.GetRootGameObjects())
        {
            foreach (var text in root.GetComponentsInChildren<TMP_Text>(true))
            {
                if (text != null && text.font != targetFont && (replacedFont == null || text.font == replacedFont))
                    matches.Add(text);
            }
        }

        if (matches.Count == 0)
        {
            EditorUtility.DisplayDialog("字体工具", "当前场景没有需要替换的文本。", "确定");
            return;
        }

        string source = replacedFont != null ? replacedFont.name : "所有字体";
        if (!EditorUtility.DisplayDialog("确认替换字体",
            $"场景「{scene.name}」中共有 {matches.Count} 个 TMP 组件将从「{source}」改为「{targetFont.name}」。预制体实例会产生覆盖，可撤销。",
            "替换", "取消"))
            return;

        Undo.RecordObjects(matches.ToArray(), "Change Font");
        foreach (var text in matches)
        {
            text.font = targetFont;
            if (PrefabUtility.IsPartOfPrefabInstance(text))
                PrefabUtility.RecordPrefabInstancePropertyModifications(text);
        }
        EditorSceneManager.MarkSceneDirty(scene);
        ShowNotification(new GUIContent($"已替换 {matches.Count} 个组件的字体"));
    }
}
