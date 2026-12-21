using System.Collections.Generic;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "TutorialManagerUI")]
#endif
public class TutorialManagerUI : MonoBehaviour, IPointerClickHandler
{
    public const int TutorialChapterNumericId = TutorialPolicy.TutorialChapterNumericId;
    public const int TutorialBattleLevelId = 1001;
    public const int TutorialEventLevelId = 1002;
    public const int TutorialRestLevelId = 201;
    public const int TutorialFocusLevelId = 1004;
    public const int TutorialGridLevelId = 301;
    public const int TutorialBossLevelId = 1005;
    public const int TutorialEventNumericId = 1001;

    /// <summary>教程开局固定金币（不走进阶金币倍率，也不影响普通新局）。</summary>
    public const int TutorialStartGold = 10;

    [SerializeField] private RectTransform stepsRoot;
    [SerializeField] private TutorialCutoutMaskUI cutoutMask;
    [SerializeField] private TutorialInputBlockerUI inputBlocker;

    private HandSystemUI owner;
    private readonly Dictionary<TutorialStep, GameObject> stepObjects = new Dictionary<TutorialStep, GameObject>();
    public TutorialPolicy RulePolicy { get; } = new TutorialPolicy();
    private TutorialStep currentStep => RulePolicy.State.CurrentStep;
    private bool mainTutorialRunning => RulePolicy.State.MainTutorialRunning;
    private bool tutorialBattleRunning => RulePolicy.State.TutorialBattleRunning;
    private bool waitingForStepClick => RulePolicy.State.WaitingForContinue;
    private readonly List<RectTransform> cutoutTargets = new List<RectTransform>();
    private int clickFrame = -1;
    private Vector2 authoredPosition;
    private RectTransform rewardWindow;
    private Vector2 rewardWindowSize;
    private RectTransform windowRect;
    private GameObject pendingWindow;
    private bool sampledPosition;
    private Vector2 lastWindowPosition;
    private const float FrameGap = 32f;
    private readonly List<Graphic> ignoredDecorations = new List<Graphic>();
    private readonly List<RaycastResult> buttonHits = new List<RaycastResult>();
    private bool redrawReady;
    public TutorialStep CurrentStep => currentStep;
    public bool MainTutorialRunning => mainTutorialRunning;
    public bool TutorialBattleRunning => tutorialBattleRunning;
    public bool IsCompleted => RulePolicy.State.IsCompleted;
    public bool IsTutorialRun => RulePolicy.State.IsTutorialRun;
    public bool IsMapTutorialBlockingInput => RulePolicy.State.IsMapTutorialBlockingInput;
    public bool AllowsRefreshShortcut => RulePolicy.AllowsRefresh;
    public bool AllowsRefreshButton => RulePolicy.AllowsRefresh;
    public bool AllowsEndTurnButton => RulePolicy.AllowsEndTurn;
    public bool AllowsUndoShortcut => RulePolicy.AllowsUndo;
    public event System.Action StepChanged;

    public void Initialize(HandSystemUI owner)
    {
        this.owner = owner;
        CacheSteps();
        CacheCutoutMask();
        CacheInputBlocker();

        RulePolicy.Changed -= OnRulePolicyChanged;
        RulePolicy.Changed += OnRulePolicyChanged;
        RulePolicy.Initialize(owner != null && owner.ActiveChapterNumericId == TutorialChapterNumericId);
        SetMapTutorialInputLocked(false);
    }

    public void OnLevelSelectShown(int nodeIndex)
    {
        RulePolicy.OnLevelSelectShown(nodeIndex);
    }

    public bool ShouldUseTutorialBattle(LevelData level)
    {
        return IsTutorialRun && level != null && (level.numericId == TutorialBattleLevelId || level.numericId == TutorialFocusLevelId);
    }

    public void BeginTutorialBattle()
    {
        RulePolicy.BeginBattle();
    }

    public void EndTutorialBattle()
    {
        RulePolicy.EndBattle();
    }

    public bool TryApplyFixedTurnHand(PlayerState playerState)
    {
        return RulePolicy.TryApplyFixedTurnHand(playerState);
    }

