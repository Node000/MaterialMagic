using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

[RequireComponent(typeof(Image))]
#if !MATERIALMAGIC_STANDALONE
[UnityEngine.Scripting.APIUpdating.MovedFrom(true, sourceNamespace: "", sourceAssembly: "Assembly-CSharp", sourceClassName: "SpritePhysicsShapeRaycastFilter")]
#endif
public class SpritePhysicsShapeRaycastFilter : MonoBehaviour, ICanvasRaycastFilter
{
    [SerializeField, Min(0f)] private float extraHitDistance = 0.08f;

    private readonly List<Vector2> points = new List<Vector2>(16);
    private Image image;
    private RectTransform rectTransform;

    private Transform configuredRoot;
    private Transform hoverRoot;
    internal void SetHoverRoot(Transform root) => configuredRoot = root;
    internal bool IsHovering(Transform target) => HasHoverOrigin && hoverRoot == target;

    private Transform row;
    private Matrix4x4 spaceToRestIcon;
    private Sprite hoverSprite;

    internal bool HasHoverOrigin => row != null && hoverRoot != null && hoverRoot.parent == row &&
        image != null && image.sprite == hoverSprite;

    internal bool BeginShapeHover()
    {
        CacheReferences();
        hoverRoot = configuredRoot;
        if (hoverRoot == null)
        {
            var hand = GetComponentInParent<HandCardView>();
            hoverRoot = hand != null ? hand.transform : GetComponentInParent<MaterialCardView>()?.transform;
        }
        if (hoverRoot == null || hoverRoot.parent == null || image.sprite == null) return false;
        row = hoverRoot.parent;
        hoverSprite = image.sprite;
        // Anchor the footprint to the row, so scrolling a list moves both ends together.
        spaceToRestIcon = rectTransform.worldToLocalMatrix;
        if (configuredRoot == null) spaceToRestIcon *= row.localToWorldMatrix;
        return true;
    }

    internal void EndShapeHover()
    {
        row = hoverRoot = null;
        hoverSprite = null;
    }

    private void Awake()
    {
        CacheReferences();
    }

    public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
    {
        CacheReferences();
        if (image == null || !image.raycastTarget)
            return true;

        return ContainsScreenPoint(screenPoint, eventCamera);
    }

