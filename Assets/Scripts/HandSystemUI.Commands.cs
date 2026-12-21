using System;
using System.Collections.Generic;
using UnityEngine;

public partial class HandSystemUI
{

    internal bool IsTutorialEventTransitioning => eventPanel != null && eventPanel.IsTransitioning;

    internal RectTransform TutorialChoicePanel(TutorialStep step)
    {
        var ui = GetUIManager();
        switch (step)
        {
            case TutorialStep.EventCards:
            case TutorialStep.EventRefresh:
            case TutorialStep.EventLeft:
            case TutorialStep.EventSubmit:
            case TutorialStep.EventOptions: return eventPanel?.TutorialPanel;
            case TutorialStep.Upgrade:
            case TutorialStep.UpgradeTarget:
            case TutorialStep.Enchant: return ui.MagicModifierSelectionPanel?.transform as RectTransform;
            case TutorialStep.EnchantTarget: return ui.MaterialSelectionPanel?.transform as RectTransform;
            default: return null;
        }
    }

    internal void SetTutorialSlots(TutorialCutoutMaskUI mask, TutorialStep step)
    {
        mask.CompactItemFrame = !UsesFixedMagicSlots &&
            (step == TutorialStep.BattleMagicBook || step == TutorialStep.SortReward ||
             step == TutorialStep.UpgradeTarget);
        mask.MobileActionAnchor = refreshButton != null ? refreshButton.transform as RectTransform : null;
        mask.PlayPreview = step == TutorialStep.BattlePlay ? playArea : null;
        mask.EmptySlots = 2 - playerState.PlayZone.Count;
        mask.PreviewSpacing = playCardSpacing;
    }

    internal void AppendEditableArrows(List<RectTransform> targets)
    {
        foreach (var card in playerState.PlayZone)
            if (FindView(card)?.RectTransform is RectTransform rect) targets.Add(rect);
        foreach (var card in playerState.Hand)
            if (FindView(card)?.RectTransform is RectTransform rect && !targets.Contains(rect)) targets.Add(rect);
    }

    internal void GetTutorialTargets(TutorialStep step, List<RectTransform> targets)
    {
        void Add(RectTransform rect)
        {
            if (rect != null && rect.gameObject.activeInHierarchy) targets.Add(rect);
        }
        var ui = GetUIManager();
        switch (step)
        {
            case TutorialStep.ShopBuyHint: Add(ui.ShopPanel?.TutorialExit); break;
            case TutorialStep.MapPanel: Add(ui.ChapterGridPanel?.transform as RectTransform); break;
            case TutorialStep.MapAdvance:
            case TutorialStep.MapMovement: Add(ui.ChapterGridPanel?.TutorialUp); break;
            case TutorialStep.BattleInfo:
            case TutorialStep.BattleEnemyInfo:
            case TutorialStep.Focus:
                foreach (var enemy in enemyViewStates)
                {
                    if (step == TutorialStep.Focus && enemy.model != TutorialManager.RulePolicy.FocusEnemy) continue;
                    if (step == TutorialStep.BattleEnemyInfo)
                    {
                        Add(enemy.viewUI?.HealthBarRoot);
                        Add(enemy.healthText?.rectTransform);
                    }
                    else
                    {
                        Add(enemy.viewUI?.BodyRoot ?? enemy.viewRect);
                        Add(enemy.intentRoot);
                    }
                    break;
                }
                break;
            case TutorialStep.Upgrade: Add(ui.MagicModifierSelectionPanel?.GetOptionRect(0)); break;
            case TutorialStep.BattleMagicBook:
            case TutorialStep.UpgradeTarget:
                foreach (var item in magicViews)
                    if (item.Magic?.NumericId == 2) Add(item.transform as RectTransform);
                break;
            case TutorialStep.Enchant: Add(ui.MagicModifierSelectionPanel?.GetOptionRect(0)); break;
            case TutorialStep.EnchantTarget: ui.MaterialSelectionPanel?.CollectTutorialTargets(targets); break;
            case TutorialStep.BattleArrowBase:
            case TutorialStep.BattlePlay:
            case TutorialStep.FocusPlay:
            case TutorialStep.RefreshCards:
            case TutorialStep.FinishCards:
            case TutorialStep.EventCards:
            case TutorialStep.EventLeft:
                foreach (var card in playerState.Hand)
                {
                    Add(FindView(card)?.RectTransform);
                    if (step == TutorialStep.BattleArrowBase) break;
                }
                break;
            case TutorialStep.BattleRefresh:
            case TutorialStep.EventRefresh: Add(refreshButton.transform as RectTransform); break;
            case TutorialStep.Strike:
            case TutorialStep.EventSubmit: Add(endTurnButton.transform as RectTransform); break;
            case TutorialStep.RewardClaim: Add(ui.RewardPanel?.TutorialItem); break;
            case TutorialStep.SortReward:
                foreach (var item in magicViews)
                    if (item.Magic != null) Add(item.transform as RectTransform);
                break;
            case TutorialStep.EventOptions:
                if (eventPanel != null) foreach (var rect in eventPanel.TutorialOptions) Add(rect);
                break;
        }
    }

    private BattleCommandSession commandSession;
    private bool unboundRefreshUsedThisTurn;