    public bool CanMoveCardToPlay(MaterialModel card, IReadOnlyList<MaterialModel> playZone)
    {
        return RulePolicy.CanMoveCardToPlay(card, playZone);
    }

    public bool CanMovePlayCardToHand(MaterialModel card)
    {
        return RulePolicy.CanMovePlayCardToHand(card);
    }

    public bool CanReplacePlayZone(int playZoneCount)
    {
        return RulePolicy.CanReplacePlayZone(playZoneCount);
    }

    /// <summary>
    /// 换牌页的强制换牌结果：按玩家放进出牌区的张数，依次取「上 上 下」序列，不足循环补齐，
    /// 保证“放 3 张 → 上 上 下”的演示不变，同时支持 1–任意张。
    /// </summary>
    public bool TryGetForcedRefreshMaterialsForPlayZone(int playZoneCount, List<MaterialEnum> materials)
    {
        return RulePolicy.TryGetForcedRefreshMaterialsForPlayZone(playZoneCount, materials);
    }

    public void OnRefreshCompleted(PlayerState playerState)
    {
        RulePolicy.OnRefreshCompleted();
    }

    public bool CanEndTurn(IReadOnlyList<MaterialModel> playZone)
    {
        return RulePolicy.CanEndTurn(playZone);
    }

    public void OnBattleCardsPlayed(IReadOnlyList<MaterialModel> playZone)
    {
        if (!tutorialBattleRunning)
            return;
    }

    public void OnBattleCardCanceled(IReadOnlyList<MaterialModel> playZone)
    {
        if (!tutorialBattleRunning || currentStep != TutorialStep.BattlePlay)
            return;
    }

    public void OnBattleReadyToEndTurn(IReadOnlyList<MaterialModel> playZone)
    {
        if (!tutorialBattleRunning || currentStep != TutorialStep.BattlePlay)
            return;
    }

    public void OnBattleEndTurnStarted()
    {
        RulePolicy.OnBattleEndTurnStarted();
    }

    public bool CanToggleFocus(EnemyModel enemy)
    {
        return RulePolicy.CanToggleFocus(enemy);
    }

    public void OnFocusTargetChanged(EnemyModel enemy)
    {
    }

    public void OnRewardPanelShown()
    {
        RulePolicy.OnRewardPanelShown();
    }

    /// <summary>选中奖励道具（钩子保留作语义显式：道具现在会自动进入第一位空槽）。</summary>
    public void OnRewardMagicSelected()
    {
    }

    public void CompleteTutorial(PlayerState playerState, IReadOnlyList<RunMapNodeModel> mapNodes, int currentMapNodeIndex, ChapterData chapter, LevelData currentLevel)
    {
        RulePolicy.Complete();
    }

    public void OnEventOptionsShown()
    {
        RulePolicy.OnEventOptionsShown();
    }

    public void OnEventOptionResolved()
    {
        RulePolicy.OnEventOptionResolved();
    }

    public bool ShouldUseTutorialEventFixedDraw(EventData eventData)
    {
        return IsTutorialRun && eventData != null && eventData.numericId == TutorialEventNumericId;
    }

    /// <summary>商店面板显示时调用。教程只在**首次**打开商店时给一页购买提示（战后自动商店）。</summary>
    public void OnShopPanelShown()
    {
        RulePolicy.OnShopPanelShown();
    }

    public void OnPointerClick(PointerEventData eventData) => ConsumeBlockingTutorialClick(eventData);

    public bool ConsumeBlockingTutorialClick(PointerEventData eventData)
    {
        if (WasTutorialClickConsumedThisFrame()) return true;
        if (!waitingForStepClick) return false;
        if (pendingWindow != null) return true;
        if (eventData == null || eventData.button != PointerEventData.InputButton.Left || eventData.dragging)
            return true;

        clickFrame = Time.frameCount;
        owner.GetUIManager().UnpinUnifiedDetailPopup();
        owner.GetUIManager().HideUnifiedDetailPopup(null);
        ContinueTutorial();
        return true;
    }
    public bool WasTutorialClickConsumedThisFrame() => clickFrame == Time.frameCount;

