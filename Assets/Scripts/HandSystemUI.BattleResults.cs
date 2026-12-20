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
	private IEnumerator FinishBattleRoutine()
	{
		HideContinuousCastCounterUI();
		SetPlayLimitDisplayShown(false);
        if (committedTurn == null)
        {
		yield return PlayPendingEnemyDeaths();
        if (battleManager != null && battleManager.KillAliveMinionsForVictory())
        {
            RefreshEnemyUI((RectTransform)null, false);
            yield return PlayPendingEnemyDeaths();
        }
        }
		List<HandCardView> views = new List<HandCardView>(cardViews);
        List<MaterialModel> battleEndRemovedTemporaryCards = committedTurn != null
            ? new List<MaterialModel>(committedTurn.RemovedTemporaryCards) : new List<MaterialModel>();
        if (committedTurn == null) battleManager?.FinishBattleRules(battleEndRemovedTemporaryCards);
        // 埋点：战斗结束（胜利分支；玩家已倒下时战斗失败由 ShowRunResultPanel 负责）
        if (!externalSecondFloorBattleHost && playerState != null && playerState.CurrentHealth > 0)
        {
            RunAnalyticsLedger.SetNodeResult("battle_win");
            EmitBattleEnd("win");
        }
        TutorialManager?.EndTutorialBattle();
        if (AudioManager.Instance != null)
            AudioManager.Instance.PlayGameplayMusic();
		ResetMagicHighlights();
		GetUIManager().PlayArea?.HideResolveIndicator();
		bool returnDone = false;
		AnimateReturningViews(views, battleEndRemovedTemporaryCards, GetDiscardPileArea(), (TweenCallback)delegate
		{
			returnDone = true;
		});
		while (!returnDone)
			yield return null;

			RestoreBattleDeckState();
			RebuildCards(animateFromCurrent: true);
			refreshUsedThisTurn = false;
            if (debugBattleActive)
            {
                debugBattleActive = false;
                PvOnlyBossEndCinematicUI bossEndCinematic = GetUIManager().PvOnlyBossEndCinematic;
                if (bossEndCinematic != null)
                    yield return bossEndCinematic.Play();
                currentLevel = null;
                busy = false;
                SetButtonsInteractable(true);
                yield break;
            }
			busy = true;
			SetButtonsInteractable(interactable: false);
        RunTransition battleTransition = CommitRunBattleWin();
		if (battleTransition != null && battleTransition.To == RunFlowState.Victory)
        {
            TutorialManager?.CompleteTutorial(playerState, mapNodes, currentMapNodeIndex, activeChapter ?? GetActiveChapter(), currentLevel);
            ShowVictoryPanel();
            yield break;
        }
        if (TutorialManager != null && TutorialManager.IsTutorialRun && currentLevel?.numericId == TutorialManagerUI.TutorialFocusLevelId)
        {
            pendingBattleRewardShop = false;
            FinishReward();
            yield break;
        }
		ShowRewardPanel();
	}

    private bool ShouldCompleteRunAfterCurrentBattle()
    {
        if (externalSecondFloorBattleHost || !currentChapterMapBossLevel)
            return false;

        RunMapGridModel grid = ChapterMapGrid;
        return grid != null && grid.HasFixedBossPath ? grid.IsCurrentCellEnd : IsFinalChapter(activeChapter ?? GetActiveChapter());
    }

    private bool IsFinalChapter(ChapterData chapter)
    {
        if (chapter == null)
            return false;

        int lastChapterNumericId = 0;
        foreach (ChapterData data in GameDataDatabase.ChapterData.Values)
        {
            // The tutorial chapter (numericId 100) is not a playable run chapter;
            // exclude it so a single-chapter run (e.g. chapter_001) is treated as final.
            if (data != null && data.numericId != TutorialManagerUI.TutorialChapterNumericId && data.numericId > lastChapterNumericId)
                lastChapterNumericId = data.numericId;
        }
        return chapter.numericId >= lastChapterNumericId;
    }

	private void ShowRewardPanel()
	{
		StartCoroutine(ShowRewardPanelRoutine());
	}

    private IEnumerator ShowRewardPanelRoutine()
    {
        BeginBattleRewardPreparation();
		busy = true;
		currentEvent = null;
		SetButtonsInteractable(interactable: false);
        pendingBattleRewardShop = !externalSecondFloorBattleHost;
        if (pendingBattleRewardShop)
            RunAnalyticsLedger.MarkBattleShopPending();
        SaveRunProgress();

        // 结算基础金币改为战斗结束后自动获取（统一固定值），不再由玩家点击领取。
        // 改造前按关卡池/精英/Boss 变化的基础金币数值，改为结算“更多金币”选项的追加量。
        PendingBattleGoldChoiceReward = RollBattleGoldReward();
        PendingBattleGoldReward = RollBaseBattleGoldReward();
        if (PendingBattleGoldReward > 0)
        {
            yield return GainGoldAnimated(PendingBattleGoldReward, GetBattleRewardGoldSourceRect(), false);
            SaveRunProgressForce();
        }

        if (runEnded)
            yield break;

        BeginBattleRewardSession();
		GetUIManager().ShowRewardPanel();
	}
}
