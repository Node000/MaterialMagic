using System;
using System.Collections.Generic;
using DG.Tweening;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "UnifiedDetailPopupUI")]
#endif
public class UnifiedDetailPopupUI : MonoBehaviour, IBeginDragHandler, IEndDragHandler, IScrollHandler, IPointerDownHandler
{
    [SerializeField] private UnifiedDetailPopupTheme theme;
    [SerializeField] private Image backgroundImage;
    [SerializeField] private Image borderImage;
    [SerializeField] private Graphic borderGraphic;
    [SerializeField] private Image iconImage;
    [SerializeField] private TMP_Text titleText;
    [SerializeField] private TMP_Text bodyText;
    [SerializeField] private CanvasGroup canvasGroup;
    [SerializeField] private RectTransform frameRoot;
    [SerializeField] private RectTransform iconRect;
    [SerializeField] private ScrollRect bodyScrollRect;
    [SerializeField] private RectTransform bodyViewport;
    [SerializeField] private RectTransform bodyContent;
    [SerializeField] private UnifiedDetailTextConfig textConfig;
    [SerializeField] private AddedDetailedUI addedDetailPrefab;
    [SerializeField] private RectTransform addedDetailRoot;
    [Tooltip("详情面板左下角的箭头序列小线框（道具内容时按施法序列刷新）。")]
    [SerializeField] private UnifiedDetailArrowSequenceUI arrowSequenceUI;
    [Tooltip("附魔图标预制体（Assets/Prefabs/UI/EnchantIcon.prefab）：附魔自身的详情（如悬停附魔选项）在面板左上角显示。")]
    [SerializeField] private EnchantIconUI enchantIconPrefab;
    [Tooltip("附魔图标容器（在 Scene 里摆位，容器尺寸 = 图标尺寸）；留空则不显示附魔图标。")]
    [SerializeField] private RectTransform enchantIconRoot;
    [SerializeField] private float autoScrollStartDelay = 1.2f;
    [SerializeField] private float autoScrollDuration = 3f;
    [SerializeField] private float autoScrollPause = 1.2f;
    [SerializeField] private float manualScrollResumeDelay = 2f;

    private Tween tween;
    private Tween autoScrollTween;
    private Tween hideDelayTween;
    private object currentAnchor;
    private object pendingHideAnchor;
    private bool pinned;
    private readonly List<AddedDetailedUI> addedDetailItems = new List<AddedDetailedUI>();
    private bool draggingBody;
    private float manualScrollResumeTime;
    private bool bodyCanScroll;
    private int pinnedFrame;
    private EnchantIconUI enchantIcon;
    private Vector3 iconBaseScale = Vector3.one;
    private Vector2 iconBaseAnchoredPosition;
    private bool iconBaseCached;
    private Color defaultAccentColor = Color.white;
    private bool defaultAccentColorCaptured;

    /// <summary>美术在场景里给面板设的边框强调色（首次刷新引用时记录，不会被之后内容写入的颜色污染）。</summary>
    public Color DefaultAccentColor
    {
        get
        {
            if (!defaultAccentColorCaptured)
                CacheReferences();
            return defaultAccentColor;
        }
    }

    /// <summary>当前是否处于“固定展开”状态（要玩家点面板外才收起）。</summary>
    public bool IsPinned => pinned;

    public void Initialize()
    {
        CacheReferences();
        ApplyThemeLayout();
        canvasGroup.alpha = 0f;
        canvasGroup.blocksRaycasts = false;
        canvasGroup.interactable = false;
        transform.localScale = GetHiddenScale();
        gameObject.SetActive(false);
    }

    public void Show(object anchor, UnifiedDetailContent content)
    {
        CancelScheduledHide();
        if (pinned)
        {
            currentAnchor = anchor;
            UpdateVisibleContent(content, true);
            return;
        }

        currentAnchor = anchor;
        if (IsPopupVisibleOrTransitioning())
            UpdateVisibleContent(content, false);
        else
            ShowInternal(content, false);
    }

    public void Pin(object anchor, UnifiedDetailContent content)
    {
        CancelScheduledHide();
        pinned = true;
        pinnedFrame = Time.frameCount;
        currentAnchor = anchor;
        if (IsPopupVisibleOrTransitioning() || IsPopupShowingAnimation())
            UpdateVisibleContent(content, true);
        else
            ShowInternal(content, true);
    }