    public bool ContinueTutorial()
    {
        bool finishReward = currentStep == TutorialStep.SortReward;
        if (!RulePolicy.Continue()) return false;
        if (finishReward) owner.FinishReward();
        return true;
    }

    private void LateUpdate()
    {
        if (currentStep != TutorialStep.None) TrackTargets();
    }

    // Ignore looping highlights and idle animations. Only the entrance of the
    // panel or cards that determine this step's position can delay its text.
    private bool WaitingForLayout(int targetCount)
    {
        var ui = owner.GetUIManager();
        if (currentStep == TutorialStep.Grid)
            return ui.RewardGridPanel == null || !ui.RewardGridPanel.gameObject.activeInHierarchy ||
                   ui.RewardGridPanel.IsTransitioning;
        if (targetCount == 0) return true;
        switch (currentStep)
        {
            case TutorialStep.MapPanel:
            case TutorialStep.MapMovement:
                return ui.ChapterGridPanel.IsTransitioning;
            case TutorialStep.ShopBuyHint:
                return DOTween.IsTweening(ui.ShopPanel, true);
            case TutorialStep.EventOptions:
                return owner.IsTutorialEventTransitioning;
            case TutorialStep.BattleArrowBase:
            case TutorialStep.BattlePlay:
            case TutorialStep.FocusPlay:
            case TutorialStep.RefreshCards:
            case TutorialStep.FinishCards:
            case TutorialStep.EventCards:
            case TutorialStep.EventLeft:
                for (int i = 0; i < targetCount; i++)
                    if (DOTween.IsTweening(cutoutTargets[i], true)) return true;
                break;
        }
        return false;
    }

    private void RevealWhenReady(int targetCount)
    {
        if (pendingWindow == null) return;
        if (WaitingForLayout(targetCount))
        {
            sampledPosition = false;
            return;
        }

        Vector2 position = windowRect.anchoredPosition;
        bool stable = sampledPosition && (position - lastWindowPosition).sqrMagnitude < 1f;
        lastWindowPosition = position;
        sampledPosition = true;
        if (!stable) return;
        pendingWindow.SetActive(true);
        pendingWindow = null;
    }

    private void TrackTargets()
    {
        cutoutTargets.Clear();
        owner.GetTutorialTargets(currentStep, cutoutTargets);
        // Choice panels can raise themselves again on refresh. Stay above that
        // panel without moving ahead of unrelated overlays such as settings.
        var panel = owner.TutorialChoicePanel(currentStep);
        if (panel != null && panel.gameObject.activeInHierarchy && panel.parent == transform.parent &&
            panel.GetSiblingIndex() > transform.GetSiblingIndex())
            transform.SetSiblingIndex(panel.GetSiblingIndex());
        bool passive = currentStep == TutorialStep.Grid || currentStep == TutorialStep.ShopBuyHint;
        bool inspect = currentStep == TutorialStep.BattleMagicBook || currentStep == TutorialStep.EventOptions;
        // Keep the frame on the requested action while allowing edits to the pending arrows.
        int highlighted = cutoutTargets.Count;
        if (!RulePolicy.Free && RulePolicy.CanReorderCards) owner.AppendEditableArrows(cutoutTargets);
        inputBlocker.BlockWholeScreen = cutoutTargets.Count == 0 || (waitingForStepClick && !inspect);
        inputBlocker.SetTargetList(cutoutTargets);
        cutoutTargets.RemoveRange(highlighted, cutoutTargets.Count - highlighted);
        if (cutoutMask != null)
        {
            owner.SetTutorialSlots(cutoutMask, currentStep);
            cutoutMask.MobileLayout = IsMobileTutorialContext();
            // The free grid and the frames between discarding and drawing have no input target.
            bool layoutOnly = currentStep == TutorialStep.Grid || (cutoutMask.MobileLayout && (
                currentStep == TutorialStep.FinishCards || currentStep == TutorialStep.EventLeft ||
                currentStep == TutorialStep.BattleRefresh || currentStep == TutorialStep.EventRefresh));
            cutoutMask.RewardBoard = currentStep == TutorialStep.Grid ? owner.GetUIManager().RewardGridPanel?.transform as RectTransform : null;
            cutoutMask.BorderOnly = passive || cutoutTargets.Count == 0;
            cutoutMask.gameObject.SetActive(cutoutTargets.Count > 0 || layoutOnly);
            cutoutMask.SingleFrame = true;
            cutoutMask.ActionButton = currentStep == TutorialStep.BattleRefresh || currentStep == TutorialStep.EventRefresh ||
                                      currentStep == TutorialStep.Strike || currentStep == TutorialStep.EventSubmit;
            cutoutMask.MobileOptionCount = cutoutMask.MobileLayout && currentStep == TutorialStep.EventOptions
                ? cutoutTargets.Count : 0;
            cutoutMask.OffsetStrike = currentStep == TutorialStep.Strike || currentStep == TutorialStep.EventSubmit;
            if (currentStep == TutorialStep.EventOptions)
                owner.GetUIManager().UnifiedDetailPopup?.AppendTutorialDetails(cutoutTargets);
            cutoutMask.SetTargetList(cutoutTargets);
            if ((cutoutTargets.Count > 0 || layoutOnly) && windowRect != null)
                cutoutMask.PlaceWindow(windowRect, authoredPosition, FrameGap, currentStep, panel);
        }
        RevealWhenReady(highlighted);
        if (!redrawReady && (currentStep == TutorialStep.BattleRefresh || currentStep == TutorialStep.EventRefresh) && cutoutTargets.Count > 0)
            ClearButtonObstruction(cutoutTargets[0]);
    }