    // Replaces the old field without changing any existing save/analytics/reset call sites.
    // A null player during Awake/transition never creates a session or throws.
    private bool refreshUsedThisTurn
    {
        get => GetCommandSession()?.RefreshUsedThisTurn ?? unboundRefreshUsedThisTurn;
        set
        {
            unboundRefreshUsedThisTurn = value;
            BattleCommandSession session = GetCommandSession();
            if (session == null) return;
            if (!value) session.BeginPlayerTurn();
            else session.RestoreRefreshUsedThisTurn(true);
        }
    }

    private BattleCommandSession GetCommandSession()
    {
        if (playerState == null) return null;
        bool battleContext = currentEvent == null &&
            (currentLevel == null || (currentLevel.levelType != LevelType.Rest && currentLevel.levelType != LevelType.Reward)) &&
            (debugBattleActive || IsBattleLevel(currentLevel) || (runManager != null && runManager.State == RunFlowState.Battle));
        // The completed level stays attached until the settlement (including sorting) closes.
        if (runManager?.State == RunFlowState.Reward) battleContext = false;
        BattleManager commandBattle = battleContext ? battleManager : null;
        TutorialPolicy policy = TutorialManager?.RulePolicy;
        if (commandSession == null || !ReferenceEquals(commandSession.Player, playerState) ||
            !ReferenceEquals(commandSession.Battle, commandBattle) || !ReferenceEquals(commandSession.Tutorial, policy))
        {
            bool refreshUsed = commandSession != null && ReferenceEquals(commandSession.Player, playerState)
                ? commandSession.RefreshUsedThisTurn : unboundRefreshUsedThisTurn;
            commandSession = new BattleCommandSession(playerState, commandBattle, policy);
            commandSession.RestoreRefreshUsedThisTurn(refreshUsed);
        }
        return commandSession;
    }

    private bool TryMoveHandCardCommand(MaterialModel card, int index, bool allowDisabled)
    {
        BattleCommandSession session = GetCommandSession();
        if (session == null) return false;
        BattleCommandResult result = session.Execute(BattleCommand.Play(card, index, allowDisabled));
        if (!result.Accepted)
        {
            if (result.Rejection == BattleCommandRejection.DisabledCard) ShowDisabledCardPopup();
            else if (result.Rejection == BattleCommandRejection.PlayLimitReached) ShowPlayLimitPopup();
            return false;
        }
        ClearPlayedCardFeedback(card);
        if (session.Battle != null) FlashCompletedRecipes(card);
        TutorialManager?.OnBattleCardsPlayed(playerState.PlayZone);
        TutorialManager?.OnBattleReadyToEndTurn(playerState.PlayZone);
        if (result.EnemyBuffChanged) RefreshEnemyUI();
        return true;
    }

    private bool TryWithdrawCardCommand(MaterialModel card, int index)
    {
        BattleCommandSession session = GetCommandSession();
        if (session == null || !session.Execute(BattleCommand.Withdraw(card, index)).Accepted) return false;
        TutorialManager?.OnBattleCardCanceled(playerState.PlayZone);
        RefreshEndTurnButtonText();
        RefreshPlayerAnimationState();
        return true;
    }

    private void FlashCompletedRecipes(MaterialModel card)
    {
        var tokens = ArrowReadSystem.PreviewMatches(playerState.PlayZone).Tokens;
        int inserted = playerState.PlayZone.IndexOf(card);
        foreach (var view in magicViews)
        {
            if (view == null || view.Magic == null) continue;
            int length = view.Magic.GetCombatTrigger(playerState).Length;
            for (int start = 0; length > 0 && start + length <= tokens.Count; start++)
            {
                if (!view.Magic.IsMatch(tokens, start, playerState)) continue;
                bool usesCard = false;
                for (int i = start; i < start + length; i++)
                    if (tokens[i].SourceCardIndex == inserted) { usesCard = true; break; }
                if (!usesCard) continue;
                // Reuse only the slot flash. Direction waves belong to the actual cast.
                view.PlayTriggerFeedback(null);
                break;
            }
        }
    }

    private bool TryReorderCardCommand(MaterialModel card, bool inPlayZone, int index)
    {
        BattleCommandSession session = GetCommandSession();
        return session != null && session.Execute(inPlayZone ? BattleCommand.ReorderPlay(card, index)
            : BattleCommand.ReorderHand(card, index)).Accepted;
    }

    private BattleCommandResult ExecuteRefreshCommand(bool ignoreOncePerTurn)
    {
        return GetCommandSession()?.Execute(BattleCommand.Refresh(ignoreOncePerTurn));
    }

    private bool TryToggleFocusCommand(EnemyModel enemy)
    {
        BattleCommandSession session = GetCommandSession();
        if (session == null || !session.Execute(BattleCommand.ToggleFocus(enemy)).Accepted) return false;
        RefreshEnemyUI();
        TutorialManager?.OnFocusTargetChanged(battleManager.FocusTarget);
        return true;
    }

    private bool TryReorderMagicCommand(int from, int to, int visualCount)
    {
        BattleCommandSession session = GetCommandSession();
        return session != null && session.Execute(BattleCommand.ReorderMagic(from, to, visualCount, UsesFixedMagicSlots)).Accepted;
    }

    private bool TryBeginBattleEndTurnCommand()
    {
        BattleCommandSession session = GetCommandSession();
        return session != null && session.Execute(BattleCommand.EndTurn()).Accepted;
    }
}