    public bool ContainsScreenPoint(Vector2 screenPoint, Camera eventCamera)
    {
        CacheReferences();
        if (image == null || rectTransform == null || image.sprite == null)
            return false;

        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rectTransform, screenPoint, eventCamera, out Vector2 localPoint))
            return false;

        if (ContainsLocalPoint(localPoint)) return true;
        if (!HasHoverOrigin) return false;

        // Sweep the sprite outline between the resting and animated poses.
        // The transparent corners of the enlarged uGUI rectangle stay non-interactive.
        Vector2 restPoint;
        if (configuredRoot != null)
        {
            // The action panel also moves. Intersect the pointer with the original
            // icon plane, independent of the panel's current position and tilt.
            Ray ray = RectTransformUtility.ScreenPointToRay(eventCamera, screenPoint);
            Vector3 origin = spaceToRestIcon.MultiplyPoint3x4(ray.origin);
            Vector3 direction = spaceToRestIcon.MultiplyVector(ray.direction);
            if (Mathf.Abs(direction.z) < 1e-6f) return false;
            restPoint = origin - direction * (origin.z / direction.z);
        }
        else
        {
            Vector3 rowPoint = row.InverseTransformPoint(rectTransform.TransformPoint(localPoint));
            restPoint = spaceToRestIcon.MultiplyPoint3x4(rowPoint);
        }
        if (ContainsLocalPoint(restPoint)) return true;
        Rect draw = GetDrawRect(rectTransform.rect, image.sprite);
        if (draw.width <= 0 || draw.height <= 0) return false;
        if (!draw.Overlaps(Rect.MinMaxRect(Mathf.Min(localPoint.x, restPoint.x),
            Mathf.Min(localPoint.y, restPoint.y), Mathf.Max(localPoint.x, restPoint.x),
            Mathf.Max(localPoint.y, restPoint.y)))) return false;
        Sprite sprite = image.sprite;
        int count = sprite.GetPhysicsShapeCount();
        if (count == 0) return true;
        Vector2 from = ToSpritePoint(localPoint, draw, sprite);
        Vector2 to = ToSpritePoint(restPoint, draw, sprite);
        for (int i = 0; i < count; i++)
        {
            points.Clear();
            sprite.GetPhysicsShape(i, points);
            for (int a = 0, b = points.Count - 1; a < points.Count; b = a++)
                if (Intersects(from, to, points[b], points[a])) return true;
        }
        return false;
    }

    public bool ContainsLocalPoint(Vector2 localPoint)
    {
        CacheReferences();
        Sprite sprite = image != null ? image.sprite : null;
        if (sprite == null)
            return false;

        Rect drawRect = GetDrawRect(rectTransform.rect, sprite);
        if (!drawRect.Contains(localPoint))
            return false;

        Vector2 spritePoint = ToSpritePoint(localPoint, drawRect, sprite);
        int shapeCount = sprite.GetPhysicsShapeCount();
        if (shapeCount <= 0)
            return true;

        for (int i = 0; i < shapeCount; i++)
        {
            points.Clear();
            sprite.GetPhysicsShape(i, points);
            if (ContainsPoint(points, spritePoint) || IsWithinExpandedEdge(points, spritePoint, extraHitDistance))
                return true;
        }

        return false;
    }

    private void CacheReferences()
    {
        if (image == null)
            image = GetComponent<Image>();
        if (rectTransform == null)
            rectTransform = transform as RectTransform;
    }

    private Rect GetDrawRect(Rect rect, Sprite sprite)
    {
        if (image == null || !image.preserveAspect || sprite == null || sprite.rect.width <= 0f || sprite.rect.height <= 0f || rect.width <= 0f || rect.height <= 0f)
            return rect;

        float spriteRatio = sprite.rect.width / sprite.rect.height;
        float rectRatio = rect.width / rect.height;
        if (spriteRatio > rectRatio)
        {
            float height = rect.width / spriteRatio;
            float y = rect.y + (rect.height - height) * 0.5f;
            return new Rect(rect.x, y, rect.width, height);
        }

        float width = rect.height * spriteRatio;
        float x = rect.x + (rect.width - width) * 0.5f;
        return new Rect(x, rect.y, width, rect.height);
    }

    private static Vector2 ToSpritePoint(Vector2 localPoint, Rect drawRect, Sprite sprite)
    {
        Rect spriteRect = sprite.rect;
        Vector2 pivot = sprite.pivot;
        float pixelsPerUnit = sprite.pixelsPerUnit;
        // Keep points outside the icon unclamped for the swept hit test.
        float pixelX = spriteRect.width * (localPoint.x - drawRect.xMin) / drawRect.width;
        float pixelY = spriteRect.height * (localPoint.y - drawRect.yMin) / drawRect.height;
        return new Vector2((pixelX - pivot.x) / pixelsPerUnit, (pixelY - pivot.y) / pixelsPerUnit);
    }

    private static bool Intersects(Vector2 start, Vector2 end, Vector2 a, Vector2 b)
    {
        Vector2 segment = end - start, edge = b - a, delta = a - start;
        float cross = segment.x * edge.y - segment.y * edge.x;
        if (Mathf.Abs(cross) < 0.000001f) return false;
        float t = (delta.x * edge.y - delta.y * edge.x) / cross;
        float u = (delta.x * segment.y - delta.y * segment.x) / cross;
        return t >= 0f && t <= 1f && u >= 0f && u <= 1f;
    }

    private static bool ContainsPoint(List<Vector2> polygon, Vector2 point)
    {
        bool inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            Vector2 a = polygon[i];
            Vector2 b = polygon[j];
            if (((a.y > point.y) != (b.y > point.y)) && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                inside = !inside;
        }
        return inside;
    }

    private static bool IsWithinExpandedEdge(List<Vector2> polygon, Vector2 point, float extraDistance)
    {
        if (extraDistance <= 0f || polygon == null || polygon.Count == 0)
            return false;

        float extraDistanceSqr = extraDistance * extraDistance;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            if (DistanceToSegmentSqr(point, polygon[j], polygon[i]) <= extraDistanceSqr)
                return true;
        }

        return false;
    }

    private static float DistanceToSegmentSqr(Vector2 point, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lengthSqr = ab.sqrMagnitude;
        if (lengthSqr <= Mathf.Epsilon)
            return (point - a).sqrMagnitude;

        float t = Mathf.Clamp01(Vector2.Dot(point - a, ab) / lengthSqr);
        Vector2 closest = a + ab * t;
        return (point - closest).sqrMagnitude;
    }
}