    // A foreground decorative panel can cover the redraw button on narrow layouts.
    // Only ignore passive images above the actual button and restore them on step exit.
    private void ClearButtonObstruction(RectTransform button)
    {
        if (EventSystem.current == null) return;
        var canvas = button.GetComponentInParent<Canvas>()?.rootCanvas;
        if (canvas == null) return;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var e = new PointerEventData(EventSystem.current) {
            position = RectTransformUtility.WorldToScreenPoint(camera, button.TransformPoint(button.rect.center))
        };
        EventSystem.current.RaycastAll(e, buttonHits);
        int hit = buttonHits.FindIndex(r => r.gameObject.transform.IsChildOf(button));
        redrawReady = hit == 0;
        for (int i = 0; i < hit; i++)
        {
            var obj = buttonHits[i].gameObject;
            if (!obj.TryGetComponent<Image>(out var image) || obj.GetComponent<Selectable>() != null ||
                ExecuteEvents.GetEventHandler<IPointerClickHandler>(obj) != null) continue;
            ignoredDecorations.Add(image);
            image.raycastTarget = false;
        }
    }

    private void RestoreDecorations()
    {
        foreach (var image in ignoredDecorations) if (image != null) image.raycastTarget = true;
        ignoredDecorations.Clear();
        redrawReady = false;
    }

    private int Page()
    {
        switch (currentStep)
        {
            case TutorialStep.MapPanel: return 1;
            case TutorialStep.MapMovement: return 2;
            case TutorialStep.BattleInfo: return 3;
            case TutorialStep.BattleEnemyInfo: return 4;
            case TutorialStep.BattleArrowBase: return 5;
            case TutorialStep.BattleMagicBook: return 6;
            case TutorialStep.BattlePlay: return 7;
            case TutorialStep.Strike: return RulePolicy.FocusBattle ? (RulePolicy.State.BattleTurnIndex == 1 ? 14 : 16) : 8;
            case TutorialStep.RewardClaim: return 9;
            case TutorialStep.SortReward: return 10;
            case TutorialStep.ShopBuyHint: return 11;
            case TutorialStep.Focus: return 13;
            case TutorialStep.FocusPlay: return 14;
            case TutorialStep.RefreshCards:
            case TutorialStep.BattleRefresh: return 15;
            case TutorialStep.FinishCards: return 16;
            case TutorialStep.Grid: return 17;
            case TutorialStep.EventOptions: return 20;
            case TutorialStep.EventCards:
            case TutorialStep.EventRefresh: return 22;
            case TutorialStep.EventLeft:
            case TutorialStep.EventSubmit: return 23;
            case TutorialStep.Upgrade:
            case TutorialStep.UpgradeTarget: return 24;
            default: return 25;
        }
    }

