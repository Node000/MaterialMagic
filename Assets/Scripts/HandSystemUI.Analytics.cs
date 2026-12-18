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
    /// <summary>
    /// 埋点：道具真正落地进槽（reward / event / shop 路径共用）。
    /// 来源、候选列表与价格由各路径在发道具前调 RunAnalyticsLedger.SetAcquireContext 声明。
    /// </summary>
    private void EmitMagicAcquire(MagicData data, int slotIndex, MagicModel replacedMagic)
    {
        if (externalSecondFloorBattleHost || data == null || playerState == null)
            return;

        int price = RunAnalyticsLedger.AcquirePrice;
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.MagicId] = data.id;
        payload[AnalyticsProperty.MagicNumericId] = data.numericId;
        payload[AnalyticsProperty.MagicName] = AnalyticsService.Truncate(LocalizationSystem.GetText(data.nameKey, data.id));
        payload[AnalyticsProperty.Rarity] = (int)data.rarity;
        payload[AnalyticsProperty.Source] = RunAnalyticsLedger.AcquireSource;
        payload[AnalyticsProperty.SlotIndex] = slotIndex;
        payload[AnalyticsProperty.Price] = price;
        payload[AnalyticsProperty.GoldBefore] = playerState.Gold + price;
        payload[AnalyticsProperty.GoldAfter] = playerState.Gold;
        payload[AnalyticsProperty.MagicBookCount] = playerState.MagicBook.Count;
        payload[AnalyticsProperty.MagicBookIds] = RunAnalyticsLedger.MagicBookIds(playerState);
        if (!string.IsNullOrEmpty(RunAnalyticsLedger.AcquireOfferIds))
        {
            payload[AnalyticsProperty.OfferMagicIds] = RunAnalyticsLedger.AcquireOfferIds;
            payload[AnalyticsProperty.OfferIndex] = RunAnalyticsLedger.AcquireOfferIndex;
        }
        if (replacedMagic != null)
            payload[AnalyticsProperty.ReplacedMagicId] = replacedMagic.Id;

        AnalyticsService.Track(AnalyticsEvent.MagicAcquire, payload);
        RunAnalyticsLedger.RecordMagicAcquired(data);
        RunAnalyticsLedger.ClearAcquireContext();
    }

    // ── 埋点（batch 2）：节点 / 战斗 / 事件 / 强化 / 道具替换 ──

    /// <summary>进入节点（node_enter）：战斗/商店/休息/奖励/事件都从这里进，是漏斗与卡点的分母。</summary>
    private void EmitNodeEnter(LevelData level)
    {
        LevelData target = level != null ? level : currentLevel;
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        RunAnalyticsLedger.AddPlayerSnapshot(payload, playerState);
        if (target != null)
        {
            payload[AnalyticsProperty.LevelType] = target.levelType.ToString();
            payload[AnalyticsProperty.IsElite] = target.levelType == LevelType.Elite;
        }
        payload[AnalyticsProperty.IsBoss] = currentChapterMapBossLevel;
        AnalyticsService.Track(AnalyticsEvent.NodeEnter, payload);
    }

    /// <summary>节点结束（node_exit）；事件节点额外发 event_end。同一节点只发一次。</summary>
    private void EmitNodeExit()
    {
        if (externalSecondFloorBattleHost || !RunAnalyticsLedger.HasRun || !RunAnalyticsLedger.MarkNodeExitEmitted())
            return;

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.Result] = RunAnalyticsLedger.NodeResult;
        payload[AnalyticsProperty.NodeSeconds] = RunAnalyticsLedger.NodeSeconds;
        payload[AnalyticsProperty.HpDelta] = RunAnalyticsLedger.NodeHpDelta;
        payload[AnalyticsProperty.GoldDelta] = RunAnalyticsLedger.NodeGoldDelta;
        payload[AnalyticsProperty.MagicGainedCount] = RunAnalyticsLedger.NodeMagicGainedCount;
        AnalyticsService.Track(AnalyticsEvent.NodeExit, payload);

        if (RunAnalyticsLedger.NodeType != "Event")
            return;

        Dictionary<string, object> eventPayload = RunAnalyticsLedger.Context();
        eventPayload[AnalyticsProperty.EventId] = RunAnalyticsLedger.EventId;
        eventPayload[AnalyticsProperty.Result] = RunAnalyticsLedger.EventResolved ? "resolved" : "left";
        eventPayload[AnalyticsProperty.NodeSeconds] = RunAnalyticsLedger.NodeSeconds;
        eventPayload[AnalyticsProperty.HpDelta] = RunAnalyticsLedger.NodeHpDelta;
        eventPayload[AnalyticsProperty.GoldDelta] = RunAnalyticsLedger.NodeGoldDelta;
        eventPayload[AnalyticsProperty.MagicGained] = RunAnalyticsLedger.NodeMagicGainedCount;
        AnalyticsService.Track(AnalyticsEvent.EventEnd, eventPayload);
    }

    /// <summary>战斗开始（battle_start）：敌人实例已全部生成。</summary>
    private void EmitBattleStart(LevelData level)
    {
        if (externalSecondFloorBattleHost)
            return;
        RunAnalyticsLedger.MarkBattleStart();
        IReadOnlyList<EnemyModel> enemies = battleManager != null ? battleManager.Enemies : null;
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        if (level != null)
        {
            payload[AnalyticsProperty.LevelType] = level.levelType.ToString();
            payload[AnalyticsProperty.IsElite] = level.levelType == LevelType.Elite;
        }
        payload[AnalyticsProperty.IsBoss] = currentChapterMapBossLevel;
        payload[AnalyticsProperty.EnemyIds] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyIds(enemies));
        payload[AnalyticsProperty.EnemyNames] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyNames(enemies));
        payload[AnalyticsProperty.EnemyCount] = enemies != null ? enemies.Count : 0;
        payload[AnalyticsProperty.EnemyHpList] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyHpList(enemies));
        if (playerState != null)
        {
            payload[AnalyticsProperty.Hp] = playerState.CurrentHealth;
            payload[AnalyticsProperty.MaxHp] = playerState.MaxHealth;
            payload[AnalyticsProperty.Gold] = playerState.Gold;
            payload[AnalyticsProperty.MagicCount] = playerState.MagicBook.Count;
            payload[AnalyticsProperty.DeckCount] = playerState.Deck.Count;
        }
        AnalyticsService.Track(AnalyticsEvent.BattleStart, payload);
    }

    /// <summary>战斗结束（battle_end）：result = win / defeat，失败时带致命敌人。</summary>
    private void EmitBattleEnd(string result)
    {
        bool win = result == "win";
        RunAnalyticsLedger.RecordBattle(win);
        IReadOnlyList<EnemyModel> enemies = battleManager != null ? battleManager.Enemies : null;
        EnemyModel source = playerState != null ? playerState.LastDamageSourceEnemy : null;
        if (!win && source != null)
            RunAnalyticsLedger.RecordDefeatEnemy(source);

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.Result] = result;
        payload[AnalyticsProperty.BattleTurns] = RunAnalyticsLedger.BattleTurns;
        payload[AnalyticsProperty.BattleSeconds] = RunAnalyticsLedger.BattleSeconds;
        payload[AnalyticsProperty.DamageDealt] = RunAnalyticsLedger.DamageDealt;
        payload[AnalyticsProperty.DamageTaken] = RunAnalyticsLedger.DamageTaken;
        payload[AnalyticsProperty.EnemyIds] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyIds(enemies));
        payload[AnalyticsProperty.EnemyNames] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyNames(enemies));
        payload[AnalyticsProperty.EnemyHpRemainingList] = AnalyticsService.JoinList(RunAnalyticsLedger.EnemyHpList(enemies));
        payload[AnalyticsProperty.IsBoss] = currentChapterMapBossLevel;
        if (currentLevel != null)
            payload[AnalyticsProperty.IsElite] = currentLevel.levelType == LevelType.Elite;
        if (playerState != null)
        {
            payload[AnalyticsProperty.HpLeft] = playerState.CurrentHealth;
            payload[AnalyticsProperty.MaxHp] = playerState.MaxHealth;
        }
        if (source != null)
        {
            payload[AnalyticsProperty.DefeatSourceEnemyId] = source.Data != null ? source.Data.numericId : 0;
            payload[AnalyticsProperty.DefeatSourceEnemyName] = AnalyticsService.Truncate(source.Name);
        }
        AnalyticsService.Track(AnalyticsEvent.BattleEnd, payload);
    }

    /// <summary>进入事件节点（event_enter）。</summary>
    private void EmitEventEnter()
    {
        if (currentEvent == null)
            return;

        RunAnalyticsLedger.SetEventId(currentEvent.Id);
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.EventId] = currentEvent.Id;
        payload[AnalyticsProperty.EventNumericId] = currentEvent.Data != null ? currentEvent.Data.numericId : 0;
        payload[AnalyticsProperty.TitleKey] = currentEvent.Data != null ? currentEvent.Data.titleKey : string.Empty;
        payload[AnalyticsProperty.OptionCount] = currentEvent.CurrentOptions.Length;
        AnalyticsService.Track(AnalyticsEvent.EventEnter, payload);
    }

    /// <summary>事件打不出/无法匹配（event_no_match）。</summary>
    private void EmitEventNoMatch(string reason)
    {
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        if (currentEvent != null)
        {
            payload[AnalyticsProperty.EventId] = currentEvent.Id;
            List<string> optionIds = new List<string>();
            EventOptionData[] options = currentEvent.CurrentOptions;
            for (int i = 0; options != null && i < options.Length; i++)
            {
                if (options[i] != null)
                    optionIds.Add(options[i].id);
            }
            payload[AnalyticsProperty.OptionIds] = AnalyticsService.JoinList(optionIds);
        }
        payload[AnalyticsProperty.Reason] = reason;
        if (!string.IsNullOrEmpty(RunAnalyticsLedger.EventPlaySequence))
            payload[AnalyticsProperty.PlayedSequence] = RunAnalyticsLedger.EventPlaySequence;
        payload[AnalyticsProperty.RefreshCount] = RunAnalyticsLedger.EventRefreshCount;
        AnalyticsService.Track(AnalyticsEvent.EventNoMatch, payload);
    }

    /// <summary>事件选项结算（event_option_resolved）：选了什么 + 本回合的 hp/金币/道具/箭头差值。</summary>
    private void EmitEventOptionResolved(EventOptionData option, int hpBefore, int goldBefore, int magicBefore, int deckBefore)
    {
        if (option == null)
            return;

        RunAnalyticsLedger.MarkEventResolved();
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.EventId] = currentEvent != null ? currentEvent.Id : RunAnalyticsLedger.EventId;
        payload[AnalyticsProperty.OptionId] = option.id;
        payload[AnalyticsProperty.OptionIndex] = EventOptionIndexOf(option);
        payload[AnalyticsProperty.IsExit] = option.isExitOption;
        payload[AnalyticsProperty.ResolveCount] = currentEvent != null ? currentEvent.GetOptionResolveCount(option) : 0;
        if (!string.IsNullOrEmpty(RunAnalyticsLedger.EventPlaySequence))
            payload[AnalyticsProperty.PlayedSequence] = RunAnalyticsLedger.EventPlaySequence;
        payload[AnalyticsProperty.RefreshCount] = RunAnalyticsLedger.EventRefreshCount;
        if (playerState != null)
        {
            payload[AnalyticsProperty.Hp] = hpBefore;
            payload[AnalyticsProperty.HpDelta] = playerState.CurrentHealth - hpBefore;
            payload[AnalyticsProperty.GoldDelta] = playerState.Gold - goldBefore;
            payload[AnalyticsProperty.MagicDelta] = playerState.MagicBook.Count - magicBefore;
            payload[AnalyticsProperty.ArrowDelta] = playerState.Deck.Count - deckBefore;
        }
        List<string> effectTypes = new List<string>();
        if (option.effects != null)
        {
            for (int i = 0; i < option.effects.Length; i++)
            {
                if (option.effects[i] != null)
                    effectTypes.Add(option.effects[i].rewardType.ToString());
            }
        }
        payload[AnalyticsProperty.EffectTypes] = AnalyticsService.JoinList(effectTypes);
        AnalyticsService.Track(AnalyticsEvent.EventOptionResolved, payload);
    }

    private int EventOptionIndexOf(EventOptionData option)
    {
        EventOptionData[] options = currentEvent != null ? currentEvent.CurrentOptions : null;
        for (int i = 0; options != null && i < options.Length; i++)
        {
            if (options[i] == option)
                return i;
        }
        return -1;
    }

    /// <summary>强化/附魔选择（upgrade_choose）；休息节点额外发一条 rest_choose 便于对齐「选择」与「强化」。</summary>
    private void EmitUpgradeChoose(string kind, string targetId, string modifierId)
    {
        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.UpgradeKind] = kind;
        if (!string.IsNullOrEmpty(targetId))
            payload[AnalyticsProperty.TargetId] = targetId;
        if (!string.IsNullOrEmpty(modifierId))
            payload[AnalyticsProperty.ModifierId] = modifierId;
        AnalyticsService.Track(AnalyticsEvent.UpgradeChoose, payload);

        if (RunAnalyticsLedger.NodeType != "Rest")
            return;

        Dictionary<string, object> rest = RunAnalyticsLedger.Context();
        rest[AnalyticsProperty.Choice] = kind == "magic_modifier" ? "learn_magic_modifier" : "enchant_arrow";
        if (!string.IsNullOrEmpty(targetId))
            rest[AnalyticsProperty.MagicId] = targetId;
        if (!string.IsNullOrEmpty(modifierId))
            rest[AnalyticsProperty.ModifierId] = modifierId;
        AnalyticsService.Track(AnalyticsEvent.RestChoose, rest);
    }

    /// <summary>
    /// 埋点：开局-进阶选择（ascension_select）。放在开局之后发，带 run_id 等对局上下文，
    /// 可以直接和本局其余事件 join（旧版本在主菜单「确认开始」时发，没有 run_id）。
    /// </summary>
    private void EmitAscensionSelect()
    {
        int highestUnlocked = 0;
        try
        {
            UnlockProgressData progress = UnlockProgressSaveSystem.LoadCurrent();
            highestUnlocked = progress != null ? progress.highestAscensionUnlocked : 0;
        }
        catch (System.Exception)
        {
        }

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.Ascension] = DifficultyUpgradeSystem.CurrentAscensionLevel;
        payload[AnalyticsProperty.HighestUnlocked] = highestUnlocked;
        AnalyticsService.Track(AnalyticsEvent.AscensionSelect, payload);
    }

    /// <summary>道具被替换（magic_remove，reason=replace）；同一道具落回同一槽位不算替换。</summary>
    private void EmitMagicReplaced(MagicModel replaced, MagicData incoming)
    {
        if (replaced == null || replaced.Data == null)
            return;
        if (incoming != null && replaced.Id == incoming.id)
            return;

        EmitMagicRemoved(replaced, "replace");
    }

    /// <summary>道具被移除（magic_remove）：reason = replace / shop_remove / debug。</summary>
    private void EmitMagicRemoved(MagicModel magic, string reason)
    {
        if (externalSecondFloorBattleHost || magic == null || magic.Data == null)
            return;

        Dictionary<string, object> payload = RunAnalyticsLedger.Context();
        payload[AnalyticsProperty.MagicId] = magic.Id;
        payload[AnalyticsProperty.Rarity] = (int)magic.Data.rarity;
        payload[AnalyticsProperty.Reason] = reason;
        payload[AnalyticsProperty.SlotIndex] = magic.SlotIndex;
        AnalyticsService.Track(AnalyticsEvent.MagicRemove, payload);
    }
}
