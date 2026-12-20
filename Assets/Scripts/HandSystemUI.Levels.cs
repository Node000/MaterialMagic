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
    private void ShowLevelSelect()
    {
        if (externalSecondFloorBattleHost)
            return;
        chapterMapMoveInProgress = false;
        busy = true;
        SetButtonsInteractable(interactable: false);
        HideLevelSelectPanel();
        EnsureChapterMapGrid();
        RunMapGridModel grid = ChapterMapGrid;
        if (grid == null || grid.CellCount == 0)
        {
            ShowVictoryPanel();
            return;
        }

        ChapterGridPanelUI panel = GetUIManager().ChapterGridPanel;
        if (panel != null)
            panel.SetDirectionCardSource(handArea, mapDirectionCardPrefab, cardSpacing);
        GetUIManager().ShowChapterGridPanel(grid);
        if (secondFloorRun)
            return;

        TutorialManager?.OnLevelSelectShown(currentMapNodeIndex);
        if (ShouldActivateBossMapForCurrentSelection(grid))

        {
            if (panel != null)
            {
                panel.SetInputLocked(true);
                panel.PlayBossTransform(() =>
                {
                    ActivateBossMapForCurrentSelection(panel);
                    panel.SetInputLocked(false);
                });
            }
            else
            {
                ActivateBossMapForCurrentSelection(null);
            }
        }
	}

    private bool ShouldActivateBossMapForCurrentSelection(RunMapGridModel grid)
    {
        ConfigureRunMapProgress();
        return runManager != null && runManager.Session.RequiresBossMapActivation;
    }

    private void ActivateBossMapForCurrentSelection(ChapterGridPanelUI panel)
    {
        runManager?.Session.ActivatePendingBossMap();
        panel?.RefreshCellVisuals();
        panel?.RefreshTexts();
        SaveRunProgress();
    }

	private void CreateLevelSelectPanel()
	{
		GetUIManager().ShowLevelSelect(mapNodes, currentMapNodeIndex);
		RunMapNodeModel currentNode = currentMapNodeIndex >= 0 && currentMapNodeIndex < mapNodes.Count ? mapNodes[currentMapNodeIndex] : null;
		bool hasDebugRewardOption = currentNode != null &&
			((currentNode.leftLevel != null && currentNode.leftLevel.numericId == DebugRewardLevelNumericId) ||
			(currentNode.rightLevel != null && currentNode.rightLevel.numericId == DebugRewardLevelNumericId));
		if (!hasDebugRewardOption)
			TutorialManager?.OnLevelSelectShown(currentMapNodeIndex);
	}

	private void HideLevelSelectPanel()
	{
		GetUIManager().HideLevelSelect();
	}

	private void HideLevelSelectPanelAnimated(Action onComplete = null)
	{
		GetUIManager().HideLevelSelectAnimated(onComplete);
	}

	private List<LevelData> GetLevels(LevelType type)
	{
		List<LevelData> list = new List<LevelData>();
		foreach (LevelData value in GameDataDatabase.LevelData.Values)
		{
			if (value.levelType == type)
			{
				list.Add(value);
			}
		}
		return list;
	}

	private List<LevelData> GetBattleLevels()
	{
		List<LevelData> levels = GetLevels(LevelType.Battle);
		RemoveBossBattleLevel(levels, GetBossBattleLevel(levels));
		return levels;
	}

	private LevelData GetBossBattleLevel()
	{
		return GetBossBattleLevel(null);
	}

	private LevelData GetBossBattleLevel(List<LevelData> battleLevels)
	{
		LevelData bossLevel = null;
		if (battleLevels != null)
		{
			for (int i = 0; i < battleLevels.Count; i++)
			{
				LevelData level = battleLevels[i];
				if (level != null && IsBattleLevel(level) && (bossLevel == null || level.numericId > bossLevel.numericId))
					bossLevel = level;
			}
			return bossLevel;
		}

		foreach (LevelData level in GameDataDatabase.LevelData.Values)
		{
			if (level != null && IsBattleLevel(level) && (bossLevel == null || level.numericId > bossLevel.numericId))
				bossLevel = level;
		}
		return bossLevel;
	}

	private static bool IsBattleLevel(LevelData level)
	{
		return level != null && (level.levelType == LevelType.Battle || level.levelType == LevelType.Elite);
	}

	private void RemoveBossBattleLevel(List<LevelData> levels, LevelData bossLevel)
	{
		if (levels == null || bossLevel == null)
			return;

		for (int i = levels.Count - 1; i >= 0; i--)
		{
			LevelData level = levels[i];
			if (IsBattleLevel(level) && level.numericId == bossLevel.numericId)
				levels.RemoveAt(i);
		}
	}

	private List<LevelData> GetEventLevels()
	{
		return GetLevels(LevelType.Event);
	}

	private List<LevelData> GetRestLevels()
	{
		return GetLevels(LevelType.Rest);
	}

	public UIManager GetUIManager()
	{
		if ((Object)(object)uiManager == (Object)null)
		{
			uiManager = ((Component)this).GetComponent<UIManager>();
			if ((Object)(object)uiManager == (Object)null)
				uiManager = ((Component)this).gameObject.AddComponent<UIManager>();
			uiManager.Initialize(this, ((Component)this).transform);
		}
		return uiManager;
	}

	public void StartLevel(LevelData level)
	{
        if (externalSecondFloorBattleHost)
            return;
        StartResolvedLevel(level, ResolveSelectedMapLevel(level, false), false);
    }

    private void StartResolvedLevel(LevelData selectedMapLevel, LevelData level, bool isBoss)
    {
        chapterMapMoveInProgress = false;
        if (level == null)
            return;
        ClearNodeChoiceSessions();
        currentChapterMapBossLevel = isBoss;

		RunAnalyticsLedger.BeginNode();
		RunAnalyticsLedger.SetNode(currentMapNodeIndex + 1, level != null ? level.levelType.ToString() : string.Empty, level != null ? level.numericId : 0);
        EmitNodeEnter(level);
		GameLog.Data($"Start level node={currentMapNodeIndex + 1}/{mapNodes.Count} id={level.id} type={level.levelType}");
		currentLevel = level;
		runManager?.SelectCurrentNodeLevel(level);
        ConfigureRunNode(level, currentChapterMapBossLevel);
        HideMagicSellPopup();
		if (currentMapNodeIndex >= 0 && currentMapNodeIndex < mapNodes.Count)
		{
			mapNodes[currentMapNodeIndex].selectedLevel = selectedMapLevel ?? level;
            RevealSelectedMapLevel(mapNodes[currentMapNodeIndex], selectedMapLevel ?? level);
			GetUIManager().MapPanel?.RefreshNodeVisual(currentMapNodeIndex);
			GetUIManager().MapPanel?.SetPlayerMarkerNodeIndex(currentMapNodeIndex);
		}
        SaveRunProgress();
        busy = true;
        SetButtonsInteractable(interactable: false);
        Tween mapHideTween = HideMapPanel();
        bool levelSelectHidden = false;
        HideLevelSelectPanelAnimated(() => levelSelectHidden = true);
        StartCoroutine(StartLevelAfterTransitionRoutine(level, null, mapHideTween, () => levelSelectHidden));
	}

	private void RevealSelectedMapLevel(RunMapNodeModel node, LevelData selectedLevel)
	{
		if (node == null || selectedLevel == null)
			return;

		if (node.leftLevel == selectedLevel)
			node.leftHidden = false;
		if (node.rightLevel == selectedLevel)
			node.rightHidden = false;
	}

	private LevelData ResolveSelectedMapLevel(LevelData level, bool isBoss)
	{
            if (runManager != null)
                runManager.SetActiveChapter(activeChapter ?? GetActiveChapter());
            return RunLevelRules.ResolveSelectedLevel(runManager, level, isBoss);
	}

    private static bool IsEventLikeLevel(LevelType levelType)
    {
        return levelType == LevelType.Event || levelType == LevelType.RemoveMaterial || levelType == LevelType.AddMaterial;
    }

        private void StartSavedLevel(LevelData level, RunSaveData saveData)
        {
            ClearNodeChoiceSessions();
            if (level == null)
                return;

            RunMapCellModel currentCell = ChapterMapGrid != null ? ChapterMapGrid.GetCurrentCell() : null;
            currentChapterMapBossLevel = currentCell != null && (currentCell.isBoss || ChapterMapGrid.bossMapActive);
            currentLevel = level;
            runManager?.RestoreCurrentNodeLevel(level);
            if (currentMapNodeIndex >= 0 && currentMapNodeIndex < mapNodes.Count)
            {
                mapNodes[currentMapNodeIndex].selectedLevel = level;
                RevealSelectedMapLevel(mapNodes[currentMapNodeIndex], level);
                GetUIManager().MapPanel?.RefreshNodeVisual(currentMapNodeIndex);
                GetUIManager().MapPanel?.SetPlayerMarkerNodeIndex(currentMapNodeIndex);
            }
            busy = true;
            SetButtonsInteractable(false);
            Tween mapHideTween = HideMapPanel();
            bool levelSelectHidden = false;
            HideLevelSelectPanelAnimated(() => levelSelectHidden = true);
            StartCoroutine(StartLevelAfterTransitionRoutine(level, saveData, mapHideTween, () => levelSelectHidden));
        }

				private IEnumerator StartLevelAfterTransitionRoutine(LevelData level, RunSaveData saveData, Tween mapHideTween, Func<bool> isLevelSelectHidden)
        {
            bool battleLevel = IsBattleLevel(level);
            if (battleLevel)
                yield return WaitForTweenProgress(mapHideTween, battleStartMapHideProgress);
            else
            {
                yield return WaitForTweenCompletion(mapHideTween);
                yield return WaitForCondition(isLevelSelectHidden);
            }
            yield return null;
            StartLevelAfterSelectClosed(level, saveData, battleLevel ? mapHideTween : null, battleLevel ? isLevelSelectHidden : null);
        }

				private IEnumerator WaitForTweenProgress(Tween tween, float progress)
		{
			if (tween == null)
				yield break;

			progress = Mathf.Clamp01(progress);
			while (tween.IsActive() && !tween.IsComplete() && tween.ElapsedPercentage(false) < progress)
				yield return null;
		}

		private IEnumerator WaitForTweenCompletion(Tween tween)
		{
			if (tween != null && tween.IsActive() && !tween.IsComplete())
				yield return tween.WaitForCompletion();
		}

		private IEnumerator WaitForCondition(Func<bool> condition)
		{
			if (condition == null)
				yield break;

			while (!condition())
				yield return null;
		}

				private void StartLevelAfterSelectClosed(LevelData level)
        {
            StartLevelAfterSelectClosed(level, null, null, null);
        }

				private void StartLevelAfterSelectClosed(LevelData level, RunSaveData saveData, Tween mapHideTween, Func<bool> isLevelSelectHidden)
	    {

				if (IsEventLikeLevel(level.levelType))
				{
					StartEventLevel(level, RunSaveSystem.GetSavedEvent(saveData, level));
				}
				else if (level.levelType == LevelType.Shop)
				{
					StartShopLevel(level, RunSaveSystem.GetSavedShop(saveData, level));
				}
				else if (level.levelType == LevelType.Rest)
				{
					StartRestLevel(level, RunSaveSystem.GetSavedEvent(saveData, level));
				}
				else if (level.levelType == LevelType.Reward)
				{
					StartRewardLevel(level);
				}
				else
				{
					StartBattleLevel(level, RunSaveSystem.GetSavedBattle(saveData), mapHideTween, isLevelSelectHidden);
				}
			}


						private void StartBattleLevel(LevelData level, BattleNodeSaveData savedBattle = null, Tween mapHideTween = null, Func<bool> isLevelSelectHidden = null, Func<bool> isPresentationReady = null)
						{
							if (battleStartRoutine != null)
								StopCoroutine(battleStartRoutine);
							deferEnemyViewCreation = false;
							battleStartRoutine = StartCoroutine(StartBattleLevelRoutine(level, savedBattle, mapHideTween, isLevelSelectHidden, isPresentationReady));
						}

					private IEnumerator StartBattleLevelRoutine(LevelData level, BattleNodeSaveData savedBattle, Tween mapHideTween, Func<bool> isLevelSelectHidden, Func<bool> isPresentationReady)
					{
			//IL_004b: Unknown result type (might be due to invalid IL or missing references)
			//IL_0056: Expected O, but got Unknown
	        int configuredEnemyCount = level.randomEnemyGroups != null && level.randomEnemyGroups.Length > 0
	            ? level.randomEnemyGroups[0].enemies.Length
	            : level.enemies != null && level.enemies.Length > 0 ? level.enemies.Length : (level.enemyIds != null ? level.enemyIds.Length : 0);
			GameLog.Data("Start battle level=" + level.id + " enemies=" + configuredEnemyCount);
	        if (AudioManager.Instance != null)
	        {
	            if (currentChapterMapBossLevel)
	                AudioManager.Instance.PlayBossBattleMusic();
	            else
	                AudioManager.Instance.PlayBattleMusic();
	        }
				currentLevel = level;
				runManager?.BeginLevel(level);
        battleManager.ConfigureLevelContext(level, activeChapter != null ? activeChapter.numericId : 0, currentChapterMapBossLevel);
        runManager?.SetBattle(battleManager);

					currentEvent = null;
					refreshUsedThisTurn = false;
					ResetBattleDeckState();
					if (mapHideTween == null)
						mapHideTween = HideMapPanel();
					enemyModels.Clear();
				battleManager.ClearEnemies();
	        ClearEnemyViews();
	        deferEnemyViewCreation = true;
	        if (savedBattle != null)
	        {
	            RunSaveSystem.RestoreBattle(savedBattle, battleManager, playerState);
	            deferEnemyViewCreation = false;
	            yield return PrewarmBattleEnemyAssetsRoutine();
	            yield return CreateDeferredEnemyViewsRoutine();
	            yield return WaitForTweenCompletion(mapHideTween);
            yield return WaitForCondition(isLevelSelectHidden);
            yield return null;
            SetPlayLimitDisplayShown(true, true);
            RefreshStaticUI();
	            RefreshMaterialListPanel();
	            RebuildCards(true);
	            RefreshEnemyUI((RectTransform)null, true);
	            ResetMagicHighlights();
	            busy = false;
	            SetButtonsInteractable(true);
	            SaveRunProgress();
	            battleStartRoutine = null;
	            yield break;
	        }
        runManager?.AdvanceRunRandomStep();

				bool tutorialBattle = TutorialManager != null && TutorialManager.ShouldUseTutorialBattle(level);
        yield return SpawnBattleLevelEnemiesRoutine(level);
        deferEnemyViewCreation = false;
	        yield return PrewarmBattleEnemyAssetsRoutine();
		        yield return CreateDeferredEnemyViewsRoutine();
						yield return WaitForTweenCompletion(mapHideTween);
						yield return WaitForCondition(isLevelSelectHidden);
						yield return null;
			if (battleManager.Enemies.Count != 0)
			{
	            battleManager.BeginBattleRules();
					yield return null;
					SetPlayLimitDisplayShown(true);
                    if (tutorialBattle)
                    {
                        bool focus = level.numericId == TutorialManagerUI.TutorialFocusLevelId;
                        TutorialManager.RulePolicy.BeginBattle(focus, focus ? battleManager.Enemies[1] : null);
                        while (TutorialManager.CurrentStep == TutorialStep.BattleInfo ||
                               TutorialManager.CurrentStep == TutorialStep.BattleEnemyInfo) yield return null;
                    }
					BeginPlayerTurn(playerState.DrawCount);
			        SaveRunProgress();
					ResetMagicHighlights();
                    if (isPresentationReady != null)
                        yield return WaitForCondition(isPresentationReady);
					busy = false;

				SetButtonsInteractable(interactable: true);
			}
	        battleStartRoutine = null;
		}

        private IEnumerator SpawnBattleLevelEnemiesRoutine(LevelData level)
		{
	        if (level.randomEnemyGroups != null && level.randomEnemyGroups.Length > 0)
	        {
	            LevelEnemyGroupData group = SelectLevelEnemyGroup(level);
	            if (group != null && group.enemies != null)
	            {
	                for (int i = 0; i < group.enemies.Length; i++)
	                {
	                    battleManager.SpawnEnemy(group.enemies[i]);
	                    yield return null;
	                }
	            }
	        }
			else if (level.enemies != null && level.enemies.Length > 0)
			{
				for (int i = 0; i < level.enemies.Length; i++)
				{
                    var placement = level.enemies[i];
                    if (level.numericId == TutorialManagerUI.TutorialFocusLevelId &&
                        GameDataDatabase.TryGetEnemyData(placement.enemyId, out EnemyData dummy))
                        battleManager.SpawnEnemy(TutorialDummyLEnemyModel.FocusVariant(dummy, i == 0), placement.x, placement.y);
                    else battleManager.SpawnEnemy(placement);
					yield return null;
				}
			}
			else if (level.enemyIds != null)
			{
				for (int i = 0; i < level.enemyIds.Length; i++)
				{
					battleManager.SpawnEnemy(level.enemyIds[i]);
					yield return null;
				}
			}

			EmitBattleStart(level);
		}

		private IEnumerator PrewarmBattleEnemyAssetsRoutine()
		{
			for (int i = 0; i < enemyModels.Count; i++)
			{
				EnemyModel model = enemyModels[i];
				if (model == null || model.Data == null)
					continue;
				EnemyVisualLoader.LoadStaticSpriteOrSample(model.Data);
				EnemyVisualLoader.LoadAnimatorController(model.Data);
				IReadOnlyList<EnemyIntentData> intents = model.CurrentIntents;
				for (int intentIndex = 0; intents != null && intentIndex < intents.Count; intentIndex++)
					EnemyIntentView.PrewarmIntentSprite(intents[intentIndex]);
				yield return null;
			}
		}

		private IEnumerator CreateDeferredEnemyViewsRoutine()
		{
			if ((Object)enemyArea == (Object)null || (Object)enemyViewPrefab == (Object)null)
				yield break;

			int count = enemyModels.Count;
				for (int i = 0; i < count; i++)
				{
					CreateEnemyView(enemyModels[i], i, count);
					LayoutEnemyViews();
					yield return null;
				}
				enemyModel = GetFirstAliveEnemy();
				LayoutEnemyViews();
				RefreshEnemyUI((RectTransform)null, true);
				yield return null;
			}


		private void BeginPlayerTurn(int drawCount)
			{
				battleManager?.BeginPlayerTurnStartRules(drawCount, TryApplyFixedTutorialHand);
				refreshUsedThisTurn = false;
				ResetContinuousCastCounterUI();
				suppressEnemyIntentRefresh = false;
				RefreshEnemyUI();
				GetUIManager().PlayerFeedback?.UpdateVignetteRange(playerState);
				RefreshStaticUI();
				RefreshMaterialListPanel();
				RebuildCards(animateFromCurrent: true);
				GetUIManager().TurnBanner?.Show(LocalizationSystem.GetText("ui.battle.turn_banner.player", "你的回合"));
			}



		private bool TryApplyFixedTutorialHand()
		{
			return TutorialManager != null && TutorialManager.TryApplyFixedTurnHand(playerState);
		}


			private void StartShopLevel(LevelData level, ShopNodeSaveData savedShopState = null)

		{

		GameLog.Data("Start shop level=" + level.id);
        if (AudioManager.Instance != null)
            AudioManager.Instance.PlayGameplayMusic();
		ResetBattleDeckState();
		currentLevel = level;
		runManager?.BeginLevel(level);
        currentEvent = null;
        pendingRewardMagic = null;
        pendingMagicModifier = null;
		HideMapPanel();
        GetUIManager().HideRewardPanel();
        GetUIManager().RewardGridPanel?.Hide();
        GetUIManager().MagicModifierSelectionPanel?.Hide();
			enemyModels.Clear();
			battleManager.ClearEnemies();
			ClearEnemyViews();

		if ((Object)eventPanel != (Object)null)
		{
			eventPanel.Close();
			eventPanel = null;
		}
		RebuildCards(animateFromCurrent: true);
        RefreshStaticUI();
		RefreshMaterialListPanel();
            // Only the explicit resume path can supply saved stock; a level ID can recur.
            GetUIManager().ShowShopPanel(level, savedShopState);
            SaveRunProgressForce();

	        TutorialManager?.OnShopPanelShown();

		refreshUsedThisTurn = false;
		busy = true;
		SetButtonsInteractable(interactable: false);
	}

	private EventPanelUI GetOrCreateEventPanel()
	{
		EventPanelUI panel = GetComponent<EventPanelUI>();
		if (panel == null)
			panel = gameObject.AddComponent<EventPanelUI>();
		return panel;
	}

		private void StartRestLevel(LevelData level, EventNodeSaveData savedEvent = null)
		{

		GameLog.Data("Start rest level=" + level.id);
        if (AudioManager.Instance != null)
            AudioManager.Instance.PlayGameplayMusic();
		ResetBattleDeckState();
		currentLevel = level;
		runManager?.BeginLevel(level);
		HideMapPanel();
			enemyModels.Clear();
			battleManager.ClearEnemies();
			ClearEnemyViews();


		if ((Object)eventPanel != (Object)null)
			eventPanel.Close();
		eventPanel = GetOrCreateEventPanel();
		Transform transform = ((Component)this).transform;
		eventPanel.Initialize((RectTransform)((transform is RectTransform) ? transform : null), GetDefaultFont(), DrawRestOptionsHand);
			currentEvent = CreateRestEventModel(level);
            currentEvent.RestoreSaveData(savedEvent);
            if (currentEvent.CurrentOptions.Length > 0)
            {
                DrawRestOptionsHand();
                skipNextEventOptionsDraw = true;
            }
				eventPanel.Bind(currentEvent);
            SaveRunProgress();

			refreshUsedThisTurn = false;

		busy = false;
		SetButtonsInteractable(interactable: true);
	}

	private void StartRewardLevel(LevelData level)
	{
		GameLog.Data("Start reward level=" + level.id);
        if (AudioManager.Instance != null)
            AudioManager.Instance.PlayGameplayMusic();
		ResetBattleDeckState();
		currentLevel = level;
		runManager?.BeginLevel(level);
		currentEvent = null;
		HideMapPanel();
			enemyModels.Clear();
			battleManager.ClearEnemies();
			ClearEnemyViews();

		if ((Object)eventPanel != (Object)null)
		{
			eventPanel.Close();
			eventPanel = null;
		}

		BonusLevelData bonusData = GetBonusLevelData(level);
		GetUIManager().RewardGridPanel?.ShowNewGrid(bonusData, playerState);
        if (TutorialManager != null && TutorialManager.IsTutorialRun) TutorialManager.RulePolicy.Show(TutorialStep.Grid, false);
		refreshUsedThisTurn = false;
		playerState.DrawBasicMaterialCards(bonusData != null && bonusData.drawCount > 0 ? bonusData.drawCount : 5);
		RefreshStaticUI();
		RefreshMaterialListPanel();
		RebuildCards(animateFromCurrent: true);
		busy = false;
		SetButtonsInteractable(interactable: true);
	}

	private BonusLevelData GetBonusLevelData(LevelData level)
	{
		if (level != null && level.bonusLevelId > 0 && GameDataDatabase.TryGetBonusLevelData(level.bonusLevelId, out BonusLevelData bonusData))
			return bonusData;
		if (level != null && GameDataDatabase.TryGetBonusLevelData(level.numericId, out bonusData))
			return bonusData;
		return null;
	}

		private void StartEventLevel(LevelData level, EventNodeSaveData savedEvent = null)
		{

		//IL_0028: Unknown result type (might be due to invalid IL or missing references)
		//IL_0033: Expected O, but got Unknown
		//IL_007e: Unknown result type (might be due to invalid IL or missing references)
		//IL_0089: Expected O, but got Unknown
		//IL_00c0: Unknown result type (might be due to invalid IL or missing references)
		//IL_00d5: Expected O, but got Unknown
		//IL_0114: Unknown result type (might be due to invalid IL or missing references)
		//IL_011f: Expected O, but got Unknown
		//IL_0142: Unknown result type (might be due to invalid IL or missing references)
		//IL_014c: Expected O, but got Unknown
		GameLog.Data("Start event level=" + level.id);
        if (AudioManager.Instance != null)
            AudioManager.Instance.PlayGameplayMusic();
		ResetBattleDeckState();
		currentLevel = level;
		runManager?.BeginLevel(level);
		HideMapPanel();
		EventData eventData = null;
		if (level.eventPoolId > 0)
			GameDataDatabase.TryGetEventData(level.eventPoolId, out eventData);
		if (eventData == null)
		{
			using (IEnumerator<EventData> enumerator = GameDataDatabase.EventData.Values.GetEnumerator())
			{
				if (enumerator.MoveNext())
				{
					eventData = enumerator.Current;
				}
			}
		}
		if (eventData == null)
		{
			return;
		}
			currentEvent = new EventModel(eventData, (min, max) => ChoiceRuleRandom.Next(playerState, min, max));
            currentEvent.RestoreSaveData(savedEvent);
            EmitEventEnter();

		if ((Object)eventPanel != (Object)null)
		{
			eventPanel.Close();
		}
		eventPanel = GetOrCreateEventPanel();
		EventPanelUI eventPanelUI = eventPanel;
		Transform transform = ((Component)this).transform;
			eventPanelUI.Initialize((RectTransform)((transform is RectTransform) ? transform : null), GetDefaultFont(), DrawEventOptionsHand);
            if (currentEvent.CurrentOptions.Length > 0)
            {
                DrawEventOptionsHand();
                skipNextEventOptionsDraw = true;
            }
				eventPanel.Bind(currentEvent);
            SaveRunProgress();
			refreshUsedThisTurn = false;

			enemyModels.Clear();
			battleManager.ClearEnemies();
			ClearEnemyViews();

		busy = false;
		SetButtonsInteractable(interactable: true);
	}

	private void DrawEventOptionsHand()
	{
		if (currentEvent == null || playerState == null)
		{
			return;
		}

        if (skipNextEventOptionsDraw)
        {
            skipNextEventOptionsDraw = false;
            return;
        }

		int drawCount = currentEvent.Data.drawCount >= 0 ? currentEvent.Data.drawCount : playerState.DrawCount;
		GameLog.Data($"Draw event options hand count={drawCount}");
		refreshUsedThisTurn = false;
        if (TutorialManager != null && TutorialManager.ShouldUseTutorialEventFixedDraw(currentEvent.Data))
        {
            List<MaterialModel> removedTemporaryCards = new List<MaterialModel>();
            playerState.ReturnHandCardsToDiscardPile(new List<MaterialModel>(playerState.Hand), removedTemporaryCards);
            playerState.ReturnPlayZoneCardsToDiscardPile(removedTemporaryCards);
            playerState.DrawSpecificMaterialsToHand(new[] { MaterialEnum.Earth, MaterialEnum.Earth }, true);
            TutorialManager.OnEventOptionsShown();
        }
        else
        {
		    playerState.DrawCards(drawCount);
        }
		RefreshStaticUI();
		RefreshMaterialListPanel();
		RebuildCards(animateFromCurrent: true);
	}

    private EventModel CreateRestEventModel(LevelData level)
    {
        return runManager != null ? RunLevelRules.CreateRestEvent(runManager, level, playerState != null ? playerState.DrawCount : 5)
            : EventRestRules.CreateModel(level, playerState != null ? playerState.DrawCount : 5, NextRunRandomInt);
    }

    private string CreateRandomRecipe(int length)
    {
        char[] recipe = new char[Mathf.Max(1, length)];
        for (int i = 0; i < recipe.Length; i++)
            recipe[i] = (char)('0' + NextRunRandomInt(1, 5));
        return new string(recipe);
    }

    private void DrawRestOptionsHand()
    {
        if (playerState == null)
            return;

        if (skipNextEventOptionsDraw)
        {
            skipNextEventOptionsDraw = false;
            return;
        }

        const int restDrawCount = 2;
        GameLog.Data($"Draw rest options hand count={restDrawCount}");
        refreshUsedThisTurn = false;
        playerState.DrawCards(restDrawCount);
        RefreshStaticUI();
        RefreshMaterialListPanel();
        RebuildCards(animateFromCurrent: true);
    }
}
