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
	private void BuildDebugMap()
	{
            if (runManager == null) return;
            RunMapGenerationResult generated = RunMapGenerationRules.Generate(runManager, GetActiveChapter(), new RunMapGenerationOptions { MapNodes = mapNodes });
            if (!generated.Succeeded) return;
            if (!directSampleDebugRun && !RunSaveSystem.IsTutorialRunActive() && !secondFloorRun &&
                StartSettingsPanelUI.ResidentialDemoEnabled)
            {
                RunMapGridModel demo = ResidentialDemoMap.Generate(runManager, generated.Chapter, GetDemoLevel);
                runManager.AttachMapGrid(demo);
                runManager.RevealCurrentMapNeighbors();
            }
            currentMapNodeIndex = runManager.CurrentMapNodeIndex;
            RefreshChapterProgressUI();
            GetUIManager().MapPanel?.SetPlayerMarkerNodeIndex(currentMapNodeIndex);
            GameLog.Data($"Build map nodes={mapNodes.Count}");
	}

    public void EnterSecondFloor()
    {
        if (externalSecondFloorBattleHost || directSampleDebugRun || runEnded || playerState == null || currentLevel != null || runManager == null)
            return;

        BuildSecondFloorMap(activeChapter ?? GetActiveChapter());
        if (ChapterMapGrid == null || ChapterMapGrid.CellCount == 0)
            return;

        RunAnalyticsLedger.SetFloor(2);
        RunSaveSystem.SaveCurrentRun(playerState, mapNodes, currentMapNodeIndex, activeChapter ?? GetActiveChapter(), null, GetCurrentRunPlaySeconds(), battleManager, null, SecondFloorSceneName);
        PlayerState.ContinueSavedRun = true;
        PlayerState.GameSceneEntryRequested = true;
        if (SceneTransitionManager.Instance != null)
            SceneTransitionManager.Instance.LoadSecondFloorWithTransition(gameObject);
        else
            UnityEngine.SceneManagement.SceneManager.LoadScene(SecondFloorSceneName);
    }

    private void BuildSecondFloorMap(ChapterData chapter)
    {
        SecondFloorPCMapConfig config = Resources.Load<SecondFloorPCMapConfig>(SecondFloorMapConfigResourcePath);
        if (config == null)
        {
            Debug.LogError("缺少第二层 PC 地图配置。");
            return;
        }

        EnsureSecondFloorMapNode();
        LevelData bossLevel = GetChapterBossPreviewLevel(chapter);
        int seed = NextRunRandomInt(1, int.MaxValue);
        if (!SecondFloorPCMapGenerator.TryGenerate(config, seed, GetSecondFloorLevel, bossLevel, out RunMapGridModel grid, out string error))
        {
            Debug.LogError(error);
            return;
        }

        runManager.AttachMapGrid(grid);
        runManager.RevealCurrentMapNeighbors();
        runManager.SetCurrentMapNodeIndex(0);
        currentMapNodeIndex = 0;
        GameLog.Data($"Build second floor map seed={seed} cells={grid.CellCount}");
    }

    private void EnsureSecondFloorMapNode()
    {
        if (mapNodes.Count == 1)
            return;

        mapNodes.Clear();
        mapNodes.Add(new RunMapNodeModel { fixedSingleChoice = true });
    }

    private LevelData GetDemoLevel(LevelType type)
    {
        if (type == LevelType.Shop) return GetLevelData(AutoShopLevelId);
        var levels = GetDesignedMapLevels(type);
        levels.RemoveAll(level => level.id.StartsWith("level_tutorial_", StringComparison.Ordinal)
            || level.id.StartsWith("level_debug_", StringComparison.Ordinal));
        return levels[NextRunRandomInt(0, levels.Count)];
    }

    private LevelData GetSecondFloorLevel(LevelType type)
    {
        List<LevelData> levels = type == LevelType.Battle ? GetBattleLevels() : GetLevels(type);
        return levels.Count > 0 ? levels[NextRunRandomInt(0, levels.Count)] : null;
    }

    public void BuildChapterMapGrid(ChapterData chapter, int additionalTopBossCellCount = 0)
    {
        if (runManager == null)
            return;

        RunMapGenerationRules.GenerateGrid(runManager, chapter, additionalTopBossCellCount);
    }

    private void BuildTutorialChapterMapGrid(List<LevelData> levels, int width, int height)
    {
        SetMapGridLevel(levels, width, 0, 1, GetLevelData(TutorialManagerUI.TutorialBattleLevelId));
        SetMapGridLevel(levels, width, 0, 2, GetLevelData(TutorialManagerUI.TutorialFocusLevelId));
        SetMapGridLevel(levels, width, 0, 3, GetLevelData(TutorialManagerUI.TutorialGridLevelId));
        SetMapGridLevel(levels, width, 0, 4, GetLevelData(TutorialManagerUI.TutorialEventLevelId));
        SetMapGridLevel(levels, width, 0, 5, GetLevelData(TutorialManagerUI.TutorialBossLevelId));
    }


    private void ApplyTutorialChapterMapCellFlags()
    {
        RunMapGridModel grid = ChapterMapGrid;
        if (grid == null)
            return;

        for (int i = 0; i < grid.cells.Count; i++)
        {
            RunMapCellModel cell = grid.cells[i];
            if (cell == null)
                continue;

            bool isStartCell = cell.x == grid.playerX && cell.y == grid.playerY;
            cell.isAvailable = isStartCell || cell.level != null;
            cell.isBoss = cell.level != null && cell.level.numericId == TutorialManagerUI.TutorialBossLevelId;
            cell.isRevealed = cell.isBoss;
        }
        runManager?.RevealCurrentMapNeighbors();
    }

    private static LevelData GetLevelData(int numericId)
    {
        return GameDataDatabase.TryGetLevelData(numericId, out LevelData level) ? level : null;
    }

    private void BuildWeightedChapterMapGrid(ChapterData chapter, List<LevelData> levels, int width, int height, LevelData bossLevel)
    {
        int cellCount = width * height;
        for (int i = 0; i < cellCount; i++)
        {
            int progress = i + 1;
            List<LevelData> candidateLevels = GetMapGridCandidateLevels(chapter, progress, bossLevel);
            levels[i] = ChooseRandomMapLevel(chapter, candidateLevels);
        }
    }

    private void BuildDesignedChapterMapGrid(ChapterData chapter, List<LevelData> levels, int width, int height, LevelData bossLevel, HashSet<Vector2Int> blockedCells, int additionalTopBossCellCount)
    {
        int bossCellCount = additionalTopBossCellCount + 1;
        int bossStartY = height - bossCellCount;
        for (int bossIndex = 0; bossIndex < bossCellCount; bossIndex++)
            SetMapGridLevel(levels, width, 2, bossStartY + bossIndex, bossLevel);
        SetMapGridLevel(levels, width, 2, 2, ChooseRandomMapLevel(chapter, GetBattleLevels()));
        SetMapGridLevel(levels, width, 2, 1, ChooseRandomMapLevel(chapter, GetBattleLevels()));

        List<Vector2Int> positions = new List<Vector2Int>();
        for (int y = bossStartY - 1; y >= 2; y--)
        {
            for (int x = 0; x < width; x++)
            {
                Vector2Int position = new Vector2Int(x, y);
                if (x == 2 && y == 2 || blockedCells != null && blockedCells.Contains(position))
                    continue;
                positions.Add(position);
            }
        }
        AssignDesignedMapLevels(chapter, levels, width, positions, LevelType.Battle, DifficultyUpgradeSystem.ModifyDesignedMapLevelCount(LevelType.Battle, 3));
        AssignDesignedMapLevels(chapter, levels, width, positions, LevelType.Elite, DifficultyUpgradeSystem.ModifyDesignedMapLevelCount(LevelType.Elite, 2));
        // 删箭头 / 加箭头格已删除（改为事件格与事件池）：不再占用固定配额，其权重已在 ChapterData.eventMapLevelWeight 中并入事件格。
        AssignDesignedMapLevels(chapter, levels, width, positions, LevelType.Rest, DifficultyUpgradeSystem.ModifyDesignedMapLevelCount(LevelType.Rest, 2));

        while (positions.Count > 0)
        {
            Vector2Int position = TakeRandomMapPosition(positions);
            List<LevelData> candidateLevels = GetMapGridCandidateLevels(chapter, position.y * width + position.x + 1, bossLevel);
            SetMapGridLevel(levels, width, position.x, position.y, ChooseRandomMapLevel(chapter, candidateLevels));
        }
    }

    private void AssignDesignedMapLevels(ChapterData chapter, List<LevelData> levels, int width, List<Vector2Int> positions, LevelType levelType, int count)
    {
        for (int i = 0; i < count && positions.Count > 0; i++)
        {
            Vector2Int position = TakeRandomMapPosition(positions);
            SetMapGridLevel(levels, width, position.x, position.y, ChooseRandomMapLevel(chapter, GetDesignedMapLevels(levelType)));
        }
    }

    private List<LevelData> GetDesignedMapLevels(LevelType levelType)
    {
        if (levelType == LevelType.Battle)
            return GetBattleLevels();
        if (levelType == LevelType.Rest)
            return GetRestLevels();
        return GetLevels(levelType);
    }

    private Vector2Int TakeRandomMapPosition(List<Vector2Int> positions)
    {
        int index = NextRunRandomInt(0, positions.Count);
        Vector2Int position = positions[index];
        positions.RemoveAt(index);
        return position;
    }

    private static void SetMapGridLevel(List<LevelData> levels, int width, int x, int y, LevelData level)
    {
        int index = y * width + x;
        if (index >= 0 && index < levels.Count)
            levels[index] = level;
    }

    private HashSet<Vector2Int> SelectDesignedChapterBlockedCells(int baseHeight, int count)
    {
        HashSet<Vector2Int> blockedCells = new HashSet<Vector2Int>();
        List<Vector2Int> candidates = new List<Vector2Int>();
        int minY = 3;
        int maxY = baseHeight == 7 ? 4 : 5;
        for (int y = minY; y <= maxY; y++)
        {
            for (int x = 1; x <= 3; x++)
                candidates.Add(new Vector2Int(x, y));
        }

        for (int i = 0; i < count && candidates.Count > 0; i++)
        {
            int index = NextRunRandomInt(0, candidates.Count);
            blockedCells.Add(candidates[index]);
            candidates.RemoveAt(index);
        }
        return blockedCells;
    }

    private void ApplyDesignedChapterMapCellFlags(HashSet<Vector2Int> blockedCells, int additionalTopBossCellCount)
    {
        RunMapGridModel grid = ChapterMapGrid;
        if (grid == null)
            return;

        int bossCellCount = Mathf.Max(0, additionalTopBossCellCount) + 1;
        int bossStartY = grid.height - bossCellCount;
        bool hasFixedBossPath = additionalTopBossCellCount > 0;
        for (int i = 0; i < grid.cells.Count; i++)
        {
            RunMapCellModel cell = grid.cells[i];
            if (cell == null)
                continue;

            bool isBossCell = cell.x == 2 && cell.y >= bossStartY;
            cell.isAvailable = isBossCell || (IsDesignedChapterMapCellAvailable(cell.x, cell.y, bossStartY) && (blockedCells == null || !blockedCells.Contains(new Vector2Int(cell.x, cell.y))));
            cell.isBoss = isBossCell;
            cell.isEnd = hasFixedBossPath && cell.x == 2 && cell.y == grid.height - 1;
            cell.isCompleted = false;
            cell.isRevealed = isBossCell;
        }
        runManager?.RevealCurrentMapNeighbors();
    }

    private static bool IsDesignedChapterMapCellAvailable(int x, int y, int bossStartY)
    {
        return (y >= 2 && y < bossStartY) || (x == 2 && (y == 0 || y == 1));
    }

    private List<LevelData> GetMapGridCandidateLevels(ChapterData chapter, int progress, LevelData bossLevel)
    {
        List<LevelData> candidateLevels = GetLevelsForProgress(chapter, progress);
        RemoveBossBattleLevel(candidateLevels, bossLevel);
        AddLevelsIfMissing(candidateLevels, GetEventLevelsForChapter(chapter));
        AddLevelsIfMissing(candidateLevels, GetRestLevels());
        AddLevelsIfMissing(candidateLevels, GetLevels(LevelType.Reward));
        if (candidateLevels.Count == 0)
            candidateLevels = GetBattleLevels();
        return candidateLevels;
    }

    private void AddLevelsIfMissing(List<LevelData> target, List<LevelData> source)
    {
        if (target == null || source == null)
            return;

        for (int i = 0; i < source.Count; i++)
        {
            LevelData level = source[i];
            if (level != null && !target.Contains(level))
                target.Add(level);
        }
    }

    private LevelData GetChapterBossPreviewLevel(ChapterData chapter)
    {
        // 已在地图生成时确定过的 Boss 优先：地图格图标、预览与实战必须是同一个。
        if (runManager != null && runManager.ChapterBossLevel != null)
            return runManager.ChapterBossLevel;

        if (chapter != null && chapter.BossPool != null)
        {
            for (int i = 0; i < chapter.BossPool.Length; i++)
            {
                if (GameDataDatabase.TryGetLevelData(chapter.BossPool[i], out LevelData level))
                    return level;
            }
        }
        return GetBossBattleLevel();
    }

    /// <summary>进入 / 触发 Boss 战时用的 Boss 关卡：优先用生成地图时确定的那个，保证与 Boss 格图标一致。</summary>
    private LevelData ResolveChapterBossBattleLevel()
    {
        ChapterData chapter = activeChapter ?? GetActiveChapter();
        LevelData resolved = runManager != null ? runManager.ResolveChapterBoss(chapter) : null;
        return resolved ?? (runManager != null ? runManager.DrawBossLevel(chapter) : GetBossBattleLevel());
    }

    /// <summary>Boss 地图格图标路径（Resources 相对路径）；未配置或 Boss 未确定时返回 null（调用方回退通用图标）。</summary>
    public string ResolveChapterBossMapIconPath()
    {
        return runManager != null ? runManager.ResolveChapterBossMapIconPath() : null;
    }

    private void EnsureChapterMapGrid()
    {
        RunMapGridModel grid = ChapterMapGrid;
        if (grid == null || grid.CellCount == 0)
            BuildChapterMapGrid(activeChapter ?? GetActiveChapter(), DifficultyUpgradeSystem.GetAdditionalTopBossCellCount());
    }

    public void OnChapterMapDirectionClicked(MaterialEnum material)
    {
        if (externalSecondFloorBattleHost || runManager == null || chapterMapMoveInProgress || currentLevel != null || runManager.State != RunFlowState.MapSelection || TutorialManager != null && TutorialManager.IsMapTutorialBlockingInput)
            return;

        if (TutorialManager != null && TutorialManager.IsTutorialRun)
        {
            if (material != MaterialEnum.Fire || !TutorialManager.RulePolicy.State.IsMapDirectionStep ||
                runManager.PeekMapDestination(material) == null) return;
            TutorialManager.RulePolicy.Hide();
        }
        StartCoroutine(ChapterMapMoveRoutine(material));
    }

    private IEnumerator ChapterMapMoveRoutine(MaterialEnum material)
    {
        chapterMapMoveInProgress = true;
        ChapterGridPanelUI panel = GetUIManager().ChapterGridPanel;
        RunMapCellModel targetCell = runManager.PeekMapDestination(material);
        if (targetCell == null)
        {
            chapterMapMoveInProgress = false;
            yield break;
        }
        bool isBoss = targetCell.isBoss || ChapterMapGrid != null && ChapterMapGrid.bossMapActive;
        LevelData selectedLevel = directSampleDebugRun ? targetCell.level : RunLevelRules.ResolveMapCellLevel(runManager, targetCell);
        LevelData level = ResolveSelectedMapLevel(selectedLevel, isBoss);
        if (selectedLevel != null && level == null)
        {
            chapterMapMoveInProgress = false;
            yield break;
        }
        runManager.MoveMapPlayer(material);

        busy = true;
        panel?.SetInputLocked(true);
        panel?.RefreshTexts();
        Tween moveTween = panel?.MoveMarkerToCurrentCell(true);
        if (moveTween != null)
            yield return moveTween.WaitForCompletion();

        panel?.RefreshCellVisuals();
        float delay = panel != null ? panel.EnterLevelDelayAfterMove : 0.2f;
        if (delay > 0f)
            yield return new WaitForSeconds(delay);

        if (targetCell.isBoss && targetCell.isCompleted)
        {
            panel?.SetInputLocked(false);
            busy = false;
            chapterMapMoveInProgress = false;
            SaveRunProgress();
            yield break;
        }

        if (level == null)
        {
            if (panel != null)
                panel.SetInputLocked(false);
            busy = false;
            chapterMapMoveInProgress = false;
            SaveRunProgress();
            yield break;
        }
        StartResolvedLevel(selectedLevel, level, isBoss);
    }

	private void ApplyHiddenRolls(ChapterData chapter, RunMapNodeModel node)
	{
		if (node == null)
			return;

			float hiddenWeight = Mathf.Clamp01(chapter != null ? chapter.hiddenLevelWeight : 0f);
			if (hiddenWeight <= 0f)
				return;

			node.leftHidden = CanHideMapNodeLevel(node.leftLevel) && RollHiddenLevel(hiddenWeight);
			node.rightHidden = node.fixedSingleChoice || node.rightLevel == node.leftLevel ? node.leftHidden : CanHideMapNodeLevel(node.rightLevel) && RollHiddenLevel(hiddenWeight);
		}

		private bool RollHiddenLevel(float hiddenWeight)
		{
			return NextRunRandomInt(0, 10000) < Mathf.RoundToInt(hiddenWeight * 10000f);
		}

        private static bool CanHideMapNodeLevel(LevelData level)
        {
            return level != null && level.levelType != LevelType.Elite;
        }



	private LevelData ChooseRandomMapLevel(ChapterData chapter, List<LevelData> levels)
	{
		if (levels == null || levels.Count == 0)
			return null;

		ChapterData weightChapter = chapter ?? activeChapter ?? GetActiveChapter();
        List<LevelType> types = new List<LevelType>();
        List<int> weights = new List<int>();
        int totalWeight = 0;
        for (int i = 0; i < levels.Count; i++)
        {
            LevelData level = levels[i];
            if (level == null || types.Contains(level.levelType))
                continue;

            int weight = GetMapLevelWeight(level, weightChapter);
            if (weight <= 0)
                continue;

            types.Add(level.levelType);
            weights.Add(weight);
            totalWeight += weight;
        }

        if (types.Count == 0 || totalWeight <= 0)
            return levels[NextRunRandomInt(0, levels.Count)];

        LevelType selectedType = types[types.Count - 1];
        int roll = NextRunRandomInt(0, totalWeight);
        for (int i = 0; i < types.Count; i++)
        {
            if (roll < weights[i])
            {
                selectedType = types[i];
                break;
            }
            roll -= weights[i];
        }

        List<LevelData> sameTypeLevels = new List<LevelData>();
        for (int i = 0; i < levels.Count; i++)
        {
            if (levels[i] != null && levels[i].levelType == selectedType)
                sameTypeLevels.Add(levels[i]);
        }
        return sameTypeLevels.Count > 0 ? sameTypeLevels[NextRunRandomInt(0, sameTypeLevels.Count)] : levels[NextRunRandomInt(0, levels.Count)];
	}

	private LevelData DrawMapBattleLevel(ChapterData chapter, LevelData fallbackLevel)
	{
		if (runManager == null || !HasChapterBattlePools(chapter))
			return fallbackLevel;

		return runManager.DrawNextBattleLevel(chapter) ?? fallbackLevel;
	}

	private LevelData DrawMapEventLevel(ChapterData chapter, LevelData fallbackLevel)
	{
		if (runManager == null || !HasChapterEventPool(chapter))
			return fallbackLevel;

		return runManager.DrawEventLevel(chapter) ?? fallbackLevel;
	}

	private bool HasChapterEventPool(ChapterData chapter)
	{
		return chapter != null && chapter.EventPool != null && chapter.EventPool.Length > 0;
	}

	private bool HasChapterBattlePools(ChapterData chapter)
	{
		return chapter != null &&
			((chapter.BeginPool != null && chapter.BeginPool.Length > 0) ||
			(chapter.MidPool != null && chapter.MidPool.Length > 0) ||
			(chapter.NormalPool != null && chapter.NormalPool.Length > 0));
	}

	private int GetMapLevelWeight(LevelData level, ChapterData chapter)
	{
		if (level == null)
			return 0;

		int weight = chapter != null ? chapter.defaultMapLevelWeight : 1;
        switch (level.levelType)
        {
            case LevelType.Battle:
                weight = chapter != null ? chapter.battleMapLevelWeight : 10;
                break;
            case LevelType.Elite:
                weight = chapter != null ? chapter.eliteMapLevelWeight : 10;
                break;
            case LevelType.Event:
                weight = chapter != null ? chapter.eventMapLevelWeight : 4;
                break;
            case LevelType.RemoveMaterial:
            case LevelType.AddMaterial:
                // 删箭头 / 加箭头格已删除：即使旧数据残留权重也不参与地图生成。
                weight = 0;
                break;
            case LevelType.Rest:
                weight = chapter != null ? chapter.restMapLevelWeight : 2;
                break;
            case LevelType.Shop:
                weight = chapter != null ? chapter.shopMapLevelWeight : 2;
                break;
            case LevelType.Reward:
                weight = chapter != null ? chapter.rewardMapLevelWeight : 2;
                break;
        }
			return DifficultyUpgradeSystem.ModifyMapLevelWeight(level.levelType, Mathf.Max(0, weight));
		}

		private LevelData GetFixedLevelForProgress(ChapterData chapter, int progress)

	{
		if (chapter == null || chapter.fixed_level == null)
			return null;

		for (int i = 0; i < chapter.fixed_level.Length; i++)
		{
			ChapterFixedLevelData fixedLevel = chapter.fixed_level[i];
			if (fixedLevel == null || fixedLevel.levelIndex != progress)
				continue;

			if (fixedLevel.levelId > 0 && GameDataDatabase.TryGetLevelData(fixedLevel.levelId, out LevelData configuredLevel))
				return configuredLevel;

			List<LevelData> levels = IsFixedBattleLevelType(fixedLevel.levelType) ? GetBattleLevels() : GetLevels(fixedLevel.levelType);
            return levels.Count > 0 ? levels[NextRunRandomInt(0, levels.Count)] : null;
		}

		return null;
	}

	private static bool IsFixedBattleLevelType(LevelType levelType)
	{
		return levelType == LevelType.Battle || levelType == LevelType.Elite;
	}

	private ChapterData GetActiveChapter()
	{
		if (activeChapter != null)
			return activeChapter;

		foreach (ChapterData chapter in GameDataDatabase.ChapterData.Values)
		{
			if (chapter != null)
			{
				activeChapter = chapter;
				return activeChapter;
			}
		}
		return null;
	}

    private int GetActiveChapterLength()
    {
        return RunMapGenerationRules.GetChapterLength(runManager, GetActiveChapter());
    }


	private List<LevelData> GetLevelsForProgress(ChapterData chapter, int progress)
	{
		int[] poolIds = GetLevelPoolIdsForProgress(chapter, progress);
		if (poolIds == null || poolIds.Length == 0)
			return GetBattleLevels();

		List<LevelData> levels = new List<LevelData>();
		for (int i = 0; i < poolIds.Length; i++)
		{
			if (GameDataDatabase.TryGetLevelData(poolIds[i], out LevelData level) && (level.levelType == LevelType.Battle || level.levelType == LevelType.Elite || level.levelType == LevelType.Event || level.levelType == LevelType.Rest || level.levelType == LevelType.Reward))
				levels.Add(level);
		}
        return levels;
	}

	private int[] GetLevelPoolIdsForProgress(ChapterData chapter, int progress)
	{
		if (chapter == null)
			return null;

		if (chapter.levelPoolRanges != null)
		{
			for (int i = 0; i < chapter.levelPoolRanges.Length; i++)
			{
				ChapterLevelPoolRangeData range = chapter.levelPoolRanges[i];
				if (range != null && progress >= range.startProgress && progress <= range.endProgress)
					return range.levelPoolIds;
			}
		}

		return chapter.levelPoolIds;
	}

	private List<LevelData> GetEventLevelsForChapter(ChapterData chapter)
	{
		List<LevelData> eventLevels = new List<LevelData>();
		if (chapter != null && chapter.eventPoolIds != null && chapter.eventPoolIds.Length > 0)
		{
			for (int i = 0; i < chapter.eventPoolIds.Length; i++)
			{
				if (GameDataDatabase.TryGetLevelData(chapter.eventPoolIds[i], out LevelData level) && level.levelType == LevelType.Event)
					eventLevels.Add(level);
			}
		}

		if (eventLevels.Count == 0)
			eventLevels.AddRange(GetEventLevels());
		return eventLevels;
	}

	private void RefreshChapterProgressUI()
	{
        RunMapGridModel grid = ChapterMapGrid;
        if (grid != null && grid.CellCount > 0)
        {
            if (grid.residentialDemo)
            {
                GetUIManager().ChapterProgress?.gameObject.SetActive(false);
                return;
            }
            int maxSteps = Mathf.Max(1, GetActiveChapterLength());
            GetUIManager().ChapterProgress?.SetProgress(Mathf.Min(currentMapNodeIndex + 1, maxSteps), maxSteps);
            return;
        }
		GetUIManager().ChapterProgress?.SetProgress(Mathf.Min(currentMapNodeIndex + 1, mapNodes.Count), mapNodes.Count);
	}

	private void ToggleMapPanel()
	{
		GetUIManager().ToggleMapPanel();
	}

	private void ShowMapPanel(bool focusCurrentNode, TweenCallback onComplete, bool animateMarker)
	{
		GetUIManager().ShowMapPanel(focusCurrentNode, onComplete, animateMarker);
	}

		private Tween HideMapPanel()
		{
			Tween mapTween = GetUIManager().HideMapPanelAnimated();
	        Tween chapterGridTween = GetUIManager().HideChapterGridPanelAnimated();
	        ClearMapDirectionCardsFromHandArea();
	        ClearOrphanedCardViews();
	        if (mapTween != null && chapterGridTween != null)
	            return DOTween.Sequence().Join(mapTween).Join(chapterGridTween).SetTarget(this);
	        return mapTween ?? chapterGridTween;
		}


    private void ClearMapDirectionCardsFromHandArea()
    {
        if (handArea == null)
            return;

        for (int i = handArea.childCount - 1; i >= 0; i--)
        {
            Transform child = handArea.GetChild(i);
            if (IsMapDirectionCardObject(child))
                Destroy(child.gameObject);
        }
    }

    private static bool IsMapDirectionCardObject(Transform child)
    {
        if (child == null)
            return false;

        if (child.name.StartsWith("MapDirection_"))
            return true;

        HandCardView cardView = child.GetComponent<HandCardView>();
        MaterialModel card = cardView != null ? cardView.Card : null;
        return card != null && !string.IsNullOrEmpty(card.instanceId) && card.instanceId.StartsWith("map_direction_");
    }
}
