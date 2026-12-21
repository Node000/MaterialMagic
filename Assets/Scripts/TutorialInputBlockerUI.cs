using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 教程输入拦截器：保证玩家的操作只发生在高亮框内。
/// - <c>blockWholeScreen = true</c>：阻挡底层操作，阅读页的点击传给父级 TutorialManagerUI。
/// - <c>blockWholeScreen = false</c>：仅透传目标自身的矩形，忽略高亮框外扩和目标间隙。
/// 与 <see cref="TutorialCutoutMaskUI"/> 共用同一套洞计算；颜色全透明，只参与射线检测。
///
/// 注意：UGUI 的射线检测按 <c>RectTransform</c> 矩形判定（<c>GraphicRaycaster</c> → <c>RectangleContainsScreenPoint</c>），
/// 不会看网格形状；所以“只挡框外”必须额外实现 <c>ICanvasRaycastFilter.IsRaycastLocationValid</c>，
/// 否则全屏矩形会把框内的点击一起吞掉。
/// </summary>
#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "TutorialInputBlockerUI")]
#endif
public class TutorialInputBlockerUI : TutorialCutoutMaskUI, ICanvasRaycastFilter
{
    [Tooltip("勾选后阻挡全屏（阅读页）；取消则只阻挡高亮框以外（行为页）。")]
    [SerializeField] private bool blockWholeScreen = true;

    /// <summary>输入拦截器不画高亮边框。</summary>
    protected override bool DrawBorders => false;

    /// <summary>透明阻挡面：变暗由 Overlay/CutoutMask 负责。</summary>
    protected override Color ResolveDimColor(TutorialVisualConfig config)
    {
        Color c = config.DimColor;
        c.a = 0f;
        return c;
    }

    /// <summary>整屏阻挡 / 只挡框外。</summary>
    public bool BlockWholeScreen
    {
        get { return blockWholeScreen; }
        set
        {
            if (blockWholeScreen == value)
                return;

            blockWholeScreen = value;
            SetVerticesDirty();
        }
    }

    protected override void Awake()
    {
        base.Awake();
        raycastTarget = true;
        Color c = color;
        c.a = 0f;
        color = c;
    }

    protected override void OnPopulateMesh(VertexHelper vh)
    {
        if (!blockWholeScreen)
        {
            // 只挡框外：复用遮罩的“洞外变暗”几何，但透明且不画边框。
            base.OnPopulateMesh(vh);
            return;
        }

        vh.Clear();
        AddQuad(vh, GetPixelAdjustedRect(), color);
    }

    /// <summary>
    /// 射线过滤：<c>blockWholeScreen = false</c> 时，落点在高亮洞内的点击判定为无效，
    /// 让事件继续落到洞下方的真实 UI；否则整块全屏矩形会吃掉框内所有点击。
    /// </summary>
    public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
    {
        if (blockWholeScreen || !isActiveAndEnabled)
            return true;

        // Interactive regions stay tight even when the visual opening is expanded for a tooltip.
        for (int i = 0; i < targets.Count; i++)
        {
            var target = targets[i];
            if (target == null || !target.gameObject.activeInHierarchy) continue;
            if (RectTransformUtility.RectangleContainsScreenPoint(target, screenPoint, eventCamera)) return false;
            // Keep only the active target's swept sprite accessible during hover.
            if (!target.TryGetComponent<HandCardView>(out _) && !target.TryGetComponent<MaterialCardView>(out _) &&
                !target.TryGetComponent<Button>(out _)) continue;
            var filter = target.GetComponentInChildren<SpritePhysicsShapeRaycastFilter>();
            if (filter != null && filter.IsHovering(target) && filter.ContainsScreenPoint(screenPoint, eventCamera))
                return false;
        }
        return true;
    }
}