    public void Unpin()
    {
        pinned = false;
        BeginHideAnimation(true);
    }

    public bool IsPinnedFor(object anchor)
    {
        return pinned && currentAnchor != null && ReferenceEquals(anchor, currentAnchor);
    }

    public bool ContainsScreenPoint(Vector2 screenPosition)
    {
        Camera eventCamera = GetEventCamera();
        RectTransform rectTransform = transform as RectTransform;
        if (rectTransform != null && RectTransformUtility.RectangleContainsScreenPoint(rectTransform, screenPosition, eventCamera))
            return true;

        for (int i = 0; i < addedDetailItems.Count; i++)
        {
            AddedDetailedUI item = addedDetailItems[i];
            RectTransform itemRect = item != null && item.gameObject.activeInHierarchy ? item.RectTransform : null;
            if (itemRect != null && RectTransformUtility.RectangleContainsScreenPoint(itemRect, screenPosition, eventCamera))
                return true;
        }
        return false;
    }

    public void Hide(object anchor)
    {
        if (pinned)
            return;
        if (anchor != null && currentAnchor != null && !ReferenceEquals(anchor, currentAnchor))
            return;
        if (!IsPopupVisibleOrTransitioning())
            return;

        ScheduleHide(anchor);
    }

    private void ScheduleHide(object anchor)
    {
        CancelScheduledHide();
        float delay = GetHoverExitHideDelay();
        if (delay <= 0f)
        {
            BeginHideAnimation(false);
            return;
        }

        pendingHideAnchor = anchor;
        hideDelayTween = DOVirtual.DelayedCall(delay, CompleteScheduledHide, true).SetTarget(this);
    }

    private void CompleteScheduledHide()
    {
        hideDelayTween = null;
        if (pinned)
            return;
        if (pendingHideAnchor != null && currentAnchor != null && !ReferenceEquals(pendingHideAnchor, currentAnchor))
        {
            pendingHideAnchor = null;
            return;
        }

        pendingHideAnchor = null;
        BeginHideAnimation(false);
    }

    private void CancelScheduledHide()
    {
        pendingHideAnchor = null;
        hideDelayTween?.Kill(false);
        hideDelayTween = null;
    }

    private void BeginHideAnimation(bool cancelScheduled)
    {
        if (cancelScheduled)
            CancelScheduledHide();
        currentAnchor = null;
        StopAutoScroll();
        tween?.Kill(false);
        Sequence sequence = DOTween.Sequence().SetTarget(this);
        sequence.Join(canvasGroup.DOFade(0f, GetFadeDuration()));
        sequence.Join(transform.DOScale(GetHiddenScale(), GetScaleDuration()).SetEase(GetHideEase()));
        sequence.OnComplete(() => gameObject.SetActive(false));
        tween = sequence;
    }

    public void HideImmediate()
    {
        currentAnchor = null;
        pinned = false;
        CancelScheduledHide();
        StopAutoScroll();
        tween?.Kill(false);
        CacheReferences();
        canvasGroup.alpha = 0f;
        transform.localScale = GetHiddenScale();
        gameObject.SetActive(false);
    }

    private bool IsPopupShowingAnimation()
    {
        return tween != null && tween.IsActive() && tween.IsPlaying() && canvasGroup != null && canvasGroup.alpha < 0.999f;
    }

    private bool IsPopupVisibleOrTransitioning()
    {
        return gameObject.activeSelf || (canvasGroup != null && canvasGroup.alpha > 0.001f);
    }

    private void ShowInternal(UnifiedDetailContent content, bool pinnedDisplay)
    {
        CancelScheduledHide();
        CacheReferences();
        ApplyThemeLayout();
        ApplyContent(content);
        gameObject.SetActive(true);
        PopupLayerUtility.ApplyTo((RectTransform)transform);
        transform.SetAsLastSibling();
        transform.localScale = GetHiddenScale();
        canvasGroup.alpha = 0f;
        canvasGroup.blocksRaycasts = pinnedDisplay;
        canvasGroup.interactable = pinnedDisplay;
        tween?.Kill(false);
        Sequence sequence = DOTween.Sequence().SetTarget(this);
        sequence.Join(canvasGroup.DOFade(1f, GetFadeDuration()));
        sequence.Join(transform.DOScale(Vector3.one, GetScaleDuration()).SetEase(GetShowEase()));
        sequence.OnComplete(RefreshBodyScroll);
        tween = sequence;
        RefreshBodyScroll();
    }

