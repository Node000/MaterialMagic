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
	private void OnBattleEnemyAdded(EnemyModel enemy)
    {
        if (enemy == null || enemyModels.Contains(enemy))
            return;

        enemyModels.Add(enemy);
        if (recordingBattleResolution)
        {
            enemy.BuffAdded -= HandleEnemyBuffAdded;
            enemy.BuffAdded += HandleEnemyBuffAdded;
            return;
        }
        if (deferEnemyViewCreation || (Object)enemyArea == (Object)null || (Object)enemyViewPrefab == (Object)null)
            return;

        CreateEnemyView(enemy, enemyViewStates.Count, enemyModels.Count);
        LayoutEnemyViews();
        RefreshEnemyUI((RectTransform)null, true);
    }

    private void ClearEnemyViews()
    {
        for (int i = 0; i < enemyViewStates.Count; i++)
        {
            EnemyViewState state = enemyViewStates[i];
            Tween healthNumberTween = state.healthNumberTween;
            if (healthNumberTween != null)
                TweenExtensions.Kill(healthNumberTween, false);
            ReleaseEnemyView(state);
        }
        enemyViewStates.Clear();
        enemyModel = null;
        enemyViewRect = null;
        enemyHealthFill = null;
        enemyIntentIcon = null;
        enemyBodyImage = null;
    }

    private void ReleaseEnemyView(EnemyViewState state)
    {
        if (state == null || (Object)state.viewRect == (Object)null)
            return;

        state.viewRect.DOKill(false);
        if ((Object)state.buffRoot != (Object)null)
        {
            BuffSlotView[] buffSlots = state.buffRoot.GetComponentsInChildren<BuffSlotView>(true);
            for (int i = 0; i < buffSlots.Length; i++)
            {
                buffSlots[i].ResetBinding();
                buffSlots[i].gameObject.SetActive(false);
            }
        }
        state.viewRect.gameObject.SetActive(false);
        if (!enemyViewPool.Contains(state.viewRect))
            enemyViewPool.Add(state.viewRect);
    }

    private RectTransform GetEnemyViewFromPool()
    {
        for (int i = enemyViewPool.Count - 1; i >= 0; i--)
        {
            RectTransform pooled = enemyViewPool[i];
            enemyViewPool.RemoveAt(i);
            if ((Object)pooled != (Object)null)
            {
                pooled.SetParent(enemyArea, false);
                return pooled;
            }
        }
        return Object.Instantiate<RectTransform>(enemyViewPrefab, (Transform)enemyArea);
    }

    private void LayoutEnemyViews()
    {
        int visibleCount = 0;
        int automaticPositionCount = 0;
        for (int i = 0; i < enemyViewStates.Count; i++)
        {
            EnemyViewState state = enemyViewStates[i];
            if (state == null || (Object)state.viewRect == (Object)null || !((Component)state.viewRect).gameObject.activeSelf)
                continue;

            visibleCount++;
            if (state.model == null || !state.model.HasSpawnPosition)
                automaticPositionCount++;
        }

        int automaticPositionIndex = 0;
        for (int i = 0; i < enemyViewStates.Count; i++)
        {
            EnemyViewState state = enemyViewStates[i];
            if (state == null || (Object)state.viewRect == (Object)null || !((Component)state.viewRect).gameObject.activeSelf)
                continue;

            if (state.model != null && state.model.HasSpawnPosition)
            {
                state.viewRect.anchoredPosition = new Vector2(state.model.SpawnPositionX, state.model.SpawnPositionY);
            }
            else
            {
                state.viewRect.anchoredPosition = new Vector2(((float)automaticPositionIndex - (float)(automaticPositionCount - 1) * 0.5f) * 250f, 0f);
                automaticPositionIndex++;
            }
			((Transform)state.viewRect).localScale = GetEnemyViewScale(state.model, visibleCount);
			JuicyMotion motion = ((Component)state.viewRect).GetComponent<JuicyMotion>();
			if ((Object)motion != (Object)null)
				motion.SetBaseScale(((Transform)state.viewRect).localScale, applyImmediately: true);

        }
    }

    private Vector3 GetEnemyViewScale(EnemyModel model, int visibleCount)
    {
        float scale = visibleCount >= 3 ? 0.88f : 1f;
        if (model != null && model.IsMinion)
            scale *= 0.6f;
        return Vector3.one * scale;
    }

	private void CreateEnemyViews()
	{
		//IL_0006: Unknown result type (might be due to invalid IL or missing references)
		//IL_0011: Expected O, but got Unknown
		//IL_001c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0027: Expected O, but got Unknown
		//IL_004a: Unknown result type (might be due to invalid IL or missing references)
		//IL_0054: Expected O, but got Unknown
		if (!((Object)enemyArea == (Object)null) && !((Object)enemyViewPrefab == (Object)null))
		{
            ClearEnemyViews();
			int count = enemyModels.Count;
			for (int i = 0; i < count; i++)
			{
				CreateEnemyView(enemyModels[i], i, count);
			}
			enemyModel = GetFirstAliveEnemy();
            LayoutEnemyViews();
			RefreshEnemyUI((RectTransform)null, true);
		}
	}

	private void CreateEnemyView(EnemyModel model, int index, int count)
	{
		//IL_000c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0016: Expected O, but got Unknown
		//IL_0024: Unknown result type (might be due to invalid IL or missing references)
		//IL_002e: Expected O, but got Unknown
		//IL_0047: Unknown result type (might be due to invalid IL or missing references)
		//IL_005d: Unknown result type (might be due to invalid IL or missing references)
		//IL_0067: Unknown result type (might be due to invalid IL or missing references)
		//IL_0056: Unknown result type (might be due to invalid IL or missing references)
		//IL_0106: Unknown result type (might be due to invalid IL or missing references)
		//IL_0111: Expected O, but got Unknown
		//IL_0191: Unknown result type (might be due to invalid IL or missing references)
		//IL_0196: Unknown result type (might be due to invalid IL or missing references)
		//IL_01ed: Unknown result type (might be due to invalid IL or missing references)
		//IL_01f8: Expected O, but got Unknown
		//IL_0228: Unknown result type (might be due to invalid IL or missing references)
		//IL_0153: Unknown result type (might be due to invalid IL or missing references)
		//IL_0158: Unknown result type (might be due to invalid IL or missing references)
		//IL_0142: Unknown result type (might be due to invalid IL or missing references)
			RectTransform val = GetEnemyViewFromPool();
			((Component)val).gameObject.SetActive(true);

        AddJuicyMotion((Transform)val);
        JuicyMotion enemyMotion = ((Component)val).GetComponent<JuicyMotion>();
        if ((Object)enemyMotion != (Object)null)
            enemyMotion.SetHoverTiltAngle(0f);
		val.anchoredPosition = model.HasSpawnPosition
			? new Vector2(model.SpawnPositionX, model.SpawnPositionY)
			: new Vector2(((float)index - (float)(count - 1) * 0.5f) * 250f, 0f);
		((Transform)val).localScale = GetEnemyViewScale(model, count);
		if ((Object)enemyMotion != (Object)null)
			enemyMotion.SetBaseScale(((Transform)val).localScale, applyImmediately: true);
		EnemyViewState enemyViewState = new EnemyViewState();
		enemyViewState.model = model;
		enemyViewState.viewRect = val;
        enemyViewState.viewUI = ((Component)val).GetComponent<EnemyViewUI>();
        if ((Object)enemyViewState.viewUI != (Object)null)
        {
            enemyViewState.viewUI.CacheMissingReferences();
            enemyViewState.motionRoot = enemyViewState.viewUI.MotionRoot;
            enemyViewState.nameText = enemyViewState.viewUI.NameText;
            enemyViewState.healthFill = enemyViewState.viewUI.HealthFill;
            enemyViewState.healthBufferFill = enemyViewState.viewUI.HealthBufferFill;
            enemyViewState.shieldFill = enemyViewState.viewUI.ShieldFill;
	            enemyViewState.healthText = enemyViewState.viewUI.HealthText;
	            enemyViewState.shieldText = enemyViewState.viewUI.ShieldText;
	            enemyViewState.bodyImage = enemyViewState.viewUI.BodyImage;

            enemyViewState.focusMarker = enemyViewState.viewUI.FocusMarker;
		    enemyViewState.buffRoot = enemyViewState.viewUI.BuffRoot;
		    enemyViewState.buffPopupEffect = enemyViewState.viewUI.BuffPopupEffect;
		    enemyViewState.intentRoot = enemyViewState.viewUI.IntentRoot;

        }
		Image[] componentsInChildren = ((Component)val).GetComponentsInChildren<Image>(true);
		for (int i = 0; i < componentsInChildren.Length; i++)
		{
			if (((Object)componentsInChildren[i]).name == "HealthFill" && (Object)enemyViewState.healthFill == (Object)null)
			{
				enemyViewState.healthFill = componentsInChildren[i];
			}
			else if (((Object)componentsInChildren[i]).name == "IntentIcon" && (Object)enemyViewState.intentIcon == (Object)null)
			{
				enemyViewState.intentIcon = componentsInChildren[i];
			}
			else if (((Object)componentsInChildren[i]).name == "Body" && (Object)enemyViewState.bodyImage == (Object)null)
			{
				enemyViewState.bodyImage = componentsInChildren[i];
			}
		}
			if ((Object)enemyViewState.bodyImage != (Object)null)
			{
				EnemySpriteAnimatorUI bodyAnimator = (Object)enemyViewState.viewUI != (Object)null ? enemyViewState.viewUI.BodyAnimator : null;
            if ((Object)bodyAnimator == (Object)null)
                bodyAnimator = ((Component)enemyViewState.bodyImage).GetComponent<EnemySpriteAnimatorUI>();
			if ((Object)bodyAnimator == (Object)null)
				bodyAnimator = ((Component)enemyViewState.bodyImage).gameObject.AddComponent<EnemySpriteAnimatorUI>();

			bodyAnimator.Bind(model.Data, model.MaxHealth);
			enemyViewState.bodyBaseColor = enemyViewState.bodyImage.color;
		}
		enemyModel = model;
		enemyViewRect = val;
		enemyHealthFill = enemyViewState.healthFill;
		enemyHealthBufferFill = enemyViewState.healthBufferFill;
		enemyShieldFill = enemyViewState.shieldFill;
			enemyHealthText = enemyViewState.healthText;
			enemyShieldText = enemyViewState.shieldText;
			enemyIntentIcon = enemyViewState.intentIcon;

		enemyBodyImage = enemyViewState.bodyImage;
		enemyBodyBaseColor = enemyViewState.bodyBaseColor;
		EnsureEnemyIntentView(val);
		enemyViewState.intentIcon = enemyIntentIcon;
		CreateEnemyHealthView(val, model.Data, (Object)enemyViewState.viewUI != (Object)null);
		if ((Object)enemyHealthBufferFill != (Object)null)
			enemyViewState.healthBufferFill = enemyHealthBufferFill;
		if ((Object)enemyShieldFill != (Object)null)
			enemyViewState.shieldFill = enemyShieldFill;
	        if ((Object)enemyHealthText != (Object)null)
	            enemyViewState.healthText = enemyHealthText;
			if ((Object)enemyShieldText != (Object)null)
				enemyViewState.shieldText = enemyShieldText;
		        enemyViewState.displayedHealth = Mathf.Max(0, model.CurrentHealth);


		EnemyViewClickHandler enemyViewClickHandler = ((Component)val).GetComponent<EnemyViewClickHandler>();
		if ((Object)enemyViewClickHandler == (Object)null)
		{
			enemyViewClickHandler = ((Component)val).gameObject.AddComponent<EnemyViewClickHandler>();
		}
		enemyViewClickHandler.Bind(this, model);
		if ((Object)enemyViewState.focusMarker == (Object)null)
			enemyViewState.focusMarker = EnsureFocusMarker(val);
		if ((Object)enemyViewState.buffRoot == (Object)null)
			enemyViewState.buffRoot = EnsureBuffRoot(val, new Vector2(0f, -82f));
        if ((Object)enemyViewState.viewUI != (Object)null)
            enemyViewState.viewUI.ApplyDataLayout(model.Data, model.MaxHealth);
				CacheEnemyIntentViews(enemyViewState);
				RebuildEnemyIntentViews(enemyViewState);
				BindEnemyBuffPopup(enemyViewState);
				enemyViewStates.Add(enemyViewState);


	}
}
