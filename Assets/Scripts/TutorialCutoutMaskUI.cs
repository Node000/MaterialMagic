using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "TutorialCutoutMaskUI")]
#endif
public class TutorialCutoutMaskUI : Graphic
{
    [Tooltip("高亮洞的目标列表（支持 1–3 个，例如“出牌区 + 出手按钮”）。")]
    [SerializeField] protected List<RectTransform> targets = new List<RectTransform>();

    [SerializeField] private Vector2 padding = new Vector2(18f, 18f);
    [SerializeField] private float borderThickness = 4f;
    [SerializeField] private Color borderColor = new Color(1f, 0.84f, 0.16f, 1f);

    [Header("高亮框样式（跟随 TutorialVisualConfig）")]
    [Tooltip("Straight = 直角实线框；Spring = 3 条细弹簧线；None = 只变暗不描边。")]
    [SerializeField] private TutorialBorderStyle borderStyle = TutorialBorderStyle.Spring;

    [Tooltip("弹簧线组相对洞边界向内的偏移（画布像素）。")]
    [SerializeField, Min(0f)] private float springInset = 14f;

    [SerializeField, Range(1, 8)] private int springLineCount = 3;
    [SerializeField, Min(0.5f)] private float springLineWidth = 1.8f;
    [SerializeField, Min(0f)] private float springLineSpacing = 4f;
    [SerializeField, Min(0f)] private float springWobbleAmplitude = 4f;
    [SerializeField, Range(1, 32)] private int springWaveCount = 7;
    [SerializeField, Min(0f)] private float springScribbleAmount = 3f;
    [SerializeField, Range(16, 256)] private int springSamplesPerLine = 120;
    [SerializeField, Range(2f, 12f)] private float springSharpness = 5f;
    [SerializeField] private int springSeed = 71;
    [SerializeField] private bool springAnimate = true;
    [SerializeField, Range(1, 30)] private int springFps = 12;
    [SerializeField, Min(0f)] private float springFlowSpeed = 0.7f;
    [SerializeField, Range(0f, 1f)] private float springPulseAmount = 0.14f;
    [SerializeField, Min(0f)] private float springPulseSpeed = 2.2f;

    [Header("全局配置")]
    [Tooltip("教程全局视觉配置；留空时从 Resources/Config/TutorialVisualConfig 读取。")]
    [SerializeField] private TutorialVisualConfig visualConfig;

    [Tooltip("勾选后忽略全局配置，使用本实例上的颜色/线宽/外扩（个别页面需要例外时才开）。")]
    [SerializeField] private bool useInstanceOverrides;