    private void UpdateVisibleContent(UnifiedDetailContent content, bool pinnedDisplay)
    {
        CancelScheduledHide();
        tween?.Kill(false);
        gameObject.SetActive(true);
        CacheReferences();
        ApplyThemeLayout();
        ApplyContent(content);
        PopupLayerUtility.ApplyTo((RectTransform)transform);
        transform.SetAsLastSibling();
        transform.localScale = Vector3.one;
        canvasGroup.alpha = 1f;
        canvasGroup.blocksRaycasts = pinnedDisplay;
        canvasGroup.interactable = pinnedDisplay;
        RefreshBodyScroll();
    }

    private void ApplyContent(UnifiedDetailContent content)
    {
        if (titleText != null)
            titleText.text = InlineIconTextFormatter.Format(content.Title);
        if (bodyText != null)
            bodyText.text = InlineIconTextFormatter.Format(content.Body);
        if (iconImage != null)
        {
            iconImage.sprite = content.Icon;
            iconImage.gameObject.SetActive(content.Icon != null);
        }
        ApplyIconScale(content.SourceType);
        ApplyAccentColor(content.AccentColor);
        ApplyAddedDetails(content.AddedDetails);
        ApplyEnchantIcon(content.EnchantId);
        if (arrowSequenceUI != null)
        {
            arrowSequenceUI.SetRecipe(content.Recipe);
            // 序列框的参数跟随本面板的弹簧线框（只把线条数量减半），颜色跟内容强调色（道具按稀有度）。
            arrowSequenceUI.ApplyLineStyle(borderGraphic as SpringLineHighlightUI, content.AccentColor);
        }
    }

    /// <summary>
    /// 附魔自身的详情（悬停附魔选项/奖励等）：在面板左上角显示附魔图标（两层合成，颜色与视觉效果由
    /// <see cref="EnchantIconUI"/> 按附魔刷新）；非附魔内容隐藏它，继续用原有的图片图标槽。
    /// </summary>
    private void ApplyEnchantIcon(string enchantId)
    {
        bool hasIcon = !string.IsNullOrEmpty(enchantId) && enchantIconPrefab != null && enchantIconRoot != null;
        if (!hasIcon)
        {
            if (enchantIcon != null)
                enchantIcon.gameObject.SetActive(false);
            return;
        }

        if (enchantIcon == null)
        {
            enchantIcon = Instantiate(enchantIconPrefab, enchantIconRoot);
            enchantIcon.name = "EnchantIcon";
            if (enchantIcon.transform is RectTransform iconRect)
            {
                iconRect.anchorMin = new Vector2(0.5f, 0.5f);
                iconRect.anchorMax = new Vector2(0.5f, 0.5f);
                iconRect.pivot = new Vector2(0.5f, 0.5f);
                iconRect.anchoredPosition = Vector2.zero;
                iconRect.localScale = Vector3.one;
                iconRect.sizeDelta = enchantIconRoot.rect.size;
            }
        }

        enchantIcon.gameObject.SetActive(true);
        enchantIcon.Apply(enchantId);
    }

    /// <summary>
    /// 按详情来源类型缩放主图标（"Icon" 槽的 localScale 上乘一个倍数，例如事件选项 / 商店功能图标 0.8）。
    /// 不改 sizeDelta（拉伸锚点上写 sizeDelta 的语义与固定锚点不同），也不碰颜色；
    /// 倍数是以 pivot 为原点缩的，这里额外补回 pivot 到矩形中心的位移，让图标的视觉中心保持不动。
    /// </summary>
    private void ApplyIconScale(UnifiedDetailSourceType sourceType)
    {
        if (iconRect == null)
            return;

        if (!iconBaseCached)
        {
            // 首次应用时记下美术在 Scene 里摆好的值，之后都在它上面乘倍数，不写成绝对值。
            iconBaseScale = iconRect.localScale;
            iconBaseAnchoredPosition = iconRect.anchoredPosition;
            iconBaseCached = true;
        }

        float scale = theme != null ? theme.GetIconScale(sourceType) : 1f;
        iconRect.localScale = iconBaseScale * scale;

        Vector2 size = iconRect.rect.size;
        Vector2 pivotOffset = new Vector2(0.5f - iconRect.pivot.x, 0.5f - iconRect.pivot.y);
        iconRect.anchoredPosition = iconBaseAnchoredPosition + new Vector2(
            iconBaseScale.x * (1f - scale) * pivotOffset.x * size.x,
            iconBaseScale.y * (1f - scale) * pivotOffset.y * size.y);
    }

