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
	private void CreateParticleCaster()
	{
        Transform playerArea = ((Component)this).transform.Find("PlayerArea");
        Transform casterTransform = playerArea != null ? playerArea.Find("SpellParticleCaster") : null;
        CastParticleEffectCaster materialEffect = casterTransform != null ? casterTransform.GetComponent<CastParticleEffectCaster>() : null;
        if ((Object)materialEffect != (Object)null)
        {
            materialFillEffect = materialEffect;
            materialEffect.SetTestPlayback(playOnStart: false, loop: false);
        }

        Transform emitterTransform = playerArea != null ? playerArea.Find("PlayerCastAnimator/SpellParticleEmitter") : null;
        spellParticleEmitter = emitterTransform != null ? emitterTransform.GetComponent<RectTransform>() : null;
        CastParticleEffectPlayer castEffect = emitterTransform != null ? emitterTransform.GetComponent<CastParticleEffectPlayer>() : null;
        if ((Object)castEffect != (Object)null)
        {
            playerCastEffect = castEffect;
            castEffect.SetTestPlayback(playOnStart: false, loop: false);
        }
	}

	private void CreatePlayerCastAnimator()
	{
		Transform target = ((Component)this).transform.Find("PlayerArea/PlayerCastAnimator");
		if ((Object)(object)target == (Object)null)
			target = ((Component)this).transform.Find("PlayerCastAnimator");
		playerCastAnimator = ((Object)(object)target != (Object)null) ? ((Component)target).GetComponent<PlayerCastAnimatorUI>() : null;
		if (!((Object)playerCastAnimator == (Object)null))
		{
            playerCastAnimator.Initialize();
            playerCastAnimator.SetReleaseHandler(HandleCastReleaseFrame);
            RegisterPlayerAnimationHoverRelays();
            RefreshPlayerAnimationState();
        }
    }

    private void RegisterPlayerAnimationHoverRelays()
    {
        if ((Object)playerCastAnimator == (Object)null)
            return;

        if ((Object)endTurnButton != (Object)null)
            BindPlayerAnimationHoverRelay(((Component)endTurnButton).transform);
    }

    private void BindPlayerAnimationHoverRelay(Transform target)
    {
        if ((Object)target == (Object)null)
            return;

        PlayerAnimationHoverRelayUI relay = ((Component)target).GetComponent<PlayerAnimationHoverRelayUI>();
        if ((Object)relay == (Object)null)
            relay = ((Component)target).gameObject.AddComponent<PlayerAnimationHoverRelayUI>();
        relay.Bind(playerCastAnimator);
    }

    private void RefreshPlayerAnimationState()
    {
        if ((Object)playerCastAnimator == (Object)null)
            return;

        bool hasMaterialInPlayZone = presentationState != null ? presentationState.PlayZone.Count > 0 : playerState != null && playerState.PlayZone.Count > 0;
        playerCastAnimator.SetMagicSelectionActive(hasMaterialInPlayZone);
    }

	    private void OnPlayerBuffAdded(BuffEnum buffType, int stack)
	    {
	        if (stack <= 0)
	            return;
            if (recordingBattleResolution)
            {
                RuleExecutionScope.DeferFeedback(() => OnPlayerBuffAdded(buffType, stack));
                return;
            }

	        if ((Object)playerBuffPopupEffect == (Object)null)
	            playerBuffPopupEffect = ((Component)this).transform.Find("PlayerArea/PlayerCastAnimator/BuffEffectRoot")?.GetComponent<BuffPopupEffectController>();
	        if ((Object)playerBuffPopupEffect != (Object)null)
	            playerBuffPopupEffect.Play(buffType);

	        if (BuffModel.GetKind(buffType) != BuffKindEnum.DeBuff)
	            return;

	        if ((Object)playerCastAnimator == (Object)null)
	            CreatePlayerCastAnimator();
	        if ((Object)playerCastAnimator != (Object)null)
	            playerCastAnimator.PlayNegativeStatus();
	    }



	private void BindEnemyBuffPopup(EnemyViewState state)
	{
		if (state == null || state.model == null)
			return;

		state.model.BuffAdded -= HandleEnemyBuffAdded;
		state.model.BuffAdded += HandleEnemyBuffAdded;
	}

	private void HandleEnemyBuffAdded(EnemyModel enemy, BuffEnum buffType, int stack)
	{
		if (enemy == null || stack <= 0)
			return;
        if (recordingBattleResolution)
        {
            RuleExecutionScope.DeferFeedback(() => HandleEnemyBuffAdded(enemy, buffType, stack));
            return;
        }

		for (int i = 0; i < enemyViewStates.Count; i++)
		{
			EnemyViewState state = enemyViewStates[i];
			if (state == null || state.model != enemy)
				continue;

				if ((Object)state.buffPopupEffect == (Object)null)
					state.buffPopupEffect = state.viewUI != null ? state.viewUI.BuffPopupEffect : null;
				if ((Object)state.buffPopupEffect != (Object)null)
					state.buffPopupEffect.Play(buffType);
				if (buffType == BuffEnum.Arc)
					RefreshEnemyUI(state, true);
				return;
		}
	}

	private bool PlayPlayerCastAnimation()
	{
		if ((Object)playerCastAnimator == (Object)null)
			CreatePlayerCastAnimator();
		if ((Object)playerCastAnimator == (Object)null)
			return false;

		playerCastAnimator.PlayCast();
		return true;
	}

    private void PlayPlayerCastSwingSfx(int continuousCastCount)
    {
        if (AudioManager.Instance == null)
            return;

        if (continuousCastCount <= 0)
            continuousCastCount = PresentedComboCount + 1;

        float pitch = playerCastSwingPitchBase + Mathf.Max(0, continuousCastCount - 1) * playerCastSwingPitchIncrease;
        pitch = Mathf.Min(pitch, playerCastSwingPitchMax);
        AudioManager.Instance.PlaySfx(GameSfxId.HitPitch, pitch);
    }

	private void QueueCastParticle(MagicModel magic, RectTransform target, Action onImpact)
	{
		pendingCastParticleMagic = magic;
		pendingCastParticleTarget = target;
        pendingCastParticleTargets.Clear();
		pendingCastParticleImpactHandler = onImpact;
	}

    private void QueueCastParticles(MagicModel magic, IReadOnlyList<RectTransform> targets, Action onImpact)
    {
        pendingCastParticleMagic = magic;
        pendingCastParticleTarget = null;
        pendingCastParticleTargets.Clear();
        for (int i = 0; targets != null && i < targets.Count; i++)
        {
            RectTransform target = targets[i];
            if ((Object)target != (Object)null)
                pendingCastParticleTargets.Add(target);
        }
        pendingCastParticleImpactHandler = onImpact;
    }

	private void HandleCastReleaseFrame()
	{
        if (castReleaseHandled)
            return;

        castReleaseHandled = true;
		int shakeCount = pendingCastShakeCount;
		pendingCastShakeCount = 0;
        PlayPlayerCastSwingSfx(shakeCount);
		PlayCastScreenShake(shakeCount);
		// 道具飞行（法术弹道）：启动前把当前速度倍率交给发射器（投射物飞行/拖尾/落点淡出按倍率缩短），
		// 启动后立即还原，避免影响同一发射器上后续的素材填充粒子。
		ApplyCastProjectileSpeed();
		PlayPendingCastParticle();
		RestoreCastProjectileSpeed();
    }

	/// <summary>把当前的道具飞行速度倍率写到施法粒子发射器上（仅支持 CastParticleEffectBase 系实现）。</summary>
	private void ApplyCastProjectileSpeed()
	{
		CastParticleEffectBase castEffect = playerCastEffect as CastParticleEffectBase;
		if (castEffect != null)
			castEffect.SpeedMultiplier = ResolveSpeedScale;
	}

	/// <summary>还原发射器速度倍率到 Prefab 原始速度（1）。</summary>
	private void RestoreCastProjectileSpeed()
	{
		CastParticleEffectBase castEffect = playerCastEffect as CastParticleEffectBase;
		if (castEffect != null)
			castEffect.SpeedMultiplier = 1f;
	}

    private void ArmCastReleaseFallback(float releaseWait)
    {
        castReleaseToken++;
        castReleaseHandled = false;
        if (castReleaseFallbackRoutine != null)
            StopCoroutine(castReleaseFallbackRoutine);
        castReleaseFallbackRoutine = StartCoroutine(CastReleaseFallbackRoutine(castReleaseToken, Mathf.Max(0f, releaseWait)));
    }

    private IEnumerator CastReleaseFallbackRoutine(int token, float releaseWait)
    {
        if (releaseWait > 0f)
            yield return new WaitForSeconds(releaseWait);

        if (token == castReleaseToken && !castReleaseHandled)
            HandleCastReleaseFrame();
        if (token == castReleaseToken)
            castReleaseFallbackRoutine = null;
    }

	private void PlayCastScreenShake(int continuousCastCount)
	{
		if (battleManager == null)
			return;

		if (continuousCastCount <= 0)
            return;

		GetUIManager().PlayerFeedback?.PlayCastScreenShake(continuousCastCount);
	}

	private void PlayPendingCastParticle()
	{
		MagicModel magic = pendingCastParticleMagic;
		RectTransform target = pendingCastParticleTarget;
        int targetCount = pendingCastParticleTargets.Count;
		Action onImpact = pendingCastParticleImpactHandler;
		pendingCastParticleMagic = null;
		pendingCastParticleTarget = null;
		pendingCastParticleImpactHandler = null;

		if (playerCastEffect == null || (Object)spellParticleEmitter == (Object)null)
            CreateParticleCaster();

		if (playerCastEffect == null || magic == null || ((Object)target == (Object)null && targetCount <= 0))
        {
            pendingCastParticleTargets.Clear();
			return;
        }

		if ((Object)spellParticleEmitter == (Object)null)
		{
            CreateParticleCaster();
		}

				RectTransform from = spellParticleEmitter != null ? spellParticleEmitter : target;
        if ((Object)from == (Object)null && targetCount > 0)
            from = pendingCastParticleTargets[0];
        if ((Object)from == (Object)null)
        {
            pendingCastParticleTargets.Clear();
            return;
        }

        if (targetCount > 0)
        {
	            ISpellCastMultiTargetImpactEffect multiTargetEffect = playerCastEffect as ISpellCastMultiTargetImpactEffect;

            if (multiTargetEffect != null)
            {
                multiTargetEffect.PlayCast(magic, from, pendingCastParticleTargets, SpellEffectTarget.Enemy, onImpact);
            }
            else
            {
                target = pendingCastParticleTargets[0];
				ISpellCastImpactEffect impactEffect = playerCastEffect as ISpellCastImpactEffect;

                if (impactEffect != null)
                    impactEffect.PlayCast(magic, from, target, SpellEffectTarget.Enemy, onImpact);
                else
					playerCastEffect.PlayCast(magic, from, target, SpellEffectTarget.Enemy);

            }
            pendingCastParticleTargets.Clear();
            return;
        }

			ISpellCastImpactEffect singleImpactEffect = playerCastEffect as ISpellCastImpactEffect;

		if (singleImpactEffect != null)
			singleImpactEffect.PlayCast(magic, from, target, SpellEffectTarget.Enemy, onImpact);
		else
				playerCastEffect.PlayCast(magic, from, target, SpellEffectTarget.Enemy);

	}

	private float GetCastReleaseWait()
	{
		if ((Object)playerCastAnimator == (Object)null)
			CreatePlayerCastAnimator();
		return (Object)playerCastAnimator != (Object)null ? playerCastAnimator.CastReleaseDelay : 0f;
	}

	private void PlayMaterialFillParticle(HandCardView cardView, RectTransform target, MaterialEnum material)
	{
		//IL_0009: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Expected O, but got Unknown
		//IL_0017: Unknown result type (might be due to invalid IL or missing references)
		//IL_0022: Expected O, but got Unknown
		//IL_0031: Unknown result type (might be due to invalid IL or missing references)
		//IL_003c: Expected O, but got Unknown
		//IL_0048: Unknown result type (might be due to invalid IL or missing references)
		GameLog.Data($"[Particle] PlayMaterialFillParticle effect={(materialFillEffect != null ? materialFillEffect.GetType().Name : "null")} card={(cardView != null ? cardView.name : "null")} target={(target != null ? target.name : "null")} material={material}");
		if (materialFillEffect == null)
            CreateParticleCaster();
		if (materialFillEffect != null && !((Object)cardView == (Object)null) && !((Object)target == (Object)null))
			materialFillEffect.PlayMaterialFill(cardView.RectTransform, target, material);
	}

	private void PlayMaterialFillParticle(HandCardView cardView, MagicItemView magicView, MaterialEnum material)
	{
		//IL_0001: Unknown result type (might be due to invalid IL or missing references)
		//IL_000c: Expected O, but got Unknown
		//IL_0016: Unknown result type (might be due to invalid IL or missing references)
		//IL_0021: Expected O, but got Unknown
		if (!((Object)magicView == (Object)null))
		{
			PlayMaterialFillParticle(cardView, (RectTransform)((Component)magicView).transform, material);
		}
	}

	private float PlayMagicCastParticle(MagicItemView magicView, MagicModel effectSource, EnemyModel targetEnemy, Action onImpact)
	{
		//IL_0009: Unknown result type (might be due to invalid IL or missing references)
		//IL_0014: Expected O, but got Unknown
		//IL_002c: Unknown result type (might be due to invalid IL or missing references)
		//IL_0037: Expected O, but got Unknown
		//IL_004b: Unknown result type (might be due to invalid IL or missing references)
		//IL_0062: Expected O, but got Unknown
		GameLog.Data($"[Particle] PlayMagicCastParticle effect={(playerCastEffect != null ? playerCastEffect.GetType().Name : "null")} magicView={(magicView != null ? magicView.name : "null")} targetEnemy={(targetEnemy != null ? targetEnemy.GetType().Name : "null")}");

		pendingCastParticleMagic = null;
		pendingCastParticleTarget = null;
        pendingCastParticleTargets.Clear();
        castParticleTargetBuffer.Clear();
		pendingCastParticleImpactHandler = null;
		pendingCastShakeCount = 0;
		if (!effectSource.Data.playPlayerCastAnimation)
		{
			pendingCastShakeCount = 0;
			return 0f;
		}

		bool animationStarted = PlayPlayerCastAnimation();
		float releaseWait = GetCastReleaseWait();
        float impactWait = 0f;
        bool targetsAllEnemies = MagicTargetsAllEnemiesForCast(effectSource);
        bool shouldTryCastParticle = targetsAllEnemies || GetMagicEffectTargetType(effectSource) == SpellEffectTarget.Enemy;
	        if (playerCastEffect == null)
            CreateParticleCaster();
	        if (shouldTryCastParticle && playerCastEffect != null)

        {
            if (targetsAllEnemies)
            {
                CollectAliveEnemyTargetRects(castParticleTargetBuffer);
                if (castParticleTargetBuffer.Count > 0)
                {
                    QueueCastParticles(effectSource, castParticleTargetBuffer, onImpact);
					pendingCastShakeCount = PresentedComboCount + 1;
					impactWait = GetCastParticleImpactStartWait() / ResolveSpeedScale;
                }
            }
            else
            {
				RectTransform magicEffectTarget = GetMagicEffectTarget(effectSource, targetEnemy);
				if ((Object)magicEffectTarget != (Object)null)
                {
					QueueCastParticle(effectSource, magicEffectTarget, onImpact);
					pendingCastShakeCount = PresentedComboCount + 1;
					impactWait = GetCastParticleImpactStartWait() / ResolveSpeedScale;
                }
            }
        }

		if (!animationStarted)
		{
            castReleaseToken++;
            castReleaseHandled = false;
			HandleCastReleaseFrame();
			return impactWait;
		}
        ArmCastReleaseFallback(releaseWait);
		return releaseWait + impactWait;
	}
}
