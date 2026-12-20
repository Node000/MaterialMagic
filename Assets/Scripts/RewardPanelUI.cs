using System;
using System.Collections;
using System.Collections.Generic;
using DG.Tweening;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using TMPro;

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "RewardOptionView")]
#endif
public class RewardOptionView : MonoBehaviour
{
    [SerializeField] private TMP_Text labelText;
    [SerializeField] private Button button;

    public void Bind(string label, Action onClick)
    {
        CacheReferences();
        if (labelText != null)
            labelText.text = label;
        if (button != null)
        {
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(() => onClick?.Invoke());
        }
        gameObject.SetActive(true);
    }

    public void Hide()
    {
        gameObject.SetActive(false);
    }

    private void CacheReferences()
    {
        if (button == null)
            button = GetComponent<Button>();
        if (labelText == null)
            labelText = UIManager.FindChildComponent<TMP_Text>(transform, "Text");
        if (labelText == null)
            labelText = GetComponentInChildren<TMP_Text>(true);
    }
}

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "RewardPanelUI")]
#endif
public class RewardPanelUI : MonoBehaviour
{
    [SerializeField] private Vector2 choiceSlotSize = new Vector2(200f, 150f);
    [SerializeField] private float choiceSlotSpacing = 220f;
    [SerializeField] private string goldCoinSpritePath = "Images/Bonus/coin1";
    [SerializeField] private Vector2 magicChoiceCellSize = new Vector2(196f, 92f);
    [SerializeField] private float magicChoiceSpacing = 230f;
    [SerializeField] private RectTransform materialCardPrefab;
    [Tooltip("结算“一个特定道具”用的独立奖励卡预制体（RewardItemCard，与道具栏的 MagicSlot_PC 分开）；留空时回退为克隆事件三选一的卡面。")]
    [SerializeField] private RectTransform rewardItemCardPrefab;

    private readonly List<MagicItemView> rewardMagicViews = new List<MagicItemView>();
    private HandSystemUI owner;
    private Button endButton;

    // 美术统一把面板按钮改成图标后，按钮文案由美术控制；代码只负责点击行为。
    [Header("场景绑定（优先于按名字查找）")]
    [Tooltip("事件道具奖励面板；留空时先按名字找父物体下的 RewardMagicChoicePanel，找不到再运行时创建（PE / PvOnly 旧场景）。")]
    [SerializeField] private RectTransform magicChoicePanel;
    [Tooltip("事件道具奖励面板的返回按钮；留空时按名字在面板内查找。")]
    [SerializeField] private Button magicChoiceBackButton;
    [Tooltip("结算箭头槽下方的名称文案；留空时按名字查找，再找不到才运行时创建（旧场景）。")]
    [SerializeField] private TMP_Text arrowChoiceLabel;

    private RectTransform magicChoiceContent;
    private bool magicClaimed;
    private MagicItemView selectedMagicView;
    private MagicItemView hoveredMagicView;
    private Tween selectedMagicTween;
    private bool magicOnlyMode;
    private Action magicOnlyCompleted;
    private RewardOptionView magicOnlyOptionView;
    private List<MagicData> currentMagicChoices = new List<MagicData>();
    private RectTransform cachedMaterialCardPrefab;
    private Coroutine magicChoicePrewarmRoutine;
    private bool magicChoicesPrebound;

    // 结算三选一（战斗胜利）。
    private IChoiceSession boundSession;
    public IChoiceSession Session => boundSession;
    private bool UseProductionAnalytics => owner == null || !owner.IsExternalSecondFloorBattleHost;
    public bool IsPresentationInProgress => claimInProgress;
    private BattleRewardChoices currentChoices;
    private bool settlementClaimed;
    private bool claimInProgress;
    private RectTransform choiceArea;
    private RectTransform optionArea;
    private RectTransform goldChoiceSlot;
    private RectTransform itemChoiceSlot;
    internal RectTransform TutorialItem => itemChoiceSlot;
    private RectTransform arrowChoiceSlot;
    private TMP_Text goldChoiceLabel;
    private MagicItemView itemChoiceCard;
    private MagicModel itemChoicePreview;
    private RectTransform arrowChoiceCard;
    private MaterialModel arrowChoicePreview;
    private RectTransform hoveredChoiceSlot;
    private SpringLineHighlightUI hoveredChoiceFrame;

    private const float SelectedMagicScale = 1.24f;
    private const float HoverMagicScaleBonus = 0.08f;

    public void Initialize(HandSystemUI owner)
    {
        this.owner = owner;
        CacheReferences();
        gameObject.SetActive(false);
    }

    public void Show()
    {
        if (claimInProgress) return;
        if (owner == null)
            return;

        boundSession = owner.EnsureBattleRewardSession();
        if (boundSession.IsComplete)
            return;
        magicOnlyMode = false;
        magicOnlyCompleted = null;
        magicClaimed = false;
        settlementClaimed = false;
        claimInProgress = false;
        currentMagicChoices = new List<MagicData>();
        currentChoices = ((RewardSession)boundSession).BattleChoices;
        selectedMagicView = null;
        hoveredMagicView = null;
        owner.SelectPendingRewardMagic(null);
        gameObject.SetActive(true);
        SetTitle(LocalizationSystem.GetText("ui.reward_panel.title", "选择一个奖励"));
        CacheReferences();
        ClearChoiceHover(false);
        HideMagicChoices();
        HideArrowChoiceCard();
        RefreshChoiceSlots();
        owner.GetUIManager().TutorialManager?.OnRewardPanelShown();
        EmitRewardEnter();
    }

    // ── 埋点（batch 1）：奖励面板相关事件 ──

