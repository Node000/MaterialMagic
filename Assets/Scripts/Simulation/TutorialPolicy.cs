using System;
using System.Collections.Generic;

/// <summary>The shared tutorial rules used by both production presentation and scripted commands.</summary>
public sealed class TutorialPolicy
{
    public const int TutorialChapterNumericId = 100;
    public TutorialState State { get; }
    public event Action Changed;
    public bool FocusBattle { get; private set; }
    public EnemyModel FocusEnemy { get; private set; }
    private TutorialStep Step => State.CurrentStep;
    public bool Free => Step == TutorialStep.None || Step == TutorialStep.Grid || Step == TutorialStep.ShopBuyHint;
    public bool AllowsRefresh => !State.WaitingForContinue && (Free || Step == TutorialStep.BattleRefresh || Step == TutorialStep.EventRefresh);
    public bool AllowsEndTurn => !State.WaitingForContinue && (Free || Step == TutorialStep.Strike || Step == TutorialStep.EventSubmit);
    public bool AllowsUndo => !State.IsTutorialRun;

    public TutorialPolicy(TutorialState state = null) { State = state ?? new TutorialState(); }

    public void Initialize(bool isTutorialRun)
    {
        State.IsTutorialRun = isTutorialRun;
        State.MainTutorialRunning = isTutorialRun;
        State.TutorialBattleRunning = false;
        State.BattleInputUnlocked = false;
        State.BattleTurnIndex = 0;
        State.IsCompleted = false;
        State.MapTutorialShown = State.ShopTutorialShown = State.EventTutorialShown = false;
        Hide();
    }

    public void BeginBattle(bool focus = false, EnemyModel right = null)
    {
        FocusBattle = focus;
        FocusEnemy = right;
        State.TutorialBattleRunning = true;
        State.BattleTurnIndex = 0;
        State.BattleInputUnlocked = false;
        if (focus) Hide();
        else Show(TutorialStep.BattleInfo, true);
    }

    public void EndBattle()
    {
        State.TutorialBattleRunning = false;
        State.BattleInputUnlocked = false;
        State.BattleTurnIndex = 0;
        FocusEnemy = null;
        Hide();
    }

    public bool TryApplyFixedTurnHand(PlayerState player)
    {
        if (!State.TutorialBattleRunning || player == null) return false;
        using (player.Rules.Enter()) return ApplyFixedTurnHand(player);
    }

    private bool ApplyFixedTurnHand(PlayerState player)
    {
        State.BattleTurnIndex++;
        State.BattleInputUnlocked = false;
        MaterialEnum[] materials;
        if (State.BattleTurnIndex == 1) materials = new[] { MaterialEnum.Fire, MaterialEnum.Fire };
        else if (FocusBattle && State.BattleTurnIndex == 2)
            materials = new[] { MaterialEnum.Earth, MaterialEnum.Earth };
        else
        {
            State.BattleInputUnlocked = true;
            Hide();
            return false;
        }
        var removed = new List<MaterialModel>();
        player.ReturnHandCardsToDiscardPile(new List<MaterialModel>(player.Hand), removed);
        player.ReturnPlayZoneCardsToDiscardPile(removed);
        player.DrawSpecificMaterialsToHand(materials, true);
        if (FocusBattle)
            Show(State.BattleTurnIndex == 1 ? TutorialStep.Focus : TutorialStep.RefreshCards, false);
        // The reading sequence owns its page. Drawing must not rewind a fast click.
        else if (Step == TutorialStep.None)
            Show(TutorialStep.BattleArrowBase, true);
        return true;
    }

    public bool CanMoveCardToPlay(MaterialModel card, IReadOnlyList<MaterialModel> zone)
    {
        if (Free) return true;
        if (card == null || State.WaitingForContinue) return false;
        int count = zone?.Count ?? 0;
        switch (Step)
        {
            case TutorialStep.EventLeft: return count == 0 && card.material == MaterialEnum.Wind;
            case TutorialStep.EventCards:
            case TutorialStep.RefreshCards: return count < 2 && card.material == MaterialEnum.Earth;
            case TutorialStep.BattlePlay:
            case TutorialStep.FocusPlay:
            case TutorialStep.FinishCards: return count < 2 && card.material == MaterialEnum.Fire;
            default: return false;
        }
    }

    public void Played(int count)
    {
        if (Step == TutorialStep.EventLeft && count == 1) Show(TutorialStep.EventSubmit, false);
        if (count != 2) return;
        switch (Step)
        {
            case TutorialStep.RefreshCards: Show(TutorialStep.BattleRefresh, false); break;
            case TutorialStep.EventCards: Show(TutorialStep.EventRefresh, false); break;
            case TutorialStep.BattlePlay:
            case TutorialStep.FocusPlay:
            case TutorialStep.FinishCards: Show(TutorialStep.Strike, false); break;
        }
    }

    public bool CanReorderCards => Free || (!State.WaitingForContinue && (Step == TutorialStep.BattlePlay ||
        Step == TutorialStep.FocusPlay || Step == TutorialStep.RefreshCards || Step == TutorialStep.FinishCards ||
        Step == TutorialStep.EventCards || Step == TutorialStep.EventLeft || Step == TutorialStep.Strike ||
        Step == TutorialStep.BattleRefresh || Step == TutorialStep.EventRefresh || Step == TutorialStep.EventSubmit));

    public bool CanMovePlayCardToHand(MaterialModel card) => CanReorderCards;

