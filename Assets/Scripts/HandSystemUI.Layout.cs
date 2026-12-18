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
	private void UpdateLayout(bool instant = false, IReadOnlyDictionary<MaterialModel, float> handEntryDelays = null)
		{
            LayoutArea(presentationState != null ? new List<MaterialModel>(presentationState.Hand) : playerState.Hand, handArea, playZone: false, instant, handEntryDelays);
            LayoutArea(presentationState != null ? new List<MaterialModel>(presentationState.PlayZone) : playerState.PlayZone, playArea, playZone: true, instant);
	}

	private void LayoutArea(List<MaterialModel> cards, RectTransform area, bool playZone, bool instant, IReadOnlyDictionary<MaterialModel, float> entryDelays = null)
	{
        if (cards == null || area == null)
            return;

        int visibleCount = CountLayoutCards(cards);
        bool previewForArea = dragPreviewActive && dragPreviewTargetIsPlayZone == playZone;
        int layoutCount = visibleCount + (previewForArea ? 1 : 0);
        if (layoutCount <= 0)
            return;

        float spacing = GetLayoutSpacing(cards, area, playZone, layoutCount);
        float minX = layoutCount > 1 ? -spacing * (layoutCount - 1) * 0.5f : 0f;
        int hoverIndex = previewForArea ? -1 : GetLayoutHoverIndex(cards);
        int previewIndex = previewForArea ? Mathf.Clamp(dragPreviewIndex, 0, visibleCount) : -1;
        int spreadCenterIndex = previewForArea ? previewIndex : hoverIndex;
        BattleInputConfig inputConfig = GetBattleInputConfig();
        CardWaveHoverConfig waveConfig = cardWaveHoverConfig;
        float spreadExtraSpacing = inputConfig.CardQueueSpreadExtraSpacing;
        float spreadFalloffPower = inputConfig.CardQueueSpreadFalloffPower;
        float hoverYOffset = waveConfig != null ? waveConfig.HoverYOffset : 32f;
        int visualIndex = 0;
        Vector2 position = default(Vector2);

		for (int i = 0; i < cards.Count; i++)
		{
            MaterialModel card = cards[i];
            if (IsCardExcludedFromLayout(card))
                continue;

            int layoutIndex = visualIndex;
            if (previewForArea && layoutIndex >= previewIndex)
                layoutIndex++;
            visualIndex++;

			HandCardView handCardView = FindView(card);
			if (!((Object)handCardView == (Object)null))
			{
				if ((Object)((Transform)handCardView.RectTransform).parent != (Object)area)
				{
					((Transform)handCardView.RectTransform).SetParent((Transform)area, true);
				}
	                float x = minX + spacing * layoutIndex + GetQueueSpreadOffset(layoutIndex, spreadCenterIndex, spreadExtraSpacing, spreadFalloffPower);
	                float y = GetLayoutY(playZone) + (layoutIndex == hoverIndex ? hoverYOffset : 0f);

				position = new Vector2(x, y);
				handCardView.SetInPlayZone(playZone);
                if (instant)
                {
                    ((Transform)handCardView.RectTransform).SetParent((Transform)area, false);
                    SetCardLayoutPosition(handCardView.RectTransform, position, playZone);
					handCardView.SetBaseRotation(0f, instant: true);
                    // 瞬发布局没有补间机会，被打断的中间缩放直接归位。
                    Vector3 instantScale = ((Transform)handCardView.RectTransform).localScale;
                    if (instantScale.x < 0.999f || instantScale.y < 0.999f)
                        ((Transform)handCardView.RectTransform).localScale = Vector3.one;
                }
                else
                {
                    bool animateFromExistingView = (Object)((Transform)handCardView.RectTransform).parent == (Object)area && !newCardViews.Remove(handCardView);
                    float drawDelay = 0f;
                    if (!animateFromExistingView)
                    {
                        // 抽取/入列：从左到右逐张启动，间隔 min(0.1, 1/数量)。
						float step = Mathf.Min(0.1f, 1f / Mathf.Max(1, layoutCount));
                        drawDelay = entryDelays != null && entryDelays.TryGetValue(card, out float batchDelay) ? batchDelay : layoutIndex * step;
                    }
                    AnimateCardToLayoutTarget(handCardView, area, position, playZone, animateFromExistingView, drawDelay, !animateFromExistingView);
                }
			}
		}
		}

    private float GetLayoutHoverScale()
    {
        return cardWaveHoverConfig != null ? cardWaveHoverConfig.HoverScale : 1.18f;
    }

    private float GetQueueSpreadOffset(int layoutIndex, int centerIndex, float maxExtraSpacing, float falloffPower)
    {
        if (centerIndex < 0 || layoutIndex == centerIndex || maxExtraSpacing <= 0f)
            return 0f;

        int signedDistance = layoutIndex - centerIndex;
        float distance = Mathf.Abs(signedDistance);
        if (distance <= 0f)
            return 0f;

        float power = Mathf.Max(0f, falloffPower);
        float strength = 1f / Mathf.Pow(distance, power);
        return Mathf.Sign(signedDistance) * maxExtraSpacing * strength;
    }

    private int CountLayoutCards(List<MaterialModel> cards)

    {
        if (cards == null)
            return 0;

        int count = 0;
        for (int i = 0; i < cards.Count; i++)
        {
            if (!IsCardExcludedFromLayout(cards[i]))
                count++;
        }
        return count;
    }

    private bool IsCardExcludedFromLayout(MaterialModel card)
    {
        return cardDragActive && card != null && card == draggedCard;
    }

    private int GetLayoutHoverIndex(List<MaterialModel> cards)
    {
        if (cardDragActive || layoutHoverCardView == null || cards == null)
            return -1;

        int visualIndex = 0;
        for (int i = 0; i < cards.Count; i++)
        {
            if (IsCardExcludedFromLayout(cards[i]))
                continue;

            if (cards[i] == layoutHoverCardView.Card)
                return visualIndex;
            visualIndex++;
        }
        return -1;
    }



	private float GetLayoutSpacing(List<MaterialModel> cards, RectTransform area, bool playZone, int count)
    {
        float preferredSpacing = playZone ? playCardSpacing : cardSpacing;
        if (count <= 1 || area == null)
            return preferredSpacing;

        float cardWidth = 0f;
        for (int i = 0; cards != null && i < cards.Count; i++)
        {
            HandCardView view = FindView(cards[i]);
            if (view != null)
            {
                cardWidth = view.RectTransform.rect.width;
                if (cardWidth > 0f)
                    break;
            }
        }
        if (cardWidth <= 0f && cardPrefab != null)
            cardWidth = cardPrefab.rect.width;
        if (cardWidth <= 0f)
            return preferredSpacing;

        float availableSpacingWidth = Mathf.Max(0f, area.rect.width - cardWidth);
        return Mathf.Min(preferredSpacing, availableSpacingWidth / (count - 1));
    }

	private float GetLayoutY(bool playZone)
    {
        return playZone ? playLayoutY : handLayoutY;
    }

    private float GetLayoutZ(bool playZone)
    {
        return playZone ? playLayoutZ : handLayoutZ;
    }

	private void AnimateCardToLayoutTarget(HandCardView view, RectTransform targetParent, Vector2 targetAnchoredPosition, bool playZone, bool animateFromExistingView, float delay = 0f, bool createFromZero = false)
	{
		Vector3 position = ((Transform)view.RectTransform).position;
		Quaternion rotation = ((Transform)view.RectTransform).rotation;

        ShortcutExtensions.DOKill((Transform)view.RectTransform, false);


        if (!animateFromExistingView)
        {
            ((Transform)view.RectTransform).SetParent((Transform)targetParent, true);
            ((Transform)view.RectTransform).position = position;
            ((Transform)view.RectTransform).rotation = rotation;
        }

        Vector3 targetLocalPosition = GetCardLayoutLocalPosition(view.RectTransform, targetAnchoredPosition, playZone);
        Vector3 baseScale = ((Transform)view.RectTransform).localScale;
        // 入场缩放动画（0 → 完整缩放）会被后续布局刷新或拖拽的 DOKill 打断，停在中间的小缩放上；
        // 旧的“仅当缩放≈0 才补”判不到这种中间值，于是牌就永远保持很小，直到 hover 触发 PlayFeedback。
        // 这里把任何未达到完整缩放的牌也补一次收敛（hover 的放大值 >1 不受影响）。
        bool incompleteScale = baseScale.x < 0.999f || baseScale.y < 0.999f;
        bool restoreFromZero = createFromZero || incompleteScale;
        if (restoreFromZero)
            baseScale = Vector3.one;
        if (createFromZero)
            ((Transform)view.RectTransform).localScale = Vector3.zero;

        Sequence sequence = DOTween.Sequence();
        if (delay > 0f)
            sequence.AppendInterval(delay);
        // 结算段“移动”速度：卡牌位移/旋转/入场缩放的时长同样按结算速度倍率换算。
        float moveDuration = ResolveMotionDuration(layoutDuration);
        sequence.Append(ShortcutExtensions.DOLocalMove((Transform)view.RectTransform, targetLocalPosition, moveDuration, false).SetEase(layoutEase));
        sequence.Join(ShortcutExtensions.DOLocalRotate((Transform)view.RectTransform, Vector3.zero, moveDuration, (RotateMode)0).SetEase(layoutEase));
        if (restoreFromZero)
            sequence.Join(ShortcutExtensions.DOScale((Transform)view.RectTransform, baseScale, moveDuration).SetEase(layoutEase));
        TweenSettingsExtensions.SetTarget<Sequence>(sequence, (object)view.RectTransform);
	}

    private Vector3 GetCardLayoutLocalPosition(RectTransform rectTransform, Vector2 targetAnchoredPosition, bool playZone)
    {
        Vector2 anchoredPosition = rectTransform.anchoredPosition;
        Vector3 localPosition = rectTransform.localPosition;
        SetCardLayoutPosition(rectTransform, targetAnchoredPosition, playZone);
        Vector3 targetLocalPosition = rectTransform.localPosition;
        rectTransform.anchoredPosition = anchoredPosition;
        rectTransform.localPosition = localPosition;
        return targetLocalPosition;
    }

    private void SetCardLayoutPosition(RectTransform rectTransform, Vector2 anchoredPosition, bool playZone)
    {
        rectTransform.anchoredPosition = anchoredPosition;
        Vector3 localPosition = rectTransform.localPosition;
        localPosition.z = GetLayoutZ(playZone);
        rectTransform.localPosition = localPosition;
    }

	private HandCardView FindView(MaterialModel card)
	{
		for (int i = 0; i < cardViews.Count; i++)
		{
			if (cardViews[i].Card == card)
			{
				return cardViews[i];
			}
		}
		return null;
	}
}