    private void ApplyAccentColor(Color color)
    {
        if (borderImage != null)
            borderImage.color = color;
        if (borderGraphic != null && borderGraphic != borderImage)
            borderGraphic.color = color;
    }

    private void ApplyAddedDetails(IReadOnlyList<UnifiedDetailAddedDetail> details)
    {
        int count = details != null ? details.Count : 0;
        for (int i = 0; i < addedDetailItems.Count; i++)
            addedDetailItems[i].gameObject.SetActive(false);

        if (count == 0 || addedDetailRoot == null || addedDetailPrefab == null)
            return;

        UnifiedDetailTextConfig config = GetTextConfig();
        float firstYOffset = config != null ? config.AddedDetailFirstYOffset : 0f;
        float ySpacing = config != null ? config.AddedDetailYSpacing : 0f;

        for (int i = 0; i < count; i++)
        {
            AddedDetailedUI item = GetAddedDetailItem(i);
            RectTransform itemRect = item.RectTransform;
            if (itemRect != null)
                itemRect.anchoredPosition = new Vector2(itemRect.anchoredPosition.x, firstYOffset + i * ySpacing);
            item.gameObject.SetActive(true);
            UnifiedDetailAddedDetail detail = details[i];
            item.Apply(detail.Title, detail.Body, GetAddedDetailColor(detail.Type), detail.EnchantId, detail.Icon, detail.StackCount);
            item.SetScrollInteractionEnabled(pinned);
        }
    }

    private AddedDetailedUI GetAddedDetailItem(int index)
    {
        while (addedDetailItems.Count <= index)
        {
            AddedDetailedUI item = Instantiate(addedDetailPrefab, addedDetailRoot);
            item.gameObject.name = "AddedDetailed" + addedDetailItems.Count;
            addedDetailItems.Add(item);
        }
        return addedDetailItems[index];
    }

    private Color GetAddedDetailColor(UnifiedDetailAddedDetailType type)
    {
        UnifiedDetailTextConfig config = GetTextConfig();
        if (config == null)
            return Color.white;

        switch (type)
        {
            case UnifiedDetailAddedDetailType.Keyword:
                return config.KeywordFrameColor;
            case UnifiedDetailAddedDetailType.Enhancement:
                return config.EnhancementFrameColor;
            case UnifiedDetailAddedDetailType.Modifier:
                return config.ModifierFrameColor;
            default:
                return Color.white;
        }
    }

    private UnifiedDetailTextConfig GetTextConfig()
    {
        if (textConfig == null)
            textConfig = Resources.Load<UnifiedDetailTextConfig>("Config/UnifiedDetailTextConfig");
        return textConfig;
    }