    // A withdrawal invalidates the pending action, not the focus or an already completed redraw.
    public void Withdrawn()
    {
        switch (Step)
        {
            case TutorialStep.Strike:
                Show(!FocusBattle ? TutorialStep.BattlePlay :
                    State.BattleTurnIndex == 1 ? TutorialStep.FocusPlay : TutorialStep.FinishCards, false);
                break;
            case TutorialStep.BattleRefresh: Show(TutorialStep.RefreshCards, false); break;
            case TutorialStep.EventRefresh: Show(TutorialStep.EventCards, false); break;
            case TutorialStep.EventSubmit: Show(TutorialStep.EventLeft, false); break;
        }
    }

    public bool CanReplacePlayZone(int count) => Free || AllowsRefresh && count == 2;
    public bool TryGetForcedRefreshMaterialsForPlayZone(int count, List<MaterialEnum> materials)
    {
        if (materials == null) return false;
        materials.Clear();
        if (Free || !CanReplacePlayZone(count)) return false;
        var direction = Step == TutorialStep.EventRefresh ? MaterialEnum.Wind : MaterialEnum.Fire;
        materials.Add(direction);
        materials.Add(direction);
        return true;
    }

    public bool CanEndTurn(IReadOnlyList<MaterialModel> zone) =>
        Free || (Step == TutorialStep.Strike && zone?.Count == 2) ||
        (Step == TutorialStep.EventSubmit && zone?.Count == 1 && zone[0].material == MaterialEnum.Wind);

    public bool CanToggleFocus(EnemyModel enemy) => Free ||
        (Step == TutorialStep.Focus && enemy != null && ReferenceEquals(enemy, FocusEnemy));
    public void FocusChanged(EnemyModel enemy)
    {
        if (Step == TutorialStep.Focus && enemy == FocusEnemy) Show(TutorialStep.FocusPlay, false);
    }
    public void OnRefreshCompleted()
    {
        if (Step == TutorialStep.BattleRefresh) Show(TutorialStep.FinishCards, false);
        else if (Step == TutorialStep.EventRefresh) Show(TutorialStep.EventLeft, false);
    }
    public void OnBattleEndTurnStarted()
    {
        if (Step == TutorialStep.Strike || Step == TutorialStep.Grid) Hide();
    }
    public void OnLevelSelectShown(int nodeIndex)
    {
        if (!State.MainTutorialRunning || Step == TutorialStep.MapPanel || State.IsMapDirectionStep) return;
        bool intro = !State.MapTutorialShown;
        State.MapTutorialShown = true;
        Show(intro ? TutorialStep.MapPanel : TutorialStep.MapAdvance, intro);
    }
    public void OnRewardPanelShown()
    {
        if (State.MainTutorialRunning) Show(TutorialStep.RewardClaim, false);
    }
    public void OnShopPanelShown()
    {
        if (!State.MainTutorialRunning || State.ShopTutorialShown) return;
        State.ShopTutorialShown = true;
        Show(TutorialStep.ShopBuyHint, false);
    }
    public void OnEventOptionsShown()
    {
        if (State.MainTutorialRunning && !State.EventTutorialShown) Show(TutorialStep.EventOptions, true);
    }
    public void OnEventOptionResolved()
    {
        if (Step != TutorialStep.EventSubmit) return;
        State.EventTutorialShown = true;
        Hide();
    }
    public void Complete()
    {
        if (!State.IsTutorialRun) return;
        State.IsCompleted = true;
        State.MainTutorialRunning = State.TutorialBattleRunning = false;
        Hide();
    }

    /// <summary>Explicit scripted continuation. Paragraph count defaults to one without presentation.</summary>
    public bool Continue()
    {
        if (!State.WaitingForContinue) return false;
        if (State.ParagraphIndex + 1 < State.ParagraphCount)
        {
            State.ParagraphIndex++;
            NotifyChanged();
            return true;
        }
        switch (State.CurrentStep)
        {
            case TutorialStep.BattleInfo: Show(TutorialStep.BattleEnemyInfo, true); break;
            case TutorialStep.BattleEnemyInfo: Show(TutorialStep.BattleArrowBase, true); break;
            case TutorialStep.BattleArrowBase: Show(TutorialStep.BattleMagicBook, true); break;
            case TutorialStep.BattleMagicBook: Show(TutorialStep.BattlePlay, false); break;
            case TutorialStep.MapPanel: Show(TutorialStep.MapMovement, false); break;
            case TutorialStep.EventOptions: Show(TutorialStep.EventCards, false); break;
            default: Hide(); break;
        }
        return true;
    }

    public void Show(TutorialStep step, bool continueAfterLastParagraph)
    {
        State.CurrentStep = step;
        State.StepRevision++;
        State.ParagraphIndex = 0;
        State.ParagraphCount = 1;
        State.ContinueAfterLastParagraph = continueAfterLastParagraph;
        NotifyChanged();
    }
    private void NotifyChanged()
    {
        Action notify = () => Changed?.Invoke();
        if (!RuleExecutionScope.DeferFeedback(notify)) notify();
    }

    public void Hide() => Show(TutorialStep.None, false);

    /// <summary>Presentation supplies localized paragraph count, never decides the next rule step.</summary>
    public void ConfigureParagraphCount(int count)
    {
        State.ParagraphCount = Math.Max(1, count);
        State.ParagraphIndex = Math.Min(State.ParagraphIndex, State.ParagraphCount - 1);
    }
}