    /// <summary>结算三选一面板打开（reward_enter）。</summary>
    private void EmitRewardEnter()
    {
        if (!UseProductionAnalytics || owner == null || currentChoices == null)
            return;

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.GoldChoiceAmount] = currentChoices.GoldAmount;
        LevelData level = owner.CurrentLevelForAnalytics;
        if (level != null)
        {
            payload[AnalyticsProperty.IsElite] = level.levelType == LevelType.Elite;
        }
        payload[AnalyticsProperty.IsBoss] = owner.CurrentLevelIsBossForAnalytics;
        if (currentChoices.Magic != null)
        {
            payload[AnalyticsProperty.OfferMagicIds] = currentChoices.Magic.id;
            payload[AnalyticsProperty.OfferCount] = 1;
        }
        if (currentChoices.Arrow != null)
        {
            payload[AnalyticsProperty.ArrowOfferMaterial] = currentChoices.Arrow.material.ToString();
            if (currentChoices.Arrow.HasModifier && currentChoices.Arrow.modifierData != null)
                payload[AnalyticsProperty.ArrowOfferModifier] = currentChoices.Arrow.modifierData.id;
        }
        if (owner.PlayerState != null)
        {
            payload[AnalyticsProperty.Hp] = owner.PlayerState.CurrentHealth;
            payload[AnalyticsProperty.Gold] = owner.PlayerState.Gold;
        }
        AnalyticsService.Track(AnalyticsEvent.RewardEnter, payload);
    }

    /// <summary>候选道具展示（magic_offer）。</summary>
    private void EmitMagicOffer(IReadOnlyList<MagicData> offers, string source)
    {
        if (!UseProductionAnalytics || offers == null || offers.Count == 0)
            return;

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.OfferSource] = source;
        payload[AnalyticsProperty.OfferMagicIds] = AnalyticsService.JoinList(RunAnalyticsLedger.MagicIdList(offers));
        payload[AnalyticsProperty.OfferCount] = offers.Count;
        if (owner != null && owner.PlayerState != null)
        {
            payload[AnalyticsProperty.Gold] = owner.PlayerState.Gold;
            payload[AnalyticsProperty.Hp] = owner.PlayerState.CurrentHealth;
        }
        AnalyticsService.Track(AnalyticsEvent.MagicOffer, payload);
    }

    /// <summary>奖励选择（reward_choice）：金币 / 道具 / 箭头。</summary>
    private void EmitRewardChoice(string choice, int index, int amount)
    {
        if (!UseProductionAnalytics)
            return;
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.Choice] = choice;
        if (index >= 0)
            payload[AnalyticsProperty.ChoiceIndex] = index;
        if (amount > 0)
            payload[AnalyticsProperty.RewardAmount] = amount;
        AnalyticsService.Track(AnalyticsEvent.RewardChoice, payload);
    }

    /// <summary>跳过奖励直接进商店（reward_skip）；事件道具奖励没有“跳过”语义，不算。</summary>
    private void EmitRewardSkip()
    {
        if (!UseProductionAnalytics || magicOnlyMode)
            return;

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        if (currentChoices != null)
        {
            if (currentChoices.Magic != null)
                payload[AnalyticsProperty.OfferMagicIds] = currentChoices.Magic.id;
            if (currentChoices.GoldAmount > 0)
                payload[AnalyticsProperty.GoldChoiceAmount] = currentChoices.GoldAmount;
        }
        AnalyticsService.Track(AnalyticsEvent.RewardSkip, payload);
    }

    private void SetTitle(string text)
    {
        TMP_Text title = UIManager.FindChildComponent<TMP_Text>(transform, "Title");
        if (title != null)
            title.text = text;
    }

    public void ShowMagicOnly(Action completed)
    {
        if (owner == null)
            return;

        // Reopening the same in-flight reward keeps its candidates. New effects call ShowSession explicitly.
        IChoiceSession session = boundSession != null && !boundSession.IsComplete && boundSession.PendingChoice?.Kind == ChoiceKind.MagicReward
            ? boundSession : RewardSession.MagicOnly(owner.PlayerState, owner.GetRewardMagicChoices(3), owner.RewardMagicSlotCapacity);
        ShowSession(session, completed);
    }

    public void ShowSession(IChoiceSession session, Action completed)
    {
        if (claimInProgress) return;
        if (owner == null || session?.PendingChoice == null || session.PendingChoice.Kind != ChoiceKind.MagicReward)
            return;
        boundSession = session;
        magicOnlyMode = true;
        magicOnlyCompleted = completed;
        magicClaimed = false;
        settlementClaimed = false;
        claimInProgress = false;
        currentChoices = null;
        currentMagicChoices = new List<MagicData>();
        foreach (ChoiceCandidate candidate in session.PendingChoice.Candidates)
            if (candidate.MagicData != null) currentMagicChoices.Add(candidate.MagicData);
        EmitMagicOffer(currentMagicChoices, "event");
        selectedMagicView = null;
        hoveredMagicView = null;
        owner.SelectPendingRewardMagic(null);
        gameObject.SetActive(true);
        SetTitle(LocalizationSystem.GetText("ui.reward_panel.magic_only.title", "道具奖励"));
        CacheReferences();
        ClearChoiceHover(false);
        HideMagicChoices();
        HideArrowChoiceCard();
        SetChoiceAreaVisible(false);
        RefreshMagicOnlyOption();
        ScheduleMagicChoicePrewarm();
    }

    public void Hide()
    {
        StopMagicChoicePrewarm();
        owner?.SelectPendingRewardMagic(null);
        ClearChoiceHover(false);
        HideMagicChoices();
        HideArrowChoiceCard();
        SetChoiceAreaVisible(false);
        currentChoices = null;
        gameObject.SetActive(false);
    }

    public RectTransform SelectedMagicRect => selectedMagicView != null ? selectedMagicView.transform as RectTransform : null;

    public void UndoMagicRewardClaim()
    {
        if (!magicClaimed)
            return;

        magicClaimed = false;
        selectedMagicView = null;
        hoveredMagicView = null;
        owner?.SelectPendingRewardMagic(null);
        HideMagicChoices();
        RefreshMagicOnlyOption();
    }

    public void CompleteMagicRewardSelection()
    {
        if (magicOnlyMode)
        {
            magicClaimed = true;
            owner?.SelectPendingRewardMagic(null);
            HideMagicChoices();
            CompleteMagicOnlyReward();
            return;
        }

        // 结算：道具奖励装备完成后直接结束结算并进入商店。
        settlementClaimed = true;
        claimInProgress = false;
        CloseSettlementAndFinish();
    }

    private ChoiceResult SubmitRewardCandidate(Predicate<ChoiceCandidate> predicate)
    {
        PendingChoice choice = boundSession?.PendingChoice;
        if (choice == null) return new ChoiceResult(ChoiceFailure.NoPendingChoice);
        foreach (ChoiceCandidate candidate in choice.Candidates)
            if (predicate(candidate)) return boundSession.SubmitChoice(new ChoiceSubmission(choice.Id, candidate.Id));
        return new ChoiceResult(ChoiceFailure.UnknownCandidate);
    }

    private void CancelMagicOnlyReward()
    {
        if (claimInProgress || boundSession?.PendingChoice == null) return;
        ChoiceResult result = boundSession.SubmitChoice(ChoiceSubmission.CancelChoice(boundSession.PendingChoice.Id));
        if (result.Accepted) CompleteMagicOnlyReward();
    }

    private void CompleteMagicOnlyReward()
    {
        Action completed = magicOnlyCompleted;
        magicOnlyMode = false;
        magicOnlyCompleted = null;
        owner?.SelectPendingRewardMagic(null);
        HideMagicChoices();
        gameObject.SetActive(false);
        completed?.Invoke();
    }
    private void RefreshChoiceSlots()
    {
        bool settlement = !magicOnlyMode && currentChoices != null;
        SetChoiceAreaVisible(settlement);
        if (!settlement)
            return;

        EnsureChoiceSlots();
        bool interactive = !claimInProgress && !settlementClaimed;
        BindGoldChoice(interactive);
        BindItemChoice(interactive);
        BindArrowChoice(interactive);
        BindEndButton();
    }

    private void SetChoiceAreaVisible(bool visible)
    {
        // 结算槽位面板是场景节点，但 choiceArea 过去只在 EnsureChoiceSlots()（结算路径）里解析；
        // 没打过战斗结算就进事件时 field 还是 null，隐藏会变成空操作，结算三选一整个盖在“获得道具”按钮上。
        if (choiceArea == null)
            choiceArea = transform.Find("ChoiceArea") as RectTransform;
        if (choiceArea != null)
            choiceArea.gameObject.SetActive(visible);
        // 结算三选一与事件“获得道具”入口互斥：结算时藏定位区，事件时藏三选一。
        if (optionArea != null)
            optionArea.gameObject.SetActive(!visible);
        if (!visible)
        {
            HideArrowChoiceCard();
            ClearChoiceHover(false);
        }
    }

    private void BindEndButton()
    {
        if (endButton == null)
            return;

        endButton.onClick.RemoveAllListeners();
        if (magicOnlyMode)
            endButton.onClick.AddListener(CancelMagicOnlyReward);
        else
            endButton.onClick.AddListener(OnLeaveClicked);
        endButton.interactable = !claimInProgress;
        // 按钮文案已由美术统一改为图标（X）：不再在运行时写文字，仅保留点击行为。
    }

    private void OnLeaveClicked()
    {
        if (owner.GetUIManager().TutorialManager?.CurrentStep == TutorialStep.RewardClaim) return;
        if (claimInProgress)
            return;

        // 可以跳过：未领奖（或选了道具但未装备）时直接放弃本次奖励并进入商店。
        ChoiceResult result = boundSession?.SubmitChoice(ChoiceSubmission.CancelChoice(boundSession.PendingChoice?.Id));
        if (result == null || !result.Accepted)
            return;
        owner?.SelectPendingRewardMagic(null);
        EmitRewardSkip();
        settlementClaimed = true;
        claimInProgress = false;
        CloseSettlementAndFinish();
    }

    private void CloseSettlementAndFinish()
    {
        ClearChoiceHover(false);
        HideMagicChoices();
        HideArrowChoiceCard();
        SetChoiceAreaVisible(false);
        currentChoices = null;
        gameObject.SetActive(false);
        owner?.FinishReward();
    }

    private void BindGoldChoice(bool interactive)
    {
        if (goldChoiceSlot == null)
            return;

        bool visible = currentChoices.GoldAmount > 0 && !settlementClaimed;
        goldChoiceSlot.gameObject.SetActive(visible);
        if (!visible)
            return;

        EnsureGoldCoinIcon(goldChoiceSlot);
        if (goldChoiceLabel == null)
            goldChoiceLabel = ResolveOrCreateSlotText(goldChoiceSlot, "AmountText", new Vector2(0f, -44f), 22);
        if (goldChoiceLabel != null)
            goldChoiceLabel.text = string.Format(LocalizationSystem.GetText("ui.reward_panel.choice.gold", "金币x{0}"), currentChoices.GoldAmount);

        BindSlotButton(goldChoiceSlot, ClaimGoldChoice, interactive);
        EnsureSlotHover(goldChoiceSlot, null);
    }

    private void BindItemChoice(bool interactive)
    {
        if (itemChoiceSlot == null)
            return;

        MagicData data = currentChoices.Magic;
        bool visible = data != null && !settlementClaimed;
        itemChoiceSlot.gameObject.SetActive(visible);
        if (!visible)
            return;

        EnsureChoiceSlots();
        if (itemChoiceCard != null)
        {
            itemChoiceCard.gameObject.SetActive(true);
            itemChoicePreview = MagicFactory.Create(data);
            itemChoiceCard.Bind(itemChoicePreview);
            RectTransform cardRect = itemChoiceCard.transform as RectTransform;
            // 卡面自带一层 Hover 线框（RewardItemCard 复制自道具栏槽位壳，由 MagicItemView 绑定）。
            // 结算槽位已由 HoverFrame 提供悬停线框，两层同时点亮会让线数变成金币 / 箭头选项的两倍。
            SuppressCardHoverFrame(cardRect);
            // 奖励选项卡（RewardItemCard.prefab）自带 Button：点击由卡面自己承担，
            // 不再关掉卡面射线改让槽位 Button 代收（那样卡面按钮永远不会响）。
            EnsureCardHover(cardRect);
            BindCardButton(cardRect, SelectItemChoice, interactive);
        }
        else
        {
            TMP_Text label = ResolveOrCreateSlotText(itemChoiceSlot, "NameText", Vector2.zero, 20);
            if (label != null)
                label.text = LocalizationSystem.GetText(data.nameKey, data.id);
        }

        // 槽位自身的 Image + Button 是美术在场景里给的，继续作为槽位边缘的兵底点击。
        BindSlotButton(itemChoiceSlot, SelectItemChoice, interactive);
    }

    /// <summary>
    /// 绑定奖励选项卡自带的 Button（烘焙在 RewardItemCard.prefab 上，不在运行期补）。
    /// 卡面本身就是“必然可点的选项”，所以结算与事件道具奖励都走同一个按钮。
    /// </summary>
    private static void BindCardButton(RectTransform card, UnityEngine.Events.UnityAction action, bool interactive)
    {
        if (card == null)
            return;

        Button button = card.GetComponent<Button>();
        if (button == null)
            return;

        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(action);
        button.interactable = interactive;
    }

    /// <summary>
    /// 卡面悬停：详情交给卡面自己的 UnifiedDetailTriggerUI（MagicItemView 已注入内容与锚点），
    /// 本面板只接管“外框 + 轻微放大”，且线框挂在卡面上，不打开卡面射线时才能收到 Hover。
    /// </summary>
    private void EnsureCardHover(RectTransform card)
    {
        if (card == null)
            return;

        SpringLineHighlightUI frame = EnsureSlotHoverFrame(card);
        UnifiedDetailTriggerUI trigger = card.GetComponent<UnifiedDetailTriggerUI>();
        if (trigger == null)
            trigger = card.gameObject.AddComponent<UnifiedDetailTriggerUI>();
        trigger.SetHoverActions(hovering => SetChoiceHoverVisual(card, frame, hovering));
    }

    private void BindArrowChoice(bool interactive)
    {
        if (arrowChoiceSlot == null)
            return;

        RewardArrowOption option = currentChoices.Arrow;
        bool visible = option != null && option.material != MaterialEnum.None && !settlementClaimed;
        arrowChoiceSlot.gameObject.SetActive(visible);
        if (!visible)
        {
            HideArrowChoiceCard();
            return;
        }

        if (arrowChoiceCard == null)
        {
            RectTransform content = ResolveOrCreateSlotContent(arrowChoiceSlot);
            MaterialModel preview;
            arrowChoiceCard = CreateSlotArrowCard(content, option, out preview);
            arrowChoicePreview = preview;
        }
        // 与道具选项同样处理：箭头卡自带的 Hover 框不参与悬停，槽位悬停反馈统一走 HoverFrame。
        SuppressCardHoverFrame(arrowChoiceCard);

        BindSlotButton(arrowChoiceSlot, ClaimArrowChoice, interactive);
        BindArrowChoiceLabel(option);
        if (arrowChoicePreview != null)
            EnsureSlotHover(arrowChoiceSlot, UnifiedDetailContentBuilder.Build(arrowChoicePreview));
    }

    /// <summary>箭头槽下方的名称文案（含附魔名），与金币槽的 AmountText 同位置同字号。</summary>
    private void BindArrowChoiceLabel(RewardArrowOption option)
    {
        if (arrowChoiceSlot == null)
            return;

        if (arrowChoiceLabel == null)
            arrowChoiceLabel = ResolveOrCreateSlotText(arrowChoiceSlot, "ArrowNameText", new Vector2(0f, -44f), 22);
        if (arrowChoiceLabel != null)
            arrowChoiceLabel.text = GetArrowOptionLabel(option);
    }

    private static void BindSlotButton(RectTransform slot, UnityEngine.Events.UnityAction action, bool interactive)
    {
        if (slot == null)
            return;

        Button button = slot.GetComponent<Button>();
        if (button == null)
            return;

        button.onClick.RemoveAllListeners();
        button.onClick.AddListener(action);
        button.interactable = interactive;
    }

    private void ClaimGoldChoice()
    {
        if (owner.GetUIManager().TutorialManager?.CurrentStep == TutorialStep.RewardClaim) return;
        if (claimInProgress || settlementClaimed || currentChoices == null || currentChoices.GoldAmount <= 0)
            return;

        StartCoroutine(ClaimGoldChoiceRoutine());
    }

    private IEnumerator ClaimGoldChoiceRoutine()
    {
        ChoiceResult receipt = SubmitRewardCandidate(candidate => candidate.Amount > 0);
        if (!receipt.Accepted) yield break;
        claimInProgress = true;
        RefreshChoiceSlots();
        yield return owner.PresentCommittedChoiceResult(receipt, goldChoiceSlot);
        EmitRewardChoice("gold", -1, currentChoices.GoldAmount);
        settlementClaimed = true;
        claimInProgress = false;
        CloseSettlementAndFinish();
    }

    private void SelectItemChoice()
    {
        if (claimInProgress || settlementClaimed || currentChoices == null || currentChoices.Magic == null)
            return;

        // 道具栏已满：替换机制已移除，点击道具选项不给任何反馈（玩家可先卖出道具腾出空位），
        // 也不能进入 claimInProgress 状态，否则其它选项与关闭按钮会一起失效。
        if (owner == null || owner.GetFreeMagicSlotIndex() < 0)
            return;

        ChoiceResult receipt = SubmitRewardCandidate(candidate => candidate.MagicData == currentChoices.Magic);
        if (!receipt.Accepted) return;
        claimInProgress = true;
        RefreshChoiceSlots();
        StartCoroutine(ClaimItemChoiceRoutine(currentChoices.Magic, receipt));
    }

    /// <summary>结算道具选项：从选项卡飞入道具栏空槽，落地时 <see cref="HandSystemUI.SetRewardMagicAtSlot"/> 会回调完成领奖。</summary>
    private IEnumerator ClaimItemChoiceRoutine(MagicData data, ChoiceResult receipt)
    {
        if (UseProductionAnalytics)
            RunAnalyticsLedger.SetAcquireContext("reward_choice", 0, data != null ? data.id : string.Empty, 0);
        EmitRewardChoice("magic", 0, 0);
        RectTransform sourceRect = itemChoiceCard != null ? itemChoiceCard.transform as RectTransform : itemChoiceSlot;
        yield return owner.PresentCommittedChoiceResult(receipt, sourceRect);
        CompleteMagicRewardSelection();
    }

    private void ClaimArrowChoice()
    {
        if (owner.GetUIManager().TutorialManager?.CurrentStep == TutorialStep.RewardClaim) return;
        if (claimInProgress || settlementClaimed || currentChoices == null || currentChoices.Arrow == null)
            return;

        StartCoroutine(ClaimArrowChoiceRoutine());
    }

    private IEnumerator ClaimArrowChoiceRoutine()
    {
        ChoiceResult receipt = SubmitRewardCandidate(candidate => candidate.Arrow != null);
        if (!receipt.Accepted) yield break;
        RectTransform sourceRect = arrowChoiceCard != null ? arrowChoiceCard : arrowChoiceSlot;
        claimInProgress = true;
        RefreshChoiceSlots();
        yield return owner.PresentCommittedChoiceResult(receipt, sourceRect);
        EmitRewardChoice("arrow", -1, 0);
        settlementClaimed = true;
        claimInProgress = false;
        CloseSettlementAndFinish();
    }

    private void EnsureChoiceSlots()
    {
        EnsureOptionArea();
        if (choiceArea == null)
        {
            Transform existing = transform.Find("ChoiceArea");
            choiceArea = existing as RectTransform;
        }
        if (choiceArea == null)
            choiceArea = CreateChoiceArea(transform);

        if (goldChoiceSlot == null)
            goldChoiceSlot = ResolveOrCreateChoiceSlot("ChoiceGold");
        if (itemChoiceSlot == null)
            itemChoiceSlot = ResolveOrCreateChoiceSlot("ChoiceItem");
        if (arrowChoiceSlot == null)
            arrowChoiceSlot = ResolveOrCreateChoiceSlot("ChoiceArrow");
        if (itemChoiceCard == null)
            itemChoiceCard = ResolveOrCreateItemCard();

        LayoutChoiceSlots();
    }

    private void LayoutChoiceSlots()
    {
        RectTransform[] slots = { goldChoiceSlot, itemChoiceSlot, arrowChoiceSlot };
        float spacing = Mathf.Max(1f, choiceSlotSpacing);
        Vector2 size = new Vector2(Mathf.Max(1f, choiceSlotSize.x), Mathf.Max(1f, choiceSlotSize.y));
        for (int i = 0; i < slots.Length; i++)
        {
            RectTransform slot = slots[i];
            if (slot == null)
                continue;

            slot.anchorMin = new Vector2(0.5f, 0.5f);
            slot.anchorMax = new Vector2(0.5f, 0.5f);
            slot.pivot = new Vector2(0.5f, 0.5f);
            slot.anchoredPosition = new Vector2((i - 1) * spacing, 0f);
            slot.sizeDelta = size;
        }
    }

    private RectTransform EnsureOptionArea()
    {
        if (optionArea == null)
            optionArea = transform.Find("OptionArea") as RectTransform;
        return optionArea;
    }

    private static RectTransform CreateChoiceArea(Transform parent)
    {
        RectTransform area = new GameObject("ChoiceArea", typeof(RectTransform)).GetComponent<RectTransform>();
        area.SetParent(parent, false);
        area.anchorMin = new Vector2(0.5f, 0.5f);
        area.anchorMax = new Vector2(0.5f, 0.5f);
        area.pivot = new Vector2(0.5f, 0.5f);
        area.anchoredPosition = new Vector2(0f, -20f);
        area.sizeDelta = new Vector2(660f, 150f);
        area.localScale = Vector3.one;
        return area;
    }

    private RectTransform ResolveOrCreateChoiceSlot(string name)
    {
        Transform parent = choiceArea != null ? choiceArea : transform;
        Transform existing = parent.Find(name);
        if (existing == null)
            existing = transform.Find(name);
        if (existing != null)
        {
            EnsureSlotButton(existing as RectTransform);
            return existing as RectTransform;
        }

        // 未改造过的场景：优先拷贝现行槽位（RewardOption0）保留美术样式，否则退回纯色 Image。
        RectTransform styled = CreateChoiceSlotFromTemplate(parent, name);
        if (styled != null)
        {
            EnsureSlotButton(styled);
            return styled;
        }

        Image image = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        // 奖励槽不需要背景：只保留可点击区域（悬停反馈由 SpringLineHighlight 框提供）。
        image.color = new Color(0f, 0f, 0f, 0f);
        image.raycastTarget = true;
        RectTransform rect = image.rectTransform;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = choiceSlotSize;
        rect.localScale = Vector3.one;
        return rect;
    }

    private RectTransform CreateChoiceSlotFromTemplate(Transform parent, string name)
    {
        Transform optionRoot = transform.Find("OptionArea");
        if (optionRoot == null || optionRoot.childCount == 0)
            return null;

        RectTransform template = optionRoot.GetChild(0) as RectTransform;
        if (template == null || template.GetComponent<Image>() == null)
            return null;

        RectTransform slot = Instantiate(template, parent);
        slot.name = name;
        slot.gameObject.SetActive(true);
        slot.localScale = Vector3.one;

        RewardOptionView staleView = slot.GetComponent<RewardOptionView>();
        if (staleView != null)
            Destroy(staleView);

        Image slotImage = slot.GetComponent<Image>();
        if (slotImage != null)
        {
            slotImage.color = new Color(0f, 0f, 0f, 0f);
            slotImage.raycastTarget = true;
        }

        // 模板自带的按钮文字是旧选项文案，清空并改名为金币槽可复用的 AmountText。
        Transform staleText = slot.Find("Text");
        if (staleText != null && staleText.GetComponent<TMP_Text>() != null)
        {
            staleText.name = "AmountText";
            TMP_Text staleLabel = staleText.GetComponent<TMP_Text>();
            if (staleLabel != null)
                staleLabel.text = string.Empty;
        }
        return slot;
    }

    private static void EnsureSlotButton(RectTransform slot)
    {
        if (slot == null || slot.GetComponent<Button>() != null)
            return;

        Image image = slot.GetComponent<Image>();
        if (image != null)
            image.raycastTarget = true;
        slot.gameObject.AddComponent<Button>();
    }

    private static RectTransform ResolveOrCreateSlotContent(RectTransform slot)
    {
        if (slot == null)
            return null;

        Transform existing = slot.Find("Content");
        if (existing != null)
            return existing as RectTransform;

        RectTransform content = new GameObject("Content", typeof(RectTransform)).GetComponent<RectTransform>();
        content.SetParent(slot, false);
        content.anchorMin = new Vector2(0.5f, 0.5f);
        content.anchorMax = new Vector2(0.5f, 0.5f);
        content.pivot = new Vector2(0.5f, 0.5f);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = new Vector2(196f, 130f);
        content.localScale = Vector3.one;
        return content;
    }

    private TMP_Text ResolveOrCreateSlotText(RectTransform slot, string name, Vector2 anchoredPosition, int fontSize)
    {
        if (slot == null)
            return null;

        TMP_Text existing = UIManager.FindChildComponent<TMP_Text>(slot, name);
        if (existing != null)
            return existing;

        return CreatePanelText(slot, name, string.Empty, fontSize, FontStyles.Bold, anchoredPosition, new Vector2(184f, 36f));
    }

    private void EnsureGoldCoinIcon(RectTransform slot)
    {
        if (slot == null || slot.Find("CoinIcon") != null)
            return;

        Sprite sprite = string.IsNullOrEmpty(goldCoinSpritePath) ? null : Resources.Load<Sprite>(goldCoinSpritePath);
        if (sprite == null)
            return;

        Image icon = new GameObject("CoinIcon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>();
        icon.transform.SetParent(slot, false);
        icon.sprite = sprite;
        icon.raycastTarget = false;
        RectTransform rect = icon.rectTransform;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(0f, 30f);
        rect.sizeDelta = new Vector2(54f, 54f);
        rect.localScale = Vector3.one;
    }

    private MagicItemView ResolveOrCreateItemCard()
    {
        if (itemChoiceSlot == null)
            return null;

        RectTransform content = ResolveOrCreateSlotContent(itemChoiceSlot);
        if (content == null)
            return null;

        MagicItemView existing = content.GetComponentInChildren<MagicItemView>(true);
        if (existing != null)
            return existing;

        // 优先用结算专用的奖励卡预制体（版式与道具栏槽位不同）；未绑定才回退克隆事件三选一卡面。
        if (rewardItemCardPrefab != null)
        {
            RectTransform card = Instantiate(rewardItemCardPrefab, content);
            card.name = "ItemCard";
            card.gameObject.SetActive(true);
            card.anchorMin = new Vector2(0.5f, 0.5f);
            card.anchorMax = new Vector2(0.5f, 0.5f);
            card.pivot = new Vector2(0.5f, 0.5f);
            card.anchoredPosition = Vector2.zero;
            card.localScale = Vector3.one;
            return card.GetComponent<MagicItemView>();
        }

        MagicItemView template = rewardMagicViews.Count > 0 ? rewardMagicViews[0] : null;
        if (template == null)
            return null;

        MagicItemView clone = Instantiate(template, content);
        clone.name = "ItemCard";
        clone.gameObject.SetActive(true);
        RectTransform rect = clone.transform as RectTransform;
        if (rect != null)
        {
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = GetMagicChoiceCellSize();
            rect.localScale = Vector3.one;
        }
        return clone;
    }
    private void ShowMagicChoices()
    {
        if (magicClaimed)
            return;

        StopMagicChoicePrewarm();
        EnsureMagicChoicePanel();
        magicChoicePanel.gameObject.SetActive(true);
        magicChoicePanel.SetAsLastSibling();

        List<MagicData> choices = currentMagicChoices;
        int visibleChoiceCount = Mathf.Min(choices.Count, rewardMagicViews.Count);
        Vector2 cellSize = GetMagicChoiceCellSize();
        float spacing = GetMagicChoiceSpacing();
        float startX = visibleChoiceCount > 1 ? -spacing * (visibleChoiceCount - 1) * 0.5f : 0f;
        for (int i = 0; i < rewardMagicViews.Count; i++)
        {
            MagicItemView view = rewardMagicViews[i];
            if (view == null)
                continue;

            bool visible = i < visibleChoiceCount;
            view.gameObject.SetActive(visible);
            if (!visible)
                continue;

            RectTransform rect = (RectTransform)view.transform;
            rect.SetParent(magicChoiceContent, false);
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(startX + spacing * i, 0f);
            ApplyMagicChoiceCellSize(rect, cellSize);
            rect.localScale = GetRewardMagicTargetScale(view);
            UIManager.RemoveJuicyMotion(view.transform);

            MagicData data = choices[i];
            if (!magicChoicesPrebound)
                view.Bind(MagicFactory.Create(data));
            // 奖励选项卡（RewardItemCard.prefab）自带 Button，这里只负责绑行为。
            BindCardButton(rect, () => SelectMagicReward(data, view), true);
            ConfigureMagicChoiceHover(view);
            view.gameObject.SetActive(true);
            SetRewardMagicHighlightVisible(view, view == selectedMagicView || view == hoveredMagicView);
        }
    }

    private void ScheduleMagicChoicePrewarm()
    {
        StopMagicChoicePrewarm();
        magicChoicesPrebound = false;
        magicChoicePrewarmRoutine = StartCoroutine(PrewarmMagicChoicesRoutine());
    }

    private void StopMagicChoicePrewarm()
    {
        if (magicChoicePrewarmRoutine != null)
        {
            StopCoroutine(magicChoicePrewarmRoutine);
            magicChoicePrewarmRoutine = null;
        }
    }

    private IEnumerator PrewarmMagicChoicesRoutine()
    {
        yield return null;
        if (!gameObject.activeInHierarchy || magicClaimed)
        {
            magicChoicePrewarmRoutine = null;
            yield break;
        }

        EnsureMagicChoicePanel();
        List<MagicData> choices = currentMagicChoices;
        int choiceCount = Mathf.Min(choices.Count, rewardMagicViews.Count);
        for (int i = 0; i < choiceCount; i++)
        {
            MagicItemView view = rewardMagicViews[i];
            if (view != null)
                view.Bind(MagicFactory.Create(choices[i]));
        }
        magicChoicesPrebound = true;
        HideMagicChoices();
        magicChoicePrewarmRoutine = null;
    }

    private void SelectMagicReward(MagicData data, MagicItemView view)
    {
        if (magicClaimed || claimInProgress)
            return;

        // 道具栏已满：替换机制已移除，点击道具选项不给任何反馈。
        if (owner == null || owner.GetFreeMagicSlotIndex() < 0)
            return;

        // 点中的选项卡就是飞入起点（hideSource 会在飞行期间把它隐藏）；飞行期间禁掉再次点击与关闭。
        ChoiceResult receipt = SubmitRewardCandidate(candidate => candidate.MagicData == data);
        if (!receipt.Accepted) return;
        selectedMagicView = view;
        claimInProgress = true;
        BindEndButton();
        StartCoroutine(ClaimMagicOnlyRewardRoutine(data, view, receipt));
    }

    /// <summary>事件道具奖励：从点中的选项卡飞入空槽，落地后入槽并结束本次奖励。</summary>
    private IEnumerator ClaimMagicOnlyRewardRoutine(MagicData data, MagicItemView view, ChoiceResult receipt)
    {
        RectTransform sourceRect = view != null ? view.transform as RectTransform : null;
        if (UseProductionAnalytics)
            RunAnalyticsLedger.SetAcquireContext("event", 0, AnalyticsService.JoinList(RunAnalyticsLedger.MagicIdList(currentMagicChoices)), RunAnalyticsLedger.IndexOfMagic(currentMagicChoices, data));
        yield return owner.PresentCommittedChoiceResult(receipt, sourceRect);
        claimInProgress = false;
        CompleteMagicRewardSelection();
    }

    private void RefreshSelectedMagicVisuals()
    {
        selectedMagicTween?.Kill(false);
        for (int i = 0; i < rewardMagicViews.Count; i++)
        {
            MagicItemView rewardView = rewardMagicViews[i];
            if (rewardView == null)
                continue;

            Transform rewardTransform = rewardView.transform;
            rewardTransform.DOKill(false);
            SetRewardMagicHighlightVisible(rewardView, rewardView == selectedMagicView || rewardView == hoveredMagicView);
            Tween tween = rewardTransform.DOScale(GetRewardMagicTargetScale(rewardView), 0.16f).SetEase(Ease.OutBack).SetTarget(this);
            if (rewardView == selectedMagicView)
                selectedMagicTween = tween;
        }
    }

    private void OnRewardMagicHoverChanged(MagicItemView view, bool hovering)
    {
        if (hovering)
            hoveredMagicView = view;
        else if (hoveredMagicView == view)
            hoveredMagicView = null;

        RefreshSelectedMagicVisuals();
    }

    private Vector3 GetRewardMagicTargetScale(MagicItemView view)
    {
        float scale = view == selectedMagicView ? SelectedMagicScale : 1f;
        if (view == hoveredMagicView)
            scale += HoverMagicScaleBonus;
        return Vector3.one * scale;
    }

    private void SetRewardMagicHighlightVisible(MagicItemView view, bool visible)
    {
        SpringLineHighlightUI highlight = FindRewardMagicHighlight(view);
        if (highlight == null)
            return;

        highlight.color = Color.white;
        highlight.gameObject.SetActive(visible);
    }

    /// <summary>
    /// 停用卡面自带的 Hover 线框（道具卡的 MagicItemView.hoverHighlight、箭头卡的 MaterialCardView.springHighlight）。
    /// 结算三个奖励槽的悬停反馈统一走 EnsureSlotHover 创建的 HoverFrame；
    /// 否则卡面框会与槽位框同时点亮（线数翻倍），而它的场景值还是 12fps、与道具栏的 3fps 不一致。
    /// </summary>
    private static void SuppressCardHoverFrame(RectTransform card)
    {
        if (card == null)
            return;

        SpringLineHighlightUI frame = null;
        SpringLineHighlightUI[] frames = card.GetComponentsInChildren<SpringLineHighlightUI>(true);
        for (int i = 0; i < frames.Length; i++)
        {
            // 只处理子级的 Hover 框：卡面根上的框是卡自己的底色框（沿用道具栏槽位壳的表现）。
            if (frames[i] != null && frames[i].transform != card)
            {
                frame = frames[i];
                break;
            }
        }
        if (frame == null)
            return;

        HoverHighlightTargetRelayUI relay = card.GetComponent<HoverHighlightTargetRelayUI>();
        if (relay != null)
            relay.Unregister(frame.gameObject);

        // 除了隐藏还要停掉绘制：MagicItemView.Bind 每次都会重新把它注册回 Relay。
        frame.SetRenderingEnabled(false);
        frame.gameObject.SetActive(false);
    }

    private SpringLineHighlightUI FindRewardMagicHighlight(MagicItemView view)
    {
        if (view == null)
            return null;

        SpringLineHighlightUI[] highlights = view.GetComponentsInChildren<SpringLineHighlightUI>(true);
        for (int i = 0; i < highlights.Length; i++)
        {
            if (highlights[i] != null && highlights[i].transform != view.transform)
                return highlights[i];
        }
        return highlights.Length > 0 ? highlights[0] : null;
    }

    private void ConfigureMagicChoiceHover(MagicItemView view)
    {
        SpringLineHighlightUI highlight = FindRewardMagicHighlight(view);
        HoverHighlightTargetRelayUI relay = view != null ? view.GetComponent<HoverHighlightTargetRelayUI>() : null;
        if (relay != null && highlight != null)
            relay.Unregister(highlight.gameObject);

        EventTrigger trigger = view.GetComponent<EventTrigger>();
        if (trigger == null)
            trigger = view.gameObject.AddComponent<EventTrigger>();

        trigger.triggers.Clear();
        EventTrigger.Entry enter = new EventTrigger.Entry { eventID = EventTriggerType.PointerEnter };
        enter.callback.AddListener(_ => OnRewardMagicHoverChanged(view, true));
        trigger.triggers.Add(enter);

        EventTrigger.Entry exit = new EventTrigger.Entry { eventID = EventTriggerType.PointerExit };
        exit.callback.AddListener(_ => OnRewardMagicHoverChanged(view, false));
        trigger.triggers.Add(exit);
    }

    private void ReturnFromMagicChoices()
    {
        if (claimInProgress) return;
        HideMagicChoices();
        selectedMagicView = null;
        hoveredMagicView = null;
        owner.SelectPendingRewardMagic(null);
    }

    private void HideMagicChoices()
    {
        selectedMagicTween?.Kill(false);
        selectedMagicTween = null;
        hoveredMagicView = null;
        if (magicChoicePanel != null)
            magicChoicePanel.gameObject.SetActive(false);

        RectTransform rewardParent = (RectTransform)transform;
        for (int i = 0; i < rewardMagicViews.Count; i++)
        {
            if (rewardMagicViews[i] != null)
            {
                RectTransform rect = (RectTransform)rewardMagicViews[i].transform;
                rect.SetParent(rewardParent, false);
                rect.anchorMin = new Vector2(0.5f, 0.5f);
                rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(-160f + i * 160f, -18f);
                ApplyMagicChoiceCellSize(rect, GetMagicChoiceCellSize());
                rect.localScale = Vector3.one;
                SetRewardMagicHighlightVisible(rewardMagicViews[i], false);
                rewardMagicViews[i].gameObject.SetActive(false);
            }
        }
    }

    /// <summary>箭头奖励卡（结算面板上的“一个特定箭头”）。</summary>
    private RectTransform CreateSlotArrowCard(RectTransform parent, RewardArrowOption option, out MaterialModel preview)
    {
        preview = new MaterialModel("reward_choice_arrow", option.material);
        if (option.HasModifier)
        {
            MaterialModifierModel modifier = MaterialModifierFactory.Create(option.modifierData);
            if (modifier != null)
                preview.AddModifier(modifier);
        }

        RectTransform prefab = GetMaterialCardPrefab();
        if (prefab == null || parent == null)
        {
            TMP_Text fallback = CreatePanelText(parent != null ? parent : (RectTransform)transform, "NameText", GetArrowOptionLabel(option), 20, FontStyles.Bold, Vector2.zero, new Vector2(180f, 40f));
            fallback.raycastTarget = false;
            return null;
        }

        RectTransform card = Instantiate(prefab, parent);
        card.name = "ArrowCard";
        card.gameObject.SetActive(true);
        card.anchorMin = new Vector2(0.5f, 0.5f);
        card.anchorMax = new Vector2(0.5f, 0.5f);
        card.pivot = new Vector2(0.5f, 0.5f);
        card.anchoredPosition = Vector2.zero;
        card.sizeDelta = new Vector2(92f, 132f);
        card.localScale = Vector3.one;

        MaterialCardView cardView = card.GetComponent<MaterialCardView>();
        if (cardView != null)
        {
            cardView.Bind(preview);
            DisableChildRaycasts(card);
        }
        CenterCardVisual(card);
        return card;
    }

    /// <summary>材质卡面的美术内容不一定居中于卡片矩形（如箭头图标靠顶端），按实际子节点中心校正一次。</summary>
    private static void CenterCardVisual(RectTransform card)
    {
        if (card == null || card.childCount == 0)
            return;

        Vector3 cardCenter = card.TransformPoint(card.rect.center);
        float sum = 0f;
        int count = 0;
        for (int i = 0; i < card.childCount; i++)
        {
            RectTransform child = card.GetChild(i) as RectTransform;
            if (child == null || !child.gameObject.activeSelf || child.GetComponent<Graphic>() == null)
                continue;
            sum += child.TransformPoint(child.rect.center).y;
            count++;
        }
        if (count == 0)
            return;

        float scale = Mathf.Abs(card.lossyScale.y);
        if (scale < 0.0001f)
            scale = 1f;
        float deltaPixels = (sum / count - cardCenter.y) / scale;
        if (Mathf.Abs(deltaPixels) < 0.5f)
            return;

        card.anchoredPosition = new Vector2(card.anchoredPosition.x, card.anchoredPosition.y - deltaPixels);
    }

    private void HideArrowChoiceCard()
    {
        if (arrowChoiceCard != null)
        {
            Destroy(arrowChoiceCard.gameObject);
            arrowChoiceCard = null;
        }
        arrowChoicePreview = null;
    }

    private void EnsureSlotHover(RectTransform slot, UnifiedDetailContent? detail)
    {
        if (slot == null)
            return;

        SpringLineHighlightUI frame = EnsureSlotHoverFrame(slot);

        // 悬停的“外框 + 轻微放大”仍由本面板负责，详情面板交给 UnifiedDetailTriggerUI 统一弹/收。
        UnifiedDetailTriggerUI trigger = slot.GetComponent<UnifiedDetailTriggerUI>();
        if (trigger == null)
            trigger = slot.gameObject.AddComponent<UnifiedDetailTriggerUI>();
        trigger.SetAnchor(slot);
        trigger.SetContentProvider(() => detail.HasValue ? detail.Value : default);
        trigger.SetHoverActions(hovering => SetChoiceHoverVisual(slot, frame, hovering));
    }

    private static SpringLineHighlightUI EnsureSlotHoverFrame(RectTransform slot)
    {
        Transform existing = slot.Find("HoverFrame");
        if (existing != null)
            return existing.GetComponent<SpringLineHighlightUI>();

        GameObject frameObject = new GameObject("HoverFrame", typeof(RectTransform), typeof(CanvasRenderer), typeof(SpringLineHighlightUI));
        frameObject.transform.SetParent(slot, false);
        RectTransform frameRect = frameObject.GetComponent<RectTransform>();
        frameRect.anchorMin = Vector2.zero;
        frameRect.anchorMax = Vector2.one;
        frameRect.pivot = new Vector2(0.5f, 0.5f);
        frameRect.offsetMin = Vector2.zero;
        frameRect.offsetMax = Vector2.zero;

        SpringLineHighlightUI frame = frameObject.GetComponent<SpringLineHighlightUI>();
        frame.SetShape(SpringLineHighlightUI.HighlightShape.RoundedRect);
        frame.SetLineCount(2);
        frame.SetLineWidth(2.5f);
        frame.SetOutset(2.7f);
        // 步进帧率与道具栏（MagicSlot_PC 的槽位框 / Hover 框）一致，避免结算槽位比道具栏跳得更快。
        frame.SetAnimationFramesPerSecond(SpringLineHighlightUI.StandardSteppedFrameRate);
        frame.SetFillEnabled(false);
        frame.SetBindHoverTarget(false);
        frame.SetHideOnAwake(false);
        frame.color = Color.white;
        frame.raycastTarget = false;
        frameRect.SetAsLastSibling();
        frameObject.SetActive(false);
        return frame;
    }

    internal void SetChoiceHoverVisual(RectTransform slotRect, SpringLineHighlightUI hoverFrame, bool hovering)
    {
        if (slotRect == null)
            return;

        if (!hovering)
        {
            if (hoveredChoiceSlot == slotRect)
                ClearChoiceHover(true);
            return;
        }

        if (hoveredChoiceSlot == slotRect)
            return;

        ClearChoiceHover(true);
        hoveredChoiceSlot = slotRect;
        hoveredChoiceFrame = hoverFrame;
        if (hoverFrame != null)
            hoverFrame.gameObject.SetActive(true);

        slotRect.DOKill(false);
        slotRect.DOScale(Vector3.one * 1.05f, 0.16f).SetEase(Ease.OutBack);
    }

    private void ClearChoiceHover(bool animate)
    {
        RectTransform slotRect = hoveredChoiceSlot;
        SpringLineHighlightUI hoverFrame = hoveredChoiceFrame;
        hoveredChoiceSlot = null;
        hoveredChoiceFrame = null;
        if (hoverFrame != null)
            hoverFrame.gameObject.SetActive(false);
        if (slotRect == null)
            return;

        slotRect.DOKill(false);
        if (animate)
            slotRect.DOScale(Vector3.one, 0.12f).SetEase(Ease.OutQuad);
        else
            slotRect.localScale = Vector3.one;

        // 槽位详情由 UnifiedDetailTriggerUI 负责，面板刷新/收起时显式让它收一下。
        UnifiedDetailTriggerUI trigger = slotRect.GetComponent<UnifiedDetailTriggerUI>();
        if (trigger != null)
            trigger.HideDetailNow();
    }

    private RectTransform GetMaterialCardPrefab()
    {
        if (materialCardPrefab != null)
        {
            cachedMaterialCardPrefab = materialCardPrefab;
            return materialCardPrefab;
        }
        if (cachedMaterialCardPrefab != null)
            return cachedMaterialCardPrefab;

        PrefabReferenceLibrary library = GetComponentInParent<PrefabReferenceLibrary>();
        if (library != null)
            cachedMaterialCardPrefab = library.MaterialCardPrefab;
        return cachedMaterialCardPrefab;
    }

    private static string GetArrowOptionLabel(RewardArrowOption option)
    {
        if (option == null)
            return string.Empty;

        string label = LocalizationKeys.GetMaterialName(option.material);
        if (option.HasModifier && !string.IsNullOrEmpty(option.modifierData.nameKey))
            label = label + " · " + LocalizationSystem.GetText(option.modifierData.nameKey, option.modifierData.id);
        return label;
    }

    private static void DisableChildRaycasts(RectTransform root)
    {
        if (root == null)
            return;

        Graphic[] graphics = root.GetComponentsInChildren<Graphic>(true);
        for (int i = 0; i < graphics.Length; i++)
            graphics[i].raycastTarget = false;
    }
    private Vector2 GetMagicChoiceCellSize()
    {
        return new Vector2(Mathf.Max(1f, magicChoiceCellSize.x), Mathf.Max(1f, magicChoiceCellSize.y));
    }

    private float GetMagicChoiceSpacing()
    {
        return Mathf.Max(1f, magicChoiceSpacing);
    }

    private static void ApplyMagicChoiceCellSize(RectTransform rect, Vector2 size)
    {
        rect.sizeDelta = size;
        LayoutElement[] layoutElements = rect.GetComponents<LayoutElement>();
        for (int i = 0; i < layoutElements.Length; i++)
        {
            if (layoutElements[i] == null)
                continue;
            layoutElements[i].preferredWidth = size.x;
            layoutElements[i].preferredHeight = size.y;
        }
    }

    private void EnsureMagicChoicePanel()
    {
        if (magicChoicePanel != null)
        {
            CacheMagicChoicePanelReferences();
            return;
        }

        RectTransform existingPanel = transform.parent != null ? transform.parent.Find("RewardMagicChoicePanel") as RectTransform : null;
        if (existingPanel != null)
        {
            magicChoicePanel = existingPanel;
            CacheMagicChoicePanelReferences();
            return;
        }

        RectTransform sourceRect = (RectTransform)transform;
        Image panelImage = new GameObject("RewardMagicChoicePanel", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image)).GetComponent<Image>();
        magicChoicePanel = panelImage.rectTransform;
        magicChoicePanel.SetParent(transform.parent, false);
        magicChoicePanel.anchorMin = sourceRect.anchorMin;
        magicChoicePanel.anchorMax = sourceRect.anchorMax;
        magicChoicePanel.pivot = sourceRect.pivot;
        magicChoicePanel.anchoredPosition = sourceRect.anchoredPosition;
        magicChoicePanel.sizeDelta = sourceRect.sizeDelta;
        magicChoicePanel.localScale = Vector3.one;
        panelImage.color = new Color(0.02f, 0.02f, 0.04f, 1f);
        panelImage.raycastTarget = true;

        TMP_Text title = CreatePanelText(magicChoicePanel, "Title", LocalizationSystem.GetText("ui.reward_panel.magic_choice.title", "选择一个道具"), 26, FontStyles.Bold, new Vector2(0f, 112f), new Vector2(360f, 40f));
        title.color = new Color(1f, 0.9f, 0.55f, 1f);
        TMP_Text hint = CreatePanelText(magicChoicePanel, "Hint", LocalizationSystem.GetText("ui.reward_panel.magic_choice.hint", "选择后直接放入道具栏的空位；没有空位时需先卖出道具。"), 16, FontStyles.Normal, new Vector2(0f, 72f), new Vector2(620f, 30f));
        hint.color = new Color(0.82f, 0.84f, 0.9f, 1f);

        magicChoiceBackButton = CreatePanelButton(magicChoicePanel, "BackButton", LocalizationSystem.GetText("ui.common.back", "返回"), new Vector2(-360f, 112f), new Vector2(110f, 42f));
        BindMagicChoiceBackButton();

        magicChoiceContent = new GameObject("MagicChoices", typeof(RectTransform)).GetComponent<RectTransform>();
        magicChoiceContent.SetParent(magicChoicePanel, false);
        magicChoiceContent.anchorMin = new Vector2(0.5f, 0.5f);
        magicChoiceContent.anchorMax = new Vector2(0.5f, 0.5f);
        magicChoiceContent.pivot = new Vector2(0.5f, 0.5f);
        magicChoiceContent.anchoredPosition = new Vector2(0f, -24f);
        magicChoiceContent.sizeDelta = new Vector2(760f, 120f);
        CacheMagicChoicePanelReferences();

        for (int i = 0; i < rewardMagicViews.Count; i++)
        {
            if (rewardMagicViews[i] != null)
                rewardMagicViews[i].transform.SetParent(magicChoiceContent, false);
        }
    }

    private void CacheMagicChoicePanelReferences()
    {
        if (magicChoicePanel == null)
            return;

        TMP_Text title = UIManager.FindChildComponent<TMP_Text>(magicChoicePanel, "Title");
        if (title != null)
            title.text = LocalizationSystem.GetText("ui.reward_panel.magic_choice.title", "选择一个道具");
        TMP_Text hint = UIManager.FindChildComponent<TMP_Text>(magicChoicePanel, "Hint");
        if (hint != null)
            hint.text = LocalizationSystem.GetText("ui.reward_panel.magic_choice.hint", "选择后直接放入道具栏的空位；没有空位时需先卖出道具。");

        if (magicChoiceBackButton == null)
            magicChoiceBackButton = FindMagicChoiceBackButton();
        BindMagicChoiceBackButton();

        magicChoiceContent = UIManager.FindChildRect(magicChoicePanel, "MagicChoices");
        if (magicChoiceContent == null)
        {
            magicChoiceContent = new GameObject("MagicChoices", typeof(RectTransform)).GetComponent<RectTransform>();
            magicChoiceContent.SetParent(magicChoicePanel, false);
            magicChoiceContent.anchorMin = new Vector2(0.5f, 0.5f);
            magicChoiceContent.anchorMax = new Vector2(0.5f, 0.5f);
            magicChoiceContent.pivot = new Vector2(0.5f, 0.5f);
            magicChoiceContent.anchoredPosition = new Vector2(0f, -24f);
            magicChoiceContent.sizeDelta = new Vector2(760f, 120f);
        }
    }

    /// <summary>
    /// 未在 Inspector 绑定时才走名字查找。美术把返回按钮放到窗口底框下、且底框可能改名，
    /// 所以先找面板直接子物体，再按名字递归找，不依赖底框的具体名字。
    /// </summary>
    private Button FindMagicChoiceBackButton()
    {
        if (magicChoicePanel == null)
            return null;

        Transform direct = magicChoicePanel.Find("BackButton");
        if (direct != null)
        {
            Button directButton = direct.GetComponent<Button>();
            if (directButton != null)
                return directButton;
        }

        Button[] buttons = magicChoicePanel.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] != null && buttons[i].name == "BackButton")
                return buttons[i];
        }

        return null;
    }

    private void BindMagicChoiceBackButton()
    {
        if (magicChoiceBackButton == null)
            return;

        magicChoiceBackButton.onClick.RemoveAllListeners();
        magicChoiceBackButton.onClick.AddListener(ReturnFromMagicChoices);
        // 按钮文案已由美术统一改为图标（X）：不再在运行时写文字。
    }

    private TMP_Text CreatePanelText(RectTransform parent, string name, string text, int fontSize, FontStyles fontStyle, Vector2 anchoredPosition, Vector2 size)
    {
        TMP_Text label = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        label.transform.SetParent(parent, false);
        label.font = UIManager.GetDefaultTMPFont();
        label.fontSize = fontSize;
        label.fontStyle = fontStyle;
        label.alignment = TextAlignmentOptions.Center;
        label.text = text;
        label.raycastTarget = false;
        RectTransform rect = label.rectTransform;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;
        return label;
    }

    private Button CreatePanelButton(RectTransform parent, string name, string text, Vector2 anchoredPosition, Vector2 size)
    {
        Image image = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button), typeof(JuicyMotion)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.color = new Color(0.09f, 0.09f, 0.14f, 1f);
        RectTransform rect = image.rectTransform;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = anchoredPosition;
        rect.sizeDelta = size;

        TMP_Text label = CreatePanelText(rect, "Text", text, 18, FontStyles.Bold, Vector2.zero, size);
        label.color = Color.white;
        return image.GetComponent<Button>();
    }

    /// <summary>事件道具奖励（ShowMagicOnly）的单入口按钮：点击后进入三选一卡片面板。</summary>
    private void RefreshMagicOnlyOption()
    {
        if (!magicOnlyMode)
            return;

        EnsureOptionArea();
        if (optionArea != null)
            optionArea.gameObject.SetActive(true);
        EnsureMagicOnlyOptionView();
        HideOtherMagicOnlyOptions();
        if (magicOnlyOptionView == null)
            return;

        RectTransform optionRect = magicOnlyOptionView.transform as RectTransform;
        if (optionRect != null)
        {
            optionRect.anchorMin = new Vector2(0.5f, 0.5f);
            optionRect.anchorMax = new Vector2(0.5f, 0.5f);
            optionRect.pivot = new Vector2(0.5f, 0.5f);
            optionRect.anchoredPosition = Vector2.zero;
            optionRect.sizeDelta = new Vector2(170f, 54f);
        }

        if (!magicClaimed)
            magicOnlyOptionView.Bind(LocalizationSystem.GetText("ui.reward_panel.option.magic", "获得道具"), ShowMagicChoices);
        else
            magicOnlyOptionView.Hide();

        BindEndButton();
    }

    private void HideOtherMagicOnlyOptions()
    {
        if (optionArea == null || magicOnlyOptionView == null)
            return;

        Button[] buttons = optionArea.GetComponentsInChildren<Button>(true);
        for (int i = 0; i < buttons.Length; i++)
        {
            if (buttons[i] == null || buttons[i].gameObject == magicOnlyOptionView.gameObject)
                continue;
            buttons[i].gameObject.SetActive(false);
        }
    }

    private void EnsureMagicOnlyOptionView()
    {
        if (magicOnlyOptionView != null)
            return;

        Transform optionRoot = EnsureOptionArea();
        if (optionRoot == null)
            return;

        Button[] buttons = optionRoot.GetComponentsInChildren<Button>(true);
        System.Array.Sort(buttons, (Button a, Button b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));
        for (int i = 0; i < buttons.Length; i++)
        {
            RewardOptionView view = buttons[i].GetComponent<RewardOptionView>();
            if (view == null)
                view = buttons[i].gameObject.AddComponent<RewardOptionView>();
            magicOnlyOptionView = view;
            break;
        }

        if (magicOnlyOptionView == null)
            magicOnlyOptionView = CreateMagicOnlyOptionView(optionRoot as RectTransform);
    }

    private RewardOptionView CreateMagicOnlyOptionView(RectTransform parent)
    {
        Image image = new GameObject("MagicOnlyOption", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image), typeof(Button), typeof(RewardOptionView), typeof(JuicyMotion)).GetComponent<Image>();
        image.transform.SetParent(parent != null ? parent : transform, false);
        image.color = new Color(0.08f, 0.08f, 0.12f, 1f);
        RectTransform rect = image.rectTransform;
        rect.anchorMin = new Vector2(0.5f, 0.5f);
        rect.anchorMax = new Vector2(0.5f, 0.5f);
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(170f, 54f);

        TMP_Text text = CreatePanelText(rect, "Text", string.Empty, 18, FontStyles.Bold, Vector2.zero, new Vector2(170f, 54f));
        text.color = Color.white;
        return image.GetComponent<RewardOptionView>();
    }
    private void CacheReferences()
    {
        rewardMagicViews.Clear();
        MagicItemView[] views = GetComponentsInChildren<MagicItemView>(true);
        for (int i = 0; i < views.Length; i++)
        {
            // 结算道具槽里的卡面不属于事件三选一的候选。
            if (IsSettlementChoiceView(views[i]))
                continue;
            rewardMagicViews.Add(views[i]);
        }

        if (magicChoicePanel != null)
        {
            MagicItemView[] panelViews = magicChoicePanel.GetComponentsInChildren<MagicItemView>(true);
            for (int i = 0; i < panelViews.Length; i++)
            {
                if (!rewardMagicViews.Contains(panelViews[i]))
                    rewardMagicViews.Add(panelViews[i]);
            }
        }
        rewardMagicViews.Sort(CompareMagicRewardViewNames);

        if (endButton == null)
            endButton = UIManager.FindChildComponent<Button>(transform, "EndButton");
        if (magicOnlyOptionView == null)
            EnsureMagicOnlyOptionView();
    }

    private static bool IsSettlementChoiceView(MagicItemView view)
    {
        if (view == null)
            return false;

        Transform current = view.transform.parent;
        while (current != null)
        {
            if (current.name == "ChoiceArea")
                return true;
            current = current.parent;
        }
        return false;
    }

    private static int CompareMagicRewardViewNames(MagicItemView left, MagicItemView right)
    {
        return string.CompareOrdinal(left != null ? left.name : string.Empty, right != null ? right.name : string.Empty);
    }
}
