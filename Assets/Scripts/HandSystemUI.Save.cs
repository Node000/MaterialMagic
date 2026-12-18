using System;
using Object = UnityEngine.Object;
using Random = UnityEngine.Random;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using DG.Tweening.Core;
using DG.Tweening.Plugins.Options;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.Serialization;
using UnityEngine.UI;
using TMPro;

public partial class HandSystemUI
{
    private void SaveRunProgress()
    {
        if (externalSecondFloorBattleHost || recordingBattleResolution || committedTurn != null || HasUnpersistedChoiceSession) return;
        if (directSampleDebugRun || runEnded || !TryBuildRunCheckpointKey(out string checkpointKey) || checkpointKey == lastRunCheckpointKey)
            return;

        if (RunSaveSystem.SaveCurrentRun(playerState, mapNodes, currentMapNodeIndex, activeChapter ?? GetActiveChapter(), currentLevel, GetCurrentRunPlaySeconds(), battleManager, currentEvent))
            lastRunCheckpointKey = checkpointKey;
    }

    private bool TryBuildRunCheckpointKey(out string checkpointKey)
    {
        checkpointKey = null;
        if (playerState == null || mapNodes == null || mapNodes.Count == 0)
            return false;

        if (currentLevel == null)
        {
            if (chapterMapMoveInProgress)
                return false;

            RunMapGridModel grid = ChapterMapGrid;
            int mapX = grid != null ? grid.playerX : 0;
            int mapY = grid != null ? grid.playerY : 0;
            bool bossMapActive = grid != null && grid.bossMapActive;
            checkpointKey = $"Map:{currentMapNodeIndex}:{mapX}:{mapY}:{bossMapActive}";
            return true;
        }

        if (!IsCurrentLevelContentReadyForSave())
            return false;

        checkpointKey = $"Node:{currentMapNodeIndex}:{currentLevel.numericId}";
        return true;
    }

    private bool IsCurrentLevelContentReadyForSave()
    {
        if (currentLevel == null)
            return false;

        if (currentLevel.levelType == LevelType.Battle || currentLevel.levelType == LevelType.Elite)
            return battleManager != null && battleManager.Enemies != null && battleManager.Enemies.Count > 0;

        if (currentLevel.levelType == LevelType.Shop)
            return uiManager != null && uiManager.ShopPanel != null && uiManager.ShopPanel.gameObject.activeInHierarchy;

        if (IsEventLikeLevel(currentLevel.levelType) || currentLevel.levelType == LevelType.Rest)
            return currentEvent != null && eventPanel != null;

        return false;
    }

    private void OnApplicationPause(bool paused)
    {
        if (paused)
            SaveRunProgress();
    }

    private void OnApplicationQuit()
    {
        SaveRunProgress();
    }

    /// <summary>绕过 checkpoint 去重的强制存档：结算自动金币一旦到手就必须落盘。</summary>
    public void SaveRunProgressForce() => TrySaveRunProgressForce();

    public bool TrySaveRunProgressForce()
    {
        if (externalSecondFloorBattleHost || directSampleDebugRun || RunSaveSystem.IsTutorialRunActive()) return true; // No resumable run to commit.
        if (recordingBattleResolution || committedTurn != null || HasUnpersistedChoiceSession || runEnded || playerState == null)
            return false;

        if (!RunSaveSystem.SaveCurrentRun(playerState, mapNodes, currentMapNodeIndex, activeChapter ?? GetActiveChapter(), currentLevel, GetCurrentRunPlaySeconds(), battleManager, currentEvent))
            return false;
        if (TryBuildRunCheckpointKey(out string checkpointKey)) lastRunCheckpointKey = checkpointKey;
        return true;
    }

    public void SaveCurrentRunAndReturnToStart(string startSceneName)
    {
        if (!externalSecondFloorBattleHost && RunSaveSystem.IsTutorialRunActive())
            RunSaveSystem.EndTutorialRun();
        else
            SaveRunProgress();

        if (SceneTransitionManager.Instance != null)
            SceneTransitionManager.Instance.LoadSceneWithTransition(startSceneName);
        else
            UnityEngine.SceneManagement.SceneManager.LoadScene(startSceneName);
    }

    private float GetCurrentRunPlaySeconds()
    {
        return loadedRunPlaySeconds + Mathf.Max(0f, Time.realtimeSinceStartup - runStartRealtime);
    }
}