    private readonly Vector3[] worldCorners = new Vector3[4];
    private readonly List<RectTransform> reusableTargets = new List<RectTransform>();
    protected readonly List<Rect> holeRects = new List<Rect>();
    private readonly List<float> xEdges = new List<float>();
    private readonly List<Vector2> coveredSpans = new List<Vector2>();
    private readonly List<Vector2> springPoints = new List<Vector2>(256);
    private float springTime;
    private float springRedrawTimer;

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = false;
        ApplyVisualConfig();
    }

    /// <summary>
    /// 应用教程全局视觉参数（变暗程度、高亮框颜色/线宽、洞外扩）。
    /// 未绑定配置或勾选了 useInstanceOverrides 时保留本实例序列化值。
    /// </summary>
    public void ApplyVisualConfig()
    {
        if (useInstanceOverrides)
            return;

        TutorialVisualConfig config = visualConfig != null ? visualConfig : TutorialVisualConfig.Instance;
        if (config == null)
            return;

        color = ResolveDimColor(config);
        borderColor = config.BorderColor;
        borderThickness = config.BorderThickness;
        padding = config.HolePadding;
        borderStyle = config.BorderStyle;
        springInset = config.SpringInset;
        springLineCount = config.SpringLineCount;
        springLineWidth = config.SpringLineWidth;
        springLineSpacing = config.SpringLineSpacing;
        springWobbleAmplitude = config.SpringWobbleAmplitude;
        springWaveCount = config.SpringWaveCount;
        springScribbleAmount = config.SpringScribbleAmount;
        springSamplesPerLine = config.SpringSamplesPerLine;
        springSharpness = config.SpringSharpness;
        springSeed = config.SpringSeed;
        springAnimate = config.SpringAnimate;
        springFps = config.SpringFps;
        springFlowSpeed = config.SpringFlowSpeed;
        springPulseAmount = config.SpringPulseAmount;
        springPulseSpeed = config.SpringPulseSpeed;
        SetVerticesDirty();
    }

    /// <summary>弹簧线的步进重绘：只在启用弹簧线且处于播放时运行（输入拦截器等 DrawBorders=false 的派生类不参与）。</summary>
    private void Update()
    {
        if (!Application.isPlaying || !DrawBorders || borderStyle != TutorialBorderStyle.Spring || !springAnimate)
            return;

        float deltaTime = Time.unscaledDeltaTime;
        springTime += deltaTime;
        if (springTime > 10000f)
            springTime = 0f;

        float frameInterval = 1f / Mathf.Max(1, springFps);
        springRedrawTimer += deltaTime;
        if (springRedrawTimer < frameInterval)
            return;

        springRedrawTimer %= frameInterval;
        SetVerticesDirty();
    }

    /// <summary>调试/预览用：临时切换边框样式（不改配置资产）。</summary>
    public void SetBorderStyle(TutorialBorderStyle style)
    {
        borderStyle = style;
        SetVerticesDirty();
    }

    /// <summary>遮罩实际使用的变暗颜色；输入拦截器覆写成全透明（只挡射线不显示）。</summary>
    protected virtual Color ResolveDimColor(TutorialVisualConfig config)
    {
        return config.DimColor;
    }

    /// <summary>供调参或运行时改配置后刷新；直接改颜色时也可调用。</summary>
    public void RefreshFromConfig()
    {
        ApplyVisualConfig();
    }

    [ContextMenu("应用教程全局视觉配置")]
    private void ApplyVisualConfigFromContextMenu()
    {
        ApplyVisualConfig();
    }

    public void SetTarget(RectTransform target)
    {
        targets.Clear();
        if (target != null)
            targets.Add(target);
        SetVerticesDirty();
    }

    /// <summary>设置 1–3 个洞目标（空元素会被忽略）。</summary>
    public void SetTargets(params RectTransform[] newTargets)
    {
        targets.Clear();
        if (newTargets != null)
        {
            for (int i = 0; i < newTargets.Length; i++)
            {
                if (newTargets[i] != null)
                    targets.Add(newTargets[i]);
            }
        }
        SetVerticesDirty();
    }

    /// <summary>设置多个洞目标（列表版，供仅收集到集合的调用方使用）。</summary>
    public void SetTargetList(IList<RectTransform> newTargets)
    {
        targets.Clear();
        if (newTargets != null)
        {
            for (int i = 0; i < newTargets.Count; i++)
            {
                if (newTargets[i] != null)
                    targets.Add(newTargets[i]);
            }
        }
        SetVerticesDirty();
    }

    public void SetTargetByName(Transform root, string targetName)
    {
        if (root == null || string.IsNullOrEmpty(targetName))
        {
            SetTarget(null);
            return;
        }

        reusableTargets.Clear();
        root.GetComponentsInChildren(true, reusableTargets);
        for (int i = 0; i < reusableTargets.Count; i++)
        {
            if (reusableTargets[i] != null && reusableTargets[i].name == targetName)
            {
                SetTarget(reusableTargets[i]);
                return;
            }
        }
        SetTarget(null);
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        Rect full = GetPixelAdjustedRect();
        if (BorderOnly)
        {
            CollectHoleRects();
            foreach (var hole in holeRects) AddBorderMesh(vh, hole);
            return;
        }
        BuildHoleGeometry(vh, full, DrawBorders);
        if (PlayPreview != null && EmptySlots > 0)
        {
            var zone = GetLocalRect(PlayPreview);
            float gap = PreviewSpacing * zone.width / Mathf.Max(1f, PlayPreview.rect.width);
            float size = Mathf.Min(gap * 0.76f, zone.height * 0.85f);
            for (int i = 2 - EmptySlots; i < 2; i++)
            {
                float x = zone.center.x + (i - 0.5f) * gap;
                AddBorderMesh(vh, new Rect(x - size / 2, zone.center.y - size / 2, size, size));
            }
        }
    }

    /// <summary>是否绘制高亮边框；输入拦截器覆写为 false（只需要可射线检测的阻挡面）。</summary>
    protected virtual bool DrawBorders => true;

    /// <summary>按当前目标构建“洞 + 变暗”几何（输入拦截器复用同一套洞计算）。</summary>
    protected void BuildHoleGeometry(VertexHelper vh, Rect full, bool drawBorders)
    {
        CollectHoleRects();
        if (holeRects.Count == 0)
        {
            // 没有目标：退化成“中间一个默认洞”，保持旧行为。
            holeRects.Add(new Rect(full.center - new Vector2(110f, 45f), new Vector2(220f, 90f)));
        }

        Rect bbox = GetHoleBounds(full);
        AddDimMesh(vh, full, bbox);
        if (holeRects.Count > 1)
            AddInnerDimMesh(vh, bbox);
        if (!drawBorders)
            return;

        for (int i = 0; i < holeRects.Count; i++)
            AddBorderMesh(vh, holeRects[i]);
    }

    /// <summary>所有洞的包围盒（无洞时退化成传入的整屏矩形）。</summary>
    protected Rect GetHoleBounds(Rect fallback)
    {
        if (holeRects.Count == 0)
            return fallback;

        Rect bbox = holeRects[0];
        for (int i = 1; i < holeRects.Count; i++) bbox = Rect.MinMaxRect(
            Mathf.Min(bbox.xMin, holeRects[i].xMin), Mathf.Min(bbox.yMin, holeRects[i].yMin),
            Mathf.Max(bbox.xMax, holeRects[i].xMax), Mathf.Max(bbox.yMax, holeRects[i].yMax));
        return bbox;
    }

    /// <summary>把目标矩形换算到本物体的局部坐标（外扩 padding）。</summary>
    internal RectTransform PlayPreview { get; set; }
    internal float PreviewSpacing { get; set; }
    internal int EmptySlots { get; set; }
    internal bool BorderOnly { get; set; }
    internal bool SingleFrame { get; set; }
    internal bool CompactItemFrame { get; set; }
    internal bool OffsetStrike { get; set; }
    internal RectTransform RewardBoard { get; set; }
    internal RectTransform MobileActionAnchor { get; set; }
    internal bool MobileLayout { get; set; }
    internal bool ActionButton { get; set; }
    internal int MobileOptionCount { get; set; }

    protected void CollectHoleRects()
    {
        holeRects.Clear();
        // PE shows details on the opposite side. Keep the options together
        // and open a separate hole for the popup, leaving the story dimmed.
        int count = MobileOptionCount > 0 ? MobileOptionCount : targets.Count;
        for (int i = 0; i < count; i++)
            AddHoleRect(targets[i]);
        if (SingleFrame && holeRects.Count > 0)
        {
            Rect area = rectTransform.rect;
            Rect r = GetHoleBounds(area);
            if (MobileLayout && ActionButton)
            {
                // PE touch rectangles are wider than the visible icons.
                Vector2 center = r.center;
                r.size = Vector2.Scale(r.size, new Vector2(0.63f, 0.78f));
                r.center = center + Vector2.left * (OffsetStrike ? r.width * 0.06f : 0f);
            }
            else if (OffsetStrike) r.x -= r.width * 0.08f;
            // Leave room for the stroke even on cards touching the lower edge.
            float inset = Mathf.Max(borderThickness, springLineWidth + springWobbleAmplitude);
            r.xMin = Mathf.Max(area.xMin + inset, r.xMin);
            r.xMax = Mathf.Min(area.xMax - inset, r.xMax);
            r.yMin = Mathf.Max(area.yMin + inset, r.yMin);
            r.yMax = Mathf.Min(area.yMax - inset, r.yMax);
            holeRects.Clear();
            if (r.width > 0 && r.height > 0) holeRects.Add(r);
        }
        for (int i = count; i < targets.Count; i++)
            AddHoleRect(targets[i]);
    }

    // Use the same projected bounds as the spring frame, including padding.
    internal void PlaceWindow(RectTransform window, Vector2 authoredPosition, float gap, TutorialStep step, RectTransform panel)
    {
        CollectHoleRects();
        bool hasFrame = holeRects.Count > 0;
        Rect screen = rectTransform.rect;
        Rect frame = MobileOptionCount > 0 && hasFrame ? holeRects[0] : GetHoleBounds(screen);
        if (MobileLayout)
        {
            Rect safeArea = Screen.safeArea;
            Camera cam = canvas != null ? canvas.worldCamera : null;
            if (safeArea.width > 0 && safeArea.height > 0 &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, safeArea.min, cam, out var min) &&
                RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, safeArea.max, cam, out var max))
                screen = Rect.MinMaxRect(Mathf.Max(screen.xMin, min.x), Mathf.Max(screen.yMin, min.y),
                    Mathf.Min(screen.xMax, max.x), Mathf.Min(screen.yMax, max.y));
        }
        Rect box = GetLocalRect(window);
        Vector3 authoredDelta = window.parent.TransformVector(authoredPosition - window.anchoredPosition);
        Vector2 origin = box.center + (Vector2)rectTransform.InverseTransformVector(authoredDelta);
        Vector2 half = box.size * 0.5f;
        Vector2 safe = Vector2.Max(Vector2.zero, screen.size * 0.5f - half - Vector2.one * (gap * 0.5f));
        Vector2 Clamp(Vector2 p) => new Vector2(
            Mathf.Clamp(p.x, screen.center.x - safe.x, screen.center.x + safe.x),
            Mathf.Clamp(p.y, screen.center.y - safe.y, screen.center.y + safe.y));

        // Anchor lower HUD explanations over the current control. Clamping keeps
        // the whole window visible when the action button is close to an edge.
        bool above = OffsetStrike || CompactItemFrame || step == TutorialStep.BattleMagicBook ||
                     step == TutorialStep.SortReward || step == TutorialStep.UpgradeTarget ||
                     step == TutorialStep.BattleRefresh || step == TutorialStep.EventRefresh;
        bool hand = step == TutorialStep.BattleArrowBase || step == TutorialStep.BattlePlay ||
                    step == TutorialStep.FocusPlay || step == TutorialStep.RefreshCards ||
                    step == TutorialStep.FinishCards || step == TutorialStep.EventCards ||
                    step == TutorialStep.EventLeft;
        Vector2 top = new Vector2(frame.center.x, frame.yMax + gap + half.y);
        Vector2 center = Clamp(above ? top : origin);
        // PE details occupy the left side. Keep instructions above the right
        // action row while the hand or the event is in use.
        bool rightSide = MobileLayout && (hand || step == TutorialStep.BattleRefresh || step == TutorialStep.EventOptions ||
            step == TutorialStep.EventRefresh || step == TutorialStep.EventSubmit ||
            step == TutorialStep.Enchant || step == TutorialStep.EnchantTarget);
        if (step == TutorialStep.Grid)
        {
            // Center the explanation beside the board, keeping an inset on narrow displays.
            float inset = Mathf.Max(gap, screen.width * 0.045f);
            Rect board = RewardBoard != null ? GetLocalRect(RewardBoard) : new Rect(screen.center, Vector2.zero);
            float available = (MobileLayout ? screen.xMax - board.xMax : board.xMin - screen.xMin) - inset - gap;
            float baseWidth = ((RectTransform)window.parent).rect.width;
            float width = Mathf.Clamp(available * window.rect.width / Mathf.Max(1f, box.width), baseWidth * 0.72f, baseWidth);
            if (Mathf.Abs(window.rect.width - width) > 0.1f)
            {
                window.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                box = GetLocalRect(window);
                half = box.size * 0.5f;
            }
            float x = MobileLayout ? screen.xMax - inset - half.x : screen.xMin + inset + half.x;
            center = new Vector2(x, Mathf.Clamp(board.center.y,
                screen.yMin + gap + half.y, screen.yMax - gap - half.y));
        }
        else if (rightSide)
        {
            float bottom = MobileActionAnchor != null
                ? GetLocalRect(MobileActionAnchor).yMax + gap
                : screen.center.y - half.y;
            if (step == TutorialStep.EnchantTarget && panel != null)
                bottom = Mathf.Max(bottom, GetLocalRect(panel).yMax + gap);
            center = Clamp(new Vector2(screen.xMax - gap - half.x, bottom + half.y));
        }
        else if (panel != null)
            center = Clamp(new Vector2(screen.xMin + gap + half.x, screen.center.y));
        else if (MobileLayout && (step == TutorialStep.BattleMagicBook || step == TutorialStep.SortReward))
            center = Clamp(new Vector2(frame.xMin - gap - half.x, frame.center.y));
        Vector2 best = center;
        float cost = float.PositiveInfinity;
        void Consider(Vector2 candidate)
        {
            Vector2 pos = Clamp(candidate);
            // Prefer the closest valid side. On small screens maximize the remaining clearance.
            float clearance = Mathf.Max(Mathf.Abs(pos.x - frame.center.x) - half.x - frame.width * 0.5f,
                                        Mathf.Abs(pos.y - frame.center.y) - half.y - frame.height * 0.5f);
            float score = (pos - center).sqrMagnitude +
                Mathf.Max(0f, gap - clearance - 0.01f) * screen.size.sqrMagnitude;
            if (score >= cost) return;
            cost = score;
            best = pos;
        }
        // Keep hand instructions beside the row so the play area and recipe
        // remain visible. Leave the authored free-shop layout clear of the stock.
        if (!hasFrame) best = center;
        else if (rightSide || panel != null)
        {
            Consider(center);
            Consider(new Vector2(center.x, frame.yMax + gap + half.y));
            Consider(new Vector2(center.x, frame.yMin - gap - half.y));
            Consider(new Vector2(frame.xMax + gap + half.x, center.y));
        }
        else if (hand)
        {
            float sideY = frame.yMax + half.y + gap;
            float left = frame.xMin - gap - half.x;
            float right = frame.xMax + gap + half.x;
            if (PlayPreview != null)
            {
                Rect zone = GetLocalRect(PlayPreview);
                left = Mathf.Min(left, zone.xMin - half.x);
                right = Mathf.Max(right, zone.xMax + half.x);
            }
            Consider(new Vector2(left, sideY));
            Consider(new Vector2(right, sideY));
            if (cost >= screen.size.sqrMagnitude) Consider(top);
        }
        else
        {
            if (step == TutorialStep.ShopBuyHint)
                Consider(center);
            Consider(top);
            Consider(new Vector2(frame.center.x, frame.yMin - gap - half.y));
            Consider(new Vector2(frame.xMin - gap - half.x, frame.center.y));
            Consider(new Vector2(frame.xMax + gap + half.x, frame.center.y));
        }
        Vector2 delta = best - box.center;
        if (delta.sqrMagnitude > 0.01f)
            window.position += rectTransform.TransformVector(delta);
    }

    private void AddHoleRect(RectTransform rt)
    {
        if (rt == null || !rt.gameObject.activeInHierarchy)
            return;

        Rect rect = GetLocalRect(rt);
        Vector2 margin = CompactItemFrame ? padding * 0.5f : padding;
        rect.min -= margin;
        rect.max += margin;
        holeRects.Add(rect);
    }

    /// <summary>把世界矩形投影到本物体的局部平面，得到轴对齐包围盒。</summary>
    protected Rect GetLocalRect(RectTransform rt)
    {
        rt.GetWorldCorners(worldCorners);
        RectTransform self = rectTransform;
        Vector2 min = Vector2.positiveInfinity;
        Vector2 max = Vector2.negativeInfinity;
        for (int i = 0; i < worldCorners.Length; i++)
        {
            Vector2 localPoint;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(self, RectTransformUtility.WorldToScreenPoint(canvas != null ? canvas.worldCamera : null, worldCorners[i]), canvas != null ? canvas.worldCamera : null, out localPoint);
            min = Vector2.Min(min, localPoint);
            max = Vector2.Max(max, localPoint);
        }
        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    /// <summary>多个洞时，把包围盒内部、不属于任何洞的区域也填上变暗色。</summary>
    protected void AddInnerDimMesh(VertexHelper vh, Rect bbox)
    {
        xEdges.Clear();
        xEdges.Add(bbox.xMin);
        xEdges.Add(bbox.xMax);
        for (int i = 0; i < holeRects.Count; i++)
        {
            xEdges.Add(Mathf.Clamp(holeRects[i].xMin, bbox.xMin, bbox.xMax));
            xEdges.Add(Mathf.Clamp(holeRects[i].xMax, bbox.xMin, bbox.xMax));
        }
        xEdges.Sort();

        Color32 dimColor = color;
        for (int i = 0; i < xEdges.Count - 1; i++)
        {
            float xa = xEdges[i];
            float xb = xEdges[i + 1];
            if (xb - xa <= 0.01f)
                continue;

            coveredSpans.Clear();
            for (int h = 0; h < holeRects.Count; h++)
            {
                Rect hole = holeRects[h];
                if (hole.xMin <= xa + 0.01f && hole.xMax >= xb - 0.01f)
                    coveredSpans.Add(new Vector2(Mathf.Max(hole.yMin, bbox.yMin), Mathf.Min(hole.yMax, bbox.yMax)));
            }
            coveredSpans.Sort((a, b) => a.x.CompareTo(b.x));

            float cursor = bbox.yMin;
            for (int s = 0; s < coveredSpans.Count; s++)
            {
                if (coveredSpans[s].x > cursor)
                    AddQuad(vh, new Rect(xa, cursor, xb - xa, coveredSpans[s].x - cursor), dimColor);
                cursor = Mathf.Max(cursor, coveredSpans[s].y);
            }
            if (cursor < bbox.yMax)
                AddQuad(vh, new Rect(xa, cursor, xb - xa, bbox.yMax - cursor), dimColor);
        }
    }

    protected void AddDimMesh(VertexHelper vh, Rect full, Rect hole)
    {
        Color32 dimColor = color;
        AddQuad(vh, new Rect(full.xMin, hole.yMax, full.width, full.yMax - hole.yMax), dimColor);
        AddQuad(vh, new Rect(full.xMin, full.yMin, full.width, hole.yMin - full.yMin), dimColor);
        AddQuad(vh, new Rect(full.xMin, hole.yMin, hole.xMin - full.xMin, hole.height), dimColor);
        AddQuad(vh, new Rect(hole.xMax, hole.yMin, full.xMax - hole.xMax, hole.height), dimColor);
    }

    private void AddBorderMesh(VertexHelper vh, Rect hole)
    {
        if (borderStyle == TutorialBorderStyle.None)
            return;

        if (borderStyle == TutorialBorderStyle.Spring)
        {
            AddSpringBorder(vh, hole);
            return;
        }

        Color line = borderColor;
        line.a = 1f;
        Color32 lineColor = line;
        float t = Mathf.Max(1f, borderThickness);
        AddQuad(vh, new Rect(hole.xMin - t, hole.yMax, hole.width + t * 2f, t), lineColor);
        AddQuad(vh, new Rect(hole.xMin - t, hole.yMin - t, hole.width + t * 2f, t), lineColor);
        AddQuad(vh, new Rect(hole.xMin - t, hole.yMin, t, hole.height), lineColor);
        AddQuad(vh, new Rect(hole.xMax, hole.yMin, t, hole.height), lineColor);
    }

    /// <summary>
    /// 弹簧线框：以洞边界为基准向内收 springInset，再按 springLineSpacing 排 springLineCount 圈抖动细线。
    /// 抖动参数与道具框弹簧线一致（见 TutorialVisualConfig）。
    /// </summary>
    private void AddSpringBorder(VertexHelper vh, Rect hole)
    {
        int count = Mathf.Clamp(springLineCount, 1, 8);
        float width = Mathf.Max(0.5f, springLineWidth);
        SpringLineGeometry.Settings settings = CreateSpringSettings();

        bool animating = Application.isPlaying && springAnimate;
        // Moving targets can dirty the mesh between spring ticks. Keep the line phase stepped.
        int fps = Mathf.Max(1, springFps);
        float time = animating ? Mathf.Floor(springTime * fps) / fps : 0f;

        Color line = borderColor;
        line.a = 1f;
        Color32 lineColor = line;

        for (int i = 0; i < count; i++)
        {
            // 与 SpringLineHighlightUI 的公式对齐（那个是向往外扩，此处向内收）：
            // 线的外边缘落在洞边界内侧 (inset + i * spacing) 处，半线宽补回以对齐描边内侧。
            float offset = -(Mathf.Max(0f, springInset) + i * Mathf.Max(0f, springLineSpacing) + width * 0.5f);
            Rect loopRect = SpringLineGeometry.Expand(hole, offset);
            if (loopRect.width <= 0f || loopRect.height <= 0f)
                continue;

            SpringLineGeometry.BuildLoop(loopRect, settings, i, animating, time, springFlowSpeed, springPulseAmount, springPulseSpeed, springPoints);
            SpringLineGeometry.AddClosedStroke(vh, springPoints, width, lineColor);
        }
    }

    private SpringLineGeometry.Settings CreateSpringSettings()
    {
        return new SpringLineGeometry.Settings
        {
            shape = SpringLineGeometry.Shape.RoundedRect,
            samplesPerLine = Mathf.Clamp(springSamplesPerLine, SpringLineGeometry.MinSamplesPerLine, SpringLineGeometry.MaxSamplesPerLine),
            sharpness = Mathf.Clamp(springSharpness, 2f, 12f),
            wobbleAmplitude = Mathf.Max(0f, springWobbleAmplitude),
            waveCount = Mathf.Clamp(springWaveCount, 1, 32),
            scribbleAmount = Mathf.Max(0f, springScribbleAmount),
            tangentWobble = 0.18f,
            linePhaseOffset = 0.045f,
            seed = springSeed
        };
    }

    protected void AddQuad(VertexHelper vh, Rect rect, Color32 quadColor)
    {
        if (rect.width <= 0f || rect.height <= 0f)
            return;

        int start = vh.currentVertCount;
        vh.AddVert(new Vector3(rect.xMin, rect.yMin), quadColor, Vector2.zero);
        vh.AddVert(new Vector3(rect.xMin, rect.yMax), quadColor, Vector2.zero);
        vh.AddVert(new Vector3(rect.xMax, rect.yMax), quadColor, Vector2.zero);
        vh.AddVert(new Vector3(rect.xMax, rect.yMin), quadColor, Vector2.zero);
        vh.AddTriangle(start, start + 1, start + 2);
        vh.AddTriangle(start + 2, start + 3, start);
    }
}