    private void CacheReferences()
    {
        if (frameRoot == null)
            frameRoot = transform as RectTransform;
        if (iconRect == null && iconImage != null)
            iconRect = iconImage.transform as RectTransform;
        if (canvasGroup == null)
        {
            canvasGroup = GetComponent<CanvasGroup>();
            if (canvasGroup == null)
                canvasGroup = gameObject.AddComponent<CanvasGroup>();
        }
        if (backgroundImage == null)
            backgroundImage = FindChildComponentRecursive<Image>("Content");
        if (borderImage == null)
            borderImage = FindChildComponentRecursive<Image>("InnerFrame");
        if (borderGraphic == null)
        {
            SpringLineHighlightUI springLine = GetComponent<SpringLineHighlightUI>();
            if (springLine != null)
                borderGraphic = springLine;
        }
        if (borderGraphic == null)
        {
            Transform innerFrame = transform.Find("InnerFrame");
            if (innerFrame != null)
                borderGraphic = innerFrame.GetComponent<Graphic>();
        }
        if (iconImage == null)
            iconImage = FindChildComponentRecursive<Image>("Icon");
        if (titleText == null)
            titleText = FindChildComponentRecursive<TMP_Text>("TitleText");
        if (bodyText == null)
            bodyText = FindChildComponentRecursive<TMP_Text>("BodyText");
        if (bodyScrollRect == null)
            bodyScrollRect = GetComponentInChildren<ScrollRect>(true);
        if (bodyViewport == null && bodyScrollRect != null)
            bodyViewport = bodyScrollRect.viewport;
        if (bodyViewport == null)
            bodyViewport = FindChildRectRecursive("BodyViewport");
        if (bodyContent == null && bodyScrollRect != null)
            bodyContent = bodyScrollRect.content;
        if (bodyContent == null && bodyText != null)
            bodyContent = bodyText.rectTransform;
        if (addedDetailRoot == null)
            addedDetailRoot = FindChildRectRecursive("AddedDetailRoot");
        if (arrowSequenceUI == null)
            arrowSequenceUI = GetComponentInChildren<UnifiedDetailArrowSequenceUI>(true);
        if (bodyScrollRect != null)
        {
            if (bodyViewport != null)
                bodyScrollRect.viewport = bodyViewport;
            if (bodyContent != null)
                bodyScrollRect.content = bodyContent;
        }
        if (!defaultAccentColorCaptured)
        {
            // 在第一次 ApplyContent 写颜色之前记下面板上美术设的边框色，供“不改颜色”的调用方原样传回。
            defaultAccentColor = borderGraphic != null ? borderGraphic.color : (borderImage != null ? borderImage.color : Color.white);
            defaultAccentColorCaptured = true;
        }

        EnsureBodyViewportMaskVisible();
        if (iconRect == null && iconImage != null)
            iconRect = iconImage.transform as RectTransform;
    }

    private T FindChildComponentRecursive<T>(string childName) where T : Component
    {
        Transform found = UIManager.FindChildRecursive(transform, childName);
        return found != null ? found.GetComponent<T>() : null;
    }

    private RectTransform FindChildRectRecursive(string childName)
    {
        Transform found = UIManager.FindChildRecursive(transform, childName);
        return found as RectTransform;
    }

    private void EnsureBodyViewportMaskVisible()
    {
        if (bodyViewport == null)
            return;

        Mask mask = bodyViewport.GetComponent<Mask>();
        if (mask != null)
            mask.showMaskGraphic = false;

        Graphic maskGraphic = bodyViewport.GetComponent<Graphic>();
        if (maskGraphic == null)
            return;

        Color color = maskGraphic.color;
        if (color.a <= 0.001f)
        {
            color.a = 1f;
            maskGraphic.color = color;
        }
        maskGraphic.canvasRenderer.cullTransparentMesh = false;
    }

    private void ApplyThemeLayout()
    {
    }