    // Each page reuses an authored window, including the separate mobile layout.
    private TutorialStep Layout(int page)
    {
        switch (page)
        {
            case 1: return TutorialStep.MapPanel;
            case 2: return TutorialStep.MapMovement;
            case 11: return TutorialStep.ShopBuyHint;
            case 20: return TutorialStep.EventOptions;
            // Battle_Play and Battle_Refresh have offset child panels. Use the
            // centered window so its RectTransform matches the visible frame.
            default: return TutorialStep.BattleInfo;
        }
    }

    private void OnRulePolicyChanged()
    {
        if (windowRect != null) windowRect.anchoredPosition = authoredPosition;
        if (rewardWindow != null)
        {
            rewardWindow.sizeDelta = rewardWindowSize;
            rewardWindow = null;
        }
        windowRect = null;
        pendingWindow = null;
        sampledPosition = false;
        RestoreDecorations();
        foreach (var obj in stepObjects.Values) obj.SetActive(false);
        if (cutoutMask != null) cutoutMask.gameObject.SetActive(false);
        SetInputBlockerActive(false);
        if (currentStep == TutorialStep.None)
        {
            if (owner != null && IsTutorialRun) SetMapTutorialInputLocked(false);
            StepChanged?.Invoke();
            return;
        }

        gameObject.SetActive(true);
        transform.SetAsLastSibling();
        if (currentStep == TutorialStep.MapAdvance)
        {
            SetMapTutorialInputLocked(false);
            SetInputBlockerActive(true);
            TrackTargets();
            StepChanged?.Invoke();
            return;
        }
        int page = Page();
        var window = stepObjects[Layout(page)];
        pendingWindow = window;
        windowRect = (RectTransform)window.transform;
        authoredPosition = windowRect.anchoredPosition;
        var title = FindStepText(window.transform, "Title");
        var body = FindStepText(window.transform, "Body");
        if (currentStep == TutorialStep.Grid && body != null)
        {
            // The visible frame inside Battle_Info has fixed anchors. Resize only this instance.
            rewardWindow = (RectTransform)body.transform.parent;
            rewardWindowSize = rewardWindow.sizeDelta;
            rewardWindow.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, windowRect.rect.height * 2.25f);
            windowRect = rewardWindow;
            authoredPosition = windowRect.anchoredPosition;
        }
        string key = "tutorial.v2." + page + (currentStep == TutorialStep.UpgradeTarget ? ".target" : "");
        bool mobileText = (page == 6 || page == 20 || currentStep == TutorialStep.Upgrade) && IsMobileTutorialContext();
        if (title != null)
        {
            title.alignment = TextAlignmentOptions.Center;
            title.text = LocalizationSystem.GetText(key + ".title", "");
        }
        if (body != null)
        {
            body.enableAutoSizing = true;
            body.fontSizeMin = 14f;
            string shared = LocalizationSystem.GetText(key, "");
            body.text = mobileText ? LocalizationSystem.GetText(key + ".mobile", shared) : shared;
        }
        foreach (var graphic in window.GetComponentsInChildren<Graphic>(true))
            graphic.raycastTarget = false;
        if (currentStep == TutorialStep.MapPanel || currentStep == TutorialStep.MapMovement)
            SetMapTutorialInputLocked(IsMapTutorialBlockingInput);
        if (cutoutMask != null) cutoutMask.transform.SetAsFirstSibling();
        SetInputBlockerActive(!RulePolicy.Free);
        TrackTargets();
        StepChanged?.Invoke();
    }

    private void OnDisable() => RestoreDecorations();
    private void OnDestroy() => RulePolicy.Changed -= OnRulePolicyChanged;
    private const string MobileSceneName = "SampleScene_PE";

    private void CacheSteps()
    {
        stepObjects.Clear();
        RectTransform root = stepsRoot != null ? stepsRoot : transform.Find("Steps") as RectTransform;
        if (root == null)
            root = transform as RectTransform;

        AddStep(root, TutorialStep.BattleInfo, "Battle_Info");
        AddStep(root, TutorialStep.BattleEnemyInfo, "Battle_EnemyInfo");
        AddStep(root, TutorialStep.BattleArrowBase, "Battle_ArrowBase");
        AddStep(root, TutorialStep.BattleMagicBook, "Battle_MagicBook");
        AddStep(root, TutorialStep.BattlePlayLimit, "Battle_PlayLimit");
        AddStep(root, TutorialStep.BattlePlay, "Battle_Play");
        AddStep(root, TutorialStep.BattleRefresh, "Battle_Refresh");
        AddStep(root, TutorialStep.MapPanel, "Map_Panel");
        AddStep(root, TutorialStep.MapMovement, "Map_Movement");
        AddStep(root, TutorialStep.MapStepLimit, "Map_StepLimit");
        AddStep(root, TutorialStep.RewardClaim, "Reward_Claim");
        AddStep(root, TutorialStep.ShopBuyHint, "Shop_BuyHint");
        AddStep(root, TutorialStep.EventOptions, "Event_Options");
        // 已从流程中删除的页面（旧 20 页版）：Battle_Combo / Battle_Cancel / Reward_UndoHint /
        // Shop_OrderHint / Shop_UndoHint / Event_Refresh / Rest_Options —— 场景对象已删，
        // 需要恢复时从 git 取回旧场景对象名（与上述名字一致）并在此处重新登记即可。
    }

    private void AddStep(RectTransform root, TutorialStep step, string objectName)
    {
        Transform child = root != null ? root.Find(objectName) : null;
        if (child != null)
            stepObjects[step] = child.gameObject;
    }

    private bool IsMobileTutorialContext()
    {
        return gameObject.scene.name == MobileSceneName || Application.isMobilePlatform;
    }

    private TMP_Text FindStepText(Transform root, string name)
    {
        if (root == null)
            return null;

        TMP_Text[] texts = root.GetComponentsInChildren<TMP_Text>(true);
        for (int i = 0; i < texts.Length; i++)
        {
            TMP_Text text = texts[i];
            if (text != null && text.name == name)
                return text;
        }
        return null;
    }

    private void SetMapTutorialInputLocked(bool locked)
    {
        if (owner == null)
            return;

        owner.GetUIManager().ChapterGridPanel?.SetInputLocked(locked);
    }

    private void CacheCutoutMask()
    {
        if (cutoutMask == null)
            cutoutMask = GetComponentInChildren<TutorialCutoutMaskUI>(true);
    }

    private void CacheInputBlocker()
    {
        if (inputBlocker == null)
        {
            Transform existing = transform.Find("InputBlocker");
            if (existing != null)
                inputBlocker = existing.GetComponent<TutorialInputBlockerUI>();
        }

        if (inputBlocker == null)
        {
            // 场景里没有时的运行时兵底（正式结构应直接搭在 TutorialRoot/InputBlocker）。
            GameObject blocker = new GameObject("InputBlocker", typeof(RectTransform), typeof(CanvasRenderer), typeof(TutorialInputBlockerUI));
            blocker.transform.SetParent(transform, false);
            RectTransform rectTransform = blocker.GetComponent<RectTransform>();
            rectTransform.anchorMin = Vector2.zero;
            rectTransform.anchorMax = Vector2.one;
            rectTransform.offsetMin = Vector2.zero;
            rectTransform.offsetMax = Vector2.zero;
            inputBlocker = blocker.GetComponent<TutorialInputBlockerUI>();
        }

        inputBlocker.raycastTarget = true;
        inputBlocker.transform.SetAsFirstSibling();
        inputBlocker.gameObject.SetActive(false);
    }

    private void SetInputBlockerActive(bool active)
    {
        if (inputBlocker == null)
            return;

        inputBlocker.gameObject.SetActive(active);
        if (active)
            inputBlocker.transform.SetAsFirstSibling();
    }

}
