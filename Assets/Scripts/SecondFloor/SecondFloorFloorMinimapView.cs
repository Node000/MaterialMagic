using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

/// <summary>Displays the fixed floor and exploration state supplied by the scene controller.</summary>
[DisallowMultipleComponent]
public sealed class SecondFloorFloorMinimapView : MonoBehaviour
{
    [SerializeField] private SecondFloorMinimapGraphic graphic;
    [SerializeField, Tooltip("Upright player Image, a direct child of the map graphic with centered anchors and pivot.")]
    private Image playerMarker;
    [SerializeField] private bool showAll;

    private bool expanded;
    private Vector2 savedAnchorMin, savedAnchorMax, savedPivot, savedPosition, savedSize;
    private Vector3 savedScale;

    private SecondFloorMinimapGraphic Graphic => graphic != null ? graphic :
        throw new InvalidOperationException($"{nameof(SecondFloorFloorMinimapView)} on {name} requires an authored minimap graphic.");

    public void Rebuild(SecondFloorFloorMap map)
    {
        var mapGraphic = Graphic;
        if (playerMarker == null || playerMarker.rectTransform.parent != mapGraphic.rectTransform)
            throw new InvalidOperationException($"{nameof(SecondFloorFloorMinimapView)} on {name} requires an authored player Image directly under the minimap graphic.");
        mapGraphic.RebuildFloor(map, showAll, playerMarker);
    }

    public void Refresh(Vector2Int playerCell, Vector2Int facingDirection,
        IReadOnlyCollection<Vector2Int> discovered, IReadOnlyCollection<Vector2Int> visible) =>
        Graphic.RefreshFloor(playerCell, facingDirection, discovered, visible);

    /// <summary>Rotates the map presentation without changing floor visibility or the player marker.</summary>
    public void SetVisualHeading(float clockwiseDegrees) => Graphic.SetFloorVisualHeading(clockwiseDegrees);

    public void ToggleMapSize()
    {
        var panel = (RectTransform)transform;
        var parent = panel.parent as RectTransform;
        if (!parent) return;
        if (!expanded)
        {
            savedAnchorMin = panel.anchorMin;
            savedAnchorMax = panel.anchorMax;
            savedPivot = panel.pivot;
            savedPosition = panel.anchoredPosition;
            savedSize = panel.sizeDelta;
            savedScale = panel.localScale;
            Vector2 size = panel.rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            panel.anchorMin = panel.anchorMax = panel.pivot = Vector2.one * .5f;
            panel.anchoredPosition = Vector2.zero;
            panel.sizeDelta = size;
            float fit = .9f * Mathf.Min(parent.rect.width / size.x, parent.rect.height / size.y);
            panel.localScale = new Vector3(fit, fit, savedScale.z);
        }
        else
        {
            panel.anchorMin = savedAnchorMin;
            panel.anchorMax = savedAnchorMax;
            panel.pivot = savedPivot;
            panel.sizeDelta = savedSize;
            panel.anchoredPosition = savedPosition;
            panel.localScale = savedScale;
        }
        expanded = !expanded;
        Graphic.SetFloorOverview(expanded);
    }

    public void SetShowAll(bool value)
    {
        Graphic.SetShowFloorAll(value);
        showAll = value;
    }
}