    private void RefreshBodyScroll()
    {
        StopAutoScroll();
        bodyCanScroll = false;
        RectTransform scrollContent = GetBodyScrollContent();
        if (bodyText == null || bodyScrollRect == null || bodyViewport == null || scrollContent == null)
            return;

        Canvas.ForceUpdateCanvases();
        bodyText.ForceMeshUpdate();
        float viewportHeight = Mathf.Max(1f, bodyViewport.rect.height);
        float preferredHeight = Mathf.Ceil(bodyText.preferredHeight);
        float contentHeight = Mathf.Max(viewportHeight, preferredHeight);
        bodyCanScroll = preferredHeight > viewportHeight + 1f;
        scrollContent.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentHeight);
        bodyText.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, contentHeight);
        bodyScrollRect.content = scrollContent;
        bodyScrollRect.verticalNormalizedPosition = 1f;
        // 文本溢出时无论悬停预览还是固定面板都允许滚动（否则悬停时被 mask 截断、无法查看）。
        bodyScrollRect.enabled = bodyCanScroll;
        if (bodyCanScroll)
            manualScrollResumeTime = Time.unscaledTime + autoScrollStartDelay;
    }

    private RectTransform GetBodyScrollContent()
    {
        if (bodyContent != null)
            return bodyContent;
        if (bodyText != null)
            return bodyText.rectTransform;
        return bodyScrollRect != null ? bodyScrollRect.content : null;
    }

    private void Update()
    {
        if (pinned && currentAnchor is UnityEngine.Object anchorObject && anchorObject == null)
            currentAnchor = null;

        HidePinnedPopupOnOutsideClick();

        if (!bodyCanScroll || draggingBody || autoScrollTween != null)
            return;
        if (Time.unscaledTime < manualScrollResumeTime)
            return;

        StartAutoScroll();
    }

    private void HidePinnedPopupOnOutsideClick()
    {
        if (!pinned || Time.frameCount == pinnedFrame || !TryGetPrimaryPointerDown(out Vector2 screenPosition))
            return;

        if (ContainsScreenPoint(screenPosition) || IsScreenPointInsideAnchor(screenPosition))
            return;

        Unpin();
    }

    private bool TryGetPrimaryPointerDown(out Vector2 screenPosition)
    {
        screenPosition = default;
        if (Input.GetMouseButtonDown(0))
        {
            screenPosition = Input.mousePosition;
            return true;
        }

        if (Input.touchCount <= 0)
            return false;

        Touch touch = Input.GetTouch(0);
        if (touch.phase != TouchPhase.Began)
            return false;

        screenPosition = touch.position;
        return true;
    }

    private bool IsScreenPointInsideAnchor(Vector2 screenPosition)
    {
        RectTransform anchorRect = GetCurrentAnchorRectTransform();
        return anchorRect != null && RectTransformUtility.RectangleContainsScreenPoint(anchorRect, screenPosition, GetEventCamera());
    }

    internal void AppendTutorialDetails(List<RectTransform> options)
    {
        if (!isActiveAndEnabled || !options.Contains(GetCurrentAnchorRectTransform())) return;
        options.Add((RectTransform)transform);
        foreach (var item in addedDetailItems)
            if (item != null && item.gameObject.activeInHierarchy) options.Add(item.RectTransform);
    }

    private RectTransform GetCurrentAnchorRectTransform()
    {
        if (currentAnchor is UnityEngine.Object anchorObject && anchorObject == null)
            return null;
        if (currentAnchor is RectTransform rectTransform)
            return rectTransform;
        if (currentAnchor is Component component)
            return component.transform as RectTransform;
        if (currentAnchor is GameObject gameObject)
            return gameObject.transform as RectTransform;
        return null;
    }

    private Camera GetEventCamera()
    {
        Canvas canvas = GetComponentInParent<Canvas>();
        return canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        PauseAutoScrollAfterManualInput();
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        draggingBody = true;
        PauseAutoScrollAfterManualInput();
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        draggingBody = false;
        PauseAutoScrollAfterManualInput();
    }

    public void OnScroll(PointerEventData eventData)
    {
        PauseAutoScrollAfterManualInput();
    }

    private void PauseAutoScrollAfterManualInput()
    {
        if (!bodyCanScroll)
            return;

        StopAutoScroll();
        manualScrollResumeTime = Time.unscaledTime + manualScrollResumeDelay;
    }

    private void StartAutoScroll()
    {
        if (bodyScrollRect == null)
            return;

        Sequence sequence = DOTween.Sequence().SetTarget(this).SetUpdate(true);
        sequence.AppendInterval(autoScrollPause);
        sequence.Append(DOVirtual.Float(1f, 0f, autoScrollDuration, value => bodyScrollRect.verticalNormalizedPosition = value).SetEase(Ease.InOutSine));
        sequence.AppendInterval(autoScrollPause);
        sequence.Append(DOVirtual.Float(0f, 1f, autoScrollDuration, value => bodyScrollRect.verticalNormalizedPosition = value).SetEase(Ease.InOutSine));
        sequence.SetLoops(-1);
        autoScrollTween = sequence;
    }

    private void StopAutoScroll()
    {
        autoScrollTween?.Kill(false);
        autoScrollTween = null;
    }

    private Vector3 GetHiddenScale()
    {
        return theme != null ? theme.HiddenScale : new Vector3(0.82f, 0.82f, 1f);
    }

    private float GetFadeDuration()
    {
        return theme != null ? theme.FadeDuration : 0.12f;
    }

    private float GetScaleDuration()
    {
        return theme != null ? theme.ScaleDuration : 0.18f;
    }

    private float GetHoverExitHideDelay()
    {
        return theme != null ? theme.HoverExitHideDelay : 0.15f;
    }

    private Ease GetShowEase()
    {
        return theme != null ? theme.ShowEase : Ease.OutBack;
    }

    private Ease GetHideEase()
    {
        return theme != null ? theme.HideEase : Ease.InBack;
    }

    private void OnDestroy()
    {
        tween?.Kill(false);
        hideDelayTween?.Kill(false);
        StopAutoScroll();
    }
}
