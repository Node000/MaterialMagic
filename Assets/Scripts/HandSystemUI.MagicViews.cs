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
	private void CreateMagicViews()
	{
		if ((Object)magicBookArea == (Object)null)
			return;

		if (magicDragActive)
			return;

		ReleaseMagicSlotHoverRaise();
		MagicItemView[] componentsInChildren = ((Component)magicBookArea).GetComponentsInChildren<MagicItemView>(true);
		if (componentsInChildren.Length == 0)
			return;

			int slotLimit = externalSecondFloorBattleHost ? baseMagicSlotCount : DifficultyUpgradeSystem.ModifyMagicSlotCount(baseMagicSlotCount);
		EnsureMagicSlotCapacity(slotLimit);
		HideLegacyMagicSlotShells();
		bool fixedSlots = UsesFixedMagicSlots;
		if (!fixedSlots) playerState?.NormalizeMagicSlots(slotLimit);
		componentsInChildren = ((Component)magicBookArea).GetComponentsInChildren<MagicItemView>(true);

		int magicCount = playerState != null ? playerState.MagicBook.Count : 0;
        MagicBookRowLayout rowLayout = magicBookArea.GetComponent<MagicBookRowLayout>();
        MagicBookCurveLayout curveLayout = magicBookArea.GetComponent<MagicBookCurveLayout>();
        int visibleSlotCount = Mathf.Min(componentsInChildren.Length, fixedSlots ? slotLimit : magicCount);
        playerState?.SetMagicSlotLayout(visibleSlotCount, rowLayout != null ? rowLayout.RowCount : curveLayout != null ? 1 : 0);
		magicViews.Clear();
		for (int i = 0; i < componentsInChildren.Length; i++)
		{
			bool visibleSlot = i < (fixedSlots ? slotLimit : magicCount);
			MagicItemView view = componentsInChildren[i];
			view.SetRaiseToFrontOnHover(!fixedSlots);
			view.gameObject.SetActive(visibleSlot);
			if (!visibleSlot)
				continue;

			AddJuicyMotion(view.transform);
			MagicSlotClickHandler clickHandler = view.GetComponent<MagicSlotClickHandler>();
			if (clickHandler == null)
				clickHandler = view.gameObject.AddComponent<MagicSlotClickHandler>();
			clickHandler.Bind(this, i);
			view.SetSlotIndex(i);
			view.Bind(playerState?.GetItemByIndex(i), playerState);
			magicViews.Add(view);
		}

		magicBookArea.GetComponent<MagicBookAutoSpacing>()?.RefreshSpacing();
		if (curveLayout != null)
			curveLayout.RefreshLayoutAnimated();

		// 移动端的行式道具栏（MagicBookRowLayout）按槽位编号摆位，重建槽位后立即重排一次。
		if (rowLayout != null)
			rowLayout.RefreshLayoutImmediate();

		// 圆弧排布完成后再补回提层，否则布局会把提层后的顺序当成真实槽位顺序。
		ReapplyMagicSlotHoverRaise();
        if (!recordingBattleResolution && committedTurn == null && playerState != null)
            CaptureMagicReadingOrder();
	}

	/// <summary>
	/// 释放道具栏槽位的 Hover 提层。圆弧布局与“槽位壳↔槽位索引”绑定都按子物体顺序读取，
	/// 所以任何按顺序读取或重建子物体的流程（绑定、重排、飞入动画）前都要先还原真实顺序。
	/// </summary>
	private void ReleaseMagicSlotHoverRaise()
	{
		if ((Object)magicBookArea == (Object)null)
			return;

		MagicItemView[] views = ((Component)magicBookArea).GetComponentsInChildren<MagicItemView>(true);
		for (int i = 0; i < views.Length; i++)
		{
			if (views[i] != null)
				views[i].ReleaseHoverRaise();
		}
	}

	/// <summary>
	/// 重建后补回提层：指针仍停在某个槽位上时把它重新提到同级最后。
	/// 必须在圆弧排布之后调用，避免布局把提层顺序当成真实槽位顺序。
	/// </summary>
	private void ReapplyMagicSlotHoverRaise()
	{
		if ((Object)magicBookArea == (Object)null)
			return;

		MagicItemView[] views = ((Component)magicBookArea).GetComponentsInChildren<MagicItemView>(true);
		for (int i = 0; i < views.Length; i++)
		{
			if (views[i] != null)
				views[i].ReapplyHoverRaiseIfHovering();
		}
	}

	/// <summary>
	/// 隐藏道具栏下残留的槽位壳（名字带 MagicSlot 但没有 MagicItemView 的旧副本），
	/// 避免它们自带的黑色弹簧线框叠在真实槽位上方。
	/// </summary>
	private void HideLegacyMagicSlotShells()
	{
		if ((Object)magicBookArea == (Object)null)
			return;

		for (int i = 0; i < magicBookArea.childCount; i++)
		{
			Transform child = magicBookArea.GetChild(i);
			if (child == null || !child.name.StartsWith("MagicSlot"))
				continue;
			if (child.GetComponent<MagicItemView>() != null)
				continue;

			child.gameObject.SetActive(false);
			Graphic[] graphics = child.GetComponentsInChildren<Graphic>(true);
			for (int g = 0; g < graphics.Length; g++)
				graphics[g].enabled = false;
		}
	}

	private void EnsureMagicSlotCapacity(int slotCount)
	{
		if ((Object)magicSlotPrefab == (Object)null)
			return;

		for (int i = magicBookArea.GetComponentsInChildren<MagicItemView>(true).Length; i < slotCount; i++)
		{
			RectTransform slot = Object.Instantiate(magicSlotPrefab, magicBookArea);
			slot.name = magicSlotPrefab.name;
			slot.gameObject.SetActive(true);
		}
	}

    private readonly List<JuicyMotion> pausedDragMotions = new List<JuicyMotion>();

    public bool BeginMagicBookDrag(int fromSlotIndex, RectTransform slotRect, PointerEventData eventData)
    {
        if (!CanBeginMagicBookReorder || slotRect == null || playerState == null || magicDragActive || !IsMagicSlotOccupied(fromSlotIndex))
            return false;

        ReleaseMagicSlotHoverRaise();
        HideMagicSellPopup();
        magicDragActive = true;
        magicDragFromIndex = fromSlotIndex;
        magicDragPreviewIndex = fromSlotIndex;
        magicDraggedRect = slotRect;

        if (UsesFixedMagicSlots)
        {
            RectTransform dragRoot = magicBookArea.GetComponentInParent<Canvas>()?.rootCanvas.transform as RectTransform;
            if (dragRoot == null || eventData == null)
            {
                EndMagicBookDrag(null);
                return false;
            }
            fixedMagicDragGhost = Object.Instantiate(slotRect, dragRoot);
            fixedMagicDragGhost.SetAsLastSibling();
            fixedMagicDragGhost.position = slotRect.position;
            fixedMagicDragGhost.rotation = slotRect.rotation;
            fixedMagicDragGhost.localScale = GetScaleRelativeToParent(slotRect, dragRoot);
            fixedMagicDragGhost.sizeDelta = slotRect.rect.size;
            fixedMagicDragGhost.GetComponent<MagicItemView>().Bind(playerState.GetItemByIndex(fromSlotIndex), playerState);
            UIManager.RemoveJuicyMotion(fixedMagicDragGhost);
            DisableGraphicRaycasts(fixedMagicDragGhost);
            // Leave the empty shell visible at the source while the copy follows the pointer.
            slotRect.GetComponent<MagicItemView>().Bind(null);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(dragRoot, eventData.position, GetMagicDragCamera(eventData), out Vector2 pointer);
            magicDragLocalOffset = (Vector2)dragRoot.InverseTransformPoint(slotRect.position) - pointer;
            return true;
        }

        foreach (var view in magicViews)
        {
            if (view == null) continue;
            view.SetRaiseToFrontOnHover(false);
            if (view.TryGetComponent(out JuicyMotion motion) && motion.enabled)
            {
                pausedDragMotions.Add(motion);
                motion.enabled = false;
            }
        }
        EnsureMagicDragPlaceholder(slotRect);
        magicDragPlaceholder.gameObject.SetActive(true);

        Camera camera = GetMagicDragCamera(eventData);
        Vector2 pressPosition = eventData != null ? eventData.pressPosition : Vector2.zero;
        Vector2 pressLocal = Vector2.zero;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(magicBookArea, pressPosition, camera, out pressLocal);
        magicDragLocalOffset = slotRect.anchoredPosition - pressLocal;

        slotRect.DOKill(false);
        slotRect.SetAsLastSibling();
        RefreshMagicBookDragVisual();
        return true;
    }

    public void MoveMagicBookDrag(PointerEventData eventData)
    {
        if (!magicDragActive || magicDraggedRect == null || eventData == null || magicBookArea == null)
            return;

        if (fixedMagicDragGhost != null)
        {
            var root = (RectTransform)fixedMagicDragGhost.parent;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(root, eventData.position, GetMagicDragCamera(eventData), out Vector2 pointer))
                fixedMagicDragGhost.position = root.TransformPoint(pointer + magicDragLocalOffset);
            return;
        }
        Vector2 localPoint;
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(magicBookArea, eventData.position, GetMagicDragCamera(eventData), out localPoint))
        {
            MagicBookCurveLayout curve = magicBookArea.GetComponent<MagicBookCurveLayout>();
            if (curve != null)
            {
                // 拖拽只把鼠标的 X 喂给道具栏，位置/旋转/缩放由曲线布局算出，让道具保持沿曲线移动。
                float dragX = localPoint.x + magicDragLocalOffset.x;
                curve.ComputeCurvePoseAtX(Mathf.Max(1, magicViews.Count), dragX, out Vector2 pose, out float rotDeg, out float slotScale);
                magicDraggedRect.anchoredPosition = pose;
                magicDraggedRect.localEulerAngles = new Vector3(0f, 0f, rotDeg);
                magicDraggedRect.localScale = new Vector3(slotScale * 1.12f, slotScale * 1.12f, 1f);
            }
            else
            {
                magicDraggedRect.anchoredPosition = localPoint + magicDragLocalOffset;
                magicDraggedRect.localEulerAngles = Vector3.zero;
                magicDraggedRect.localScale = new Vector3(1.12f, 1.12f, 1f);
            }
        }

        int target = GetMagicBookDropPreviewIndex(eventData);
        if (target != magicDragPreviewIndex)
        {
            magicDragPreviewIndex = target;
            RefreshMagicBookDragVisual();
        }
    }

    public void EndMagicBookDrag(PointerEventData eventData)
    {
        if (!magicDragActive)
            return;

        int fromIndex = magicDragFromIndex;
        bool fixedSlots = UsesFixedMagicSlots;
        int targetIndex = eventData == null ? -1 : GetMagicBookDropPreviewIndex(eventData);
        foreach (var motion in pausedDragMotions)
            if (motion != null) motion.enabled = true;
        pausedDragMotions.Clear();
        if (fixedMagicDragGhost != null) Object.Destroy(fixedMagicDragGhost.gameObject);
        fixedMagicDragGhost = null;
        bool commit = fromIndex >= 0 && targetIndex >= 0 && targetIndex != fromIndex && playerState != null;

        magicDragActive = false;
        magicDragFromIndex = -1;
        magicDragPreviewIndex = -1;
        magicDraggedRect = null;
        HideMagicDragPlaceholder();

        if (commit)
        {
            int visualCount = MagicSlotViewCount;
            commit = TryReorderMagicCommand(fromIndex, targetIndex, visualCount);
        }

        if (!fixedSlots) SyncMagicViewSiblingOrder();
        CreateMagicViews();
        RefreshStaticUI();
        if (commit)
            SaveRunProgressForce();
    }

    private void EnsureMagicDragPlaceholder(RectTransform reference)
    {
        if (magicDragPlaceholder != null)
            return;
        if (magicBookArea == null)
            return;

        GameObject obj = new GameObject("MagicDragPlaceholder", typeof(RectTransform), typeof(CanvasRenderer), typeof(UnityEngine.UI.Image));
        obj.transform.SetParent(magicBookArea, false);
        magicDragPlaceholder = obj.transform as RectTransform;
        UnityEngine.UI.Image image = obj.GetComponent<UnityEngine.UI.Image>();
        image.raycastTarget = false;
        image.enabled = false;
        magicDragPlaceholder.sizeDelta = reference != null ? reference.sizeDelta : new Vector2(224f, 112f);
        magicDragPlaceholder.localScale = Vector3.one;
    }

    private void HideMagicDragPlaceholder()
    {
        if (magicDragPlaceholder != null)
            magicDragPlaceholder.gameObject.SetActive(false);
    }

    private void RefreshMagicBookDragVisual()
    {
        if (!magicDragActive || magicBookArea == null || playerState == null)
            return;

        MagicBookCurveLayout curve = magicBookArea.GetComponent<MagicBookCurveLayout>();
        if (curve == null || magicDragPlaceholder == null)
            return;

        magicDragOrdered.Clear();
        int visibleCount = 0;
        for (int i = 0; i < magicViews.Count; i++)
        {
            MagicItemView view = magicViews[i];
            if (view == null || view.transform == magicDraggedRect)
                continue;
            magicDragOrdered.Add(view.transform as RectTransform);
            visibleCount++;
        }

        int insertIndex = Mathf.Clamp(magicDragPreviewIndex, 0, visibleCount);
        magicDragOrdered.Insert(insertIndex, magicDragPlaceholder);
        curve.ArrangeSlots(magicDragOrdered);
    }

    private int GetMagicBookDropPreviewIndex(PointerEventData eventData)
    {
        if (magicBookArea == null || eventData == null || playerState == null)
            return -1;

        Vector2 localPoint;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(magicBookArea, eventData.position, GetMagicDragCamera(eventData), out localPoint))
            return -1;

        if (UsesFixedMagicSlots)
        {
            Camera camera = GetMagicDragCamera(eventData);
            foreach (MagicItemView slot in magicViews)
                if (slot != null && slot.transform is RectTransform rect && RectTransformUtility.RectangleContainsScreenPoint(rect, eventData.position, camera))
                    return slot.GetSlotIndex();
            return -1;
        }

        if (magicBookArea.TryGetComponent(out MagicBookCurveLayout curve))
            return curve.GetInsertionIndex(localPoint.x + magicDragLocalOffset.x, magicViews.Count, magicDragPreviewIndex);

        // 落点按道具栏的视觉阅读顺序判定（行从上到下、行内从左到右），
        // 否则移动端 2 列网格里只能比较 x，拖到左列会被算成最后一个槽位。
        magicSlotPositions.Clear();
        for (int i = 0; i < magicViews.Count; i++)
        {
            RectTransform rect = magicViews[i] != null ? magicViews[i].transform as RectTransform : null;
            magicSlotPositions.Add(rect != null ? rect.anchoredPosition : localPoint);
        }

        MagicBookVisualOrder.ComputeRanks(magicBookArea, magicSlotPositions, magicSlotVisualRanks);
        return MagicBookVisualOrder.ComputeDropTargetIndex(magicSlotPositions, magicDragFromIndex, localPoint, magicSlotVisualRanks);
    }

    private Camera GetMagicDragCamera(PointerEventData eventData)
    {
        return GetQueueDropEventCamera(eventData);
    }

    private void SyncMagicViewSiblingOrder()
    {
        if (magicBookArea == null)
            return;

        ReleaseMagicSlotHoverRaise();
        MagicItemView[] views = magicBookArea.GetComponentsInChildren<MagicItemView>(true);
        for (int i = 0; i < views.Length; i++)
        {
            MagicItemView view = views[i];
            if (view == null || view.Magic == null)
                continue;

            int slotIndex = view.Magic.SlotIndex;
            if (slotIndex >= 0)
                view.transform.SetSiblingIndex(slotIndex);
        }
    }
}
