using System;
using System.Collections.Generic;

/// <summary>Inclusive per-region cell quotas. The default value leaves every category unrestricted.</summary>
public readonly struct SecondFloorCellRanges
{
    private readonly (int? Min, int? Max) battle, elite, reward, events;

    internal SecondFloorCellRanges((int?, int?) battle, (int?, int?) elite, (int?, int?) reward, (int?, int?) events)
    {
        this.battle = battle;
        this.elite = elite;
        this.reward = reward;
        this.events = events;
    }

    public bool Active => battle.Min > 0 || battle.Max.HasValue || elite.Min > 0 || elite.Max.HasValue ||
                          reward.Min > 0 || reward.Max.HasValue || events.Min > 0 || events.Max.HasValue;

    private (int? Min, int? Max) Range(string key) => key switch
    {
        "battle" => battle,
        "elite" => elite,
        "reward" => reward,
        "event" => events,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Unknown region cell category.")
    };

    public int? Min(string key) => Range(key).Min;
    public int? Max(string key) => Range(key).Max;

    /// <summary>Checks final cell types; an elite cell counts towards both elite and battle.</summary>
    public string Violation(IEnumerable<string> types)
    {
        if (!Active) return null;
        int battles = 0, elites = 0, rewards = 0, eventCount = 0;
        foreach (var type in types)
        {
            switch (type)
            {
                case "combat": battles++; break;
                case "elite": elites++; battles++; break;
                case "reward": rewards++; break;
                case "event": eventCount++; break;
            }
        }
        return Check("战斗总数（含精英，battle）", battles, battle) ?? Check("精英（elite）", elites, elite) ??
               Check("奖励（reward）", rewards, reward) ?? Check("事件（event）", eventCount, events);
    }

    private static string Check(string category, int count, (int? Min, int? Max) range)
    {
        if (count < range.Min) return $"{category}：实际 {count} 格，至少需要 {range.Min} 格。";
        if (count > range.Max) return $"{category}：实际 {count} 格，最多允许 {range.Max} 格。";
        return null;
    }
}
