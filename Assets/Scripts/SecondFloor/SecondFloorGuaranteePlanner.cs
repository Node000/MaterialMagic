using System;
using System.Collections.Generic;
using System.Linq;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MaterialMagic.Tests")]

// Keep the ranking and augmenting-path rules in sync with PlotWeave's cell-guarantees.js.
internal static class SecondFloorGuaranteePlanner
{
    internal sealed class Cell
    {
        public int X, Y, Region;
        public string Strip, Type, Rolled;
        public bool Normal, Locked, PoolOnly, PostProcessed;
        public string[] Allowed = Array.Empty<string>();
        public SecondFloorTemplateCellRanges StripCellRanges;
    }

    internal sealed class Result
    {
        public readonly List<(int Index, int X, int Y, string Strip, string From, string Target, string Reason)> Changes =
            new List<(int, int, int, string, string, string, string)>();
        public readonly List<(int Region, string Type, int Count)> Missing = new List<(int, string, int)>();
    }

    private static readonly string[] Kinds = { "shop", "rest" };
    private static readonly string[] Fallback = { "reward", "event", "combat", "empty" };

    internal static Result Plan(IReadOnlyList<Cell> cells, IEnumerable<int> regionIds,
        int shopMin, int restMin, int perShop, int perRest,
        IReadOnlyList<SecondFloorMapPools.GuaranteeSettings?> localGuarantees = null)
    {
        var result = new Result();
        if (shopMin == 0 && restMin == 0 && perShop == 0 && perRest == 0 &&
            (localGuarantees == null || !localGuarantees.Any(g => g.HasValue && (g.Value.ShopMin > 0 || g.Value.RestMin > 0)))) return result;
        var regions = regionIds.Distinct().OrderBy(r => r).ToArray();
        var existing = Kinds.ToDictionary(t => t, t => cells.Where(c => c.Type == t).ToArray());
        var demands = new List<(int Region, string Type)>();
        var owner = new Dictionary<int, int>(); // cell -> demand
        var placed = new Dictionary<int, int>(); // demand -> cell
        bool Within(Cell c, int region) => region < 0 || c.Region == region;
        int Target(int region, string t)
        {
            if (region < 0) return t == "shop" ? shopMin : restMin;
            var local = localGuarantees != null && region < localGuarantees.Count ? localGuarantees[region] : null;
            return t == "shop" ? Math.Max(perShop, local?.ShopMin ?? 0) : Math.Max(perRest, local?.RestMin ?? 0);
        }
        int Deficit(int r, string t) => Target(r, t) - existing[t].Count(c => Within(c, r));
        void Append(int r, string t, int count) { for (int i = 0; i < count; i++) demands.Add((r, t)); }
        foreach (var r in regions) foreach (var t in Kinds) Append(r, t, Deficit(r, t));
        foreach (var t in Kinds) Append(-1, t, Deficit(-1, t) - demands.Count(d => d.Type == t));
        if (demands.Count == 0) return result;

        var emptyRooms = new HashSet<string>(cells.Where(c => c.Normal && c.Rolled == "empty" &&
            c.Allowed.Contains("empty") && c.Allowed.Any(t => t != "empty")).Select(c => c.Strip));
        emptyRooms.ExceptWith(cells.Where(c => c.Type != "empty").Select(c => c.Strip));
        bool Legal(Cell c, string t) => c.Allowed.Length >= 2 && c.Allowed.Contains(t);
        bool Augment(int d, int ceiling, HashSet<int> seen)
        {
            var request = demands[d];
            var filled = new HashSet<string>();
            var peers = new List<Cell>(existing[request.Type]);
            var stripPlacedOfType = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var entry in placed)
            {
                if (entry.Key == d) continue;
                var assigned = cells[entry.Value];
                filled.Add(assigned.Strip);
                if (demands[entry.Key].Type == request.Type)
                {
                    peers.Add(assigned);
                    stripPlacedOfType[assigned.Strip] = stripPlacedOfType.TryGetValue(assigned.Strip, out int prev) ? prev + 1 : 1;
                }
            }
            var options = new List<(int Index, int Tier, bool Occupied, int Distance)>();
            for (int i = 0; i < cells.Count; i++)
            {
                var c = cells[i];
                if (seen.Contains(i) || c.Locked || !Within(c, request.Region) || c.Type == "spawn" ||
                    c.Type == "teleport" || c.Type == "shop" || c.Type == "rest") continue;
                if (c.PoolOnly && !Legal(c, request.Type)) continue;
                if (c.StripCellRanges != null && c.StripCellRanges.TryGet(request.Type, out var sBound) && sBound.Max.HasValue)
                {
                    int curInStrip = existing[request.Type].Count(x => x.Strip == c.Strip && !x.PostProcessed) +
                        (stripPlacedOfType.TryGetValue(c.Strip, out int placedCount) ? placedCount : 0);
                    if (curInStrip + 1 > sBound.Max.Value) continue;
                }
                int f = Array.IndexOf(Fallback, c.Type);
                int tier = Legal(c, request.Type) ? (emptyRooms.Contains(c.Strip) && !filled.Contains(c.Strip) ? 0 : 1) :
                    (f < 0 ? int.MaxValue : f + 2);
                if (tier > ceiling) continue;
                int distance = peers.Count == 0 ? 0 : peers.Min(p => Math.Abs(p.X - c.X) + Math.Abs(p.Y - c.Y));
                options.Add((i, tier, owner.ContainsKey(i), distance));
            }
            foreach (var opt in options.OrderBy(o => o.Tier).ThenBy(o => o.Occupied).ThenByDescending(o => o.Distance)
                .ThenBy(o => cells[o.Index].X).ThenBy(o => cells[o.Index].Y))
            {
                int i = opt.Index;
                if (!seen.Add(i)) continue;
                if (owner.TryGetValue(i, out int other) && !Augment(other, ceiling, seen)) continue;
                owner[i] = d;
                placed[d] = i;
                return true;
            }
            return false;
        }
        void Match(int first)
        {
            for (int tier = 1; tier <= 5; tier++)
                for (int d = first; d < demands.Count; d++)
                    if (!placed.ContainsKey(d)) Augment(d, tier, new HashSet<int>());
        }
        Match(0);
        // An unfillable local quota must not prevent a feasible global placement elsewhere.
        int previous = demands.Count;
        foreach (var t in Kinds) Append(-1, t, Deficit(-1, t) - placed.Keys.Count(d => demands[d].Type == t));
        if (demands.Count > previous) Match(previous);
        var used = new HashSet<string>();
        for (int d = 0; d < demands.Count; d++)
        {
            if (!placed.TryGetValue(d, out int i)) continue;
            var c = cells[i];
            string t = demands[d].Type;
            string reason = !Legal(c, t) ? "fallback" : emptyRooms.Contains(c.Strip) && !used.Contains(c.Strip) ? "empty-room" : "template";
            result.Changes.Add((i, c.X, c.Y, c.Strip, c.Type, t, reason));
            used.Add(c.Strip);
        }
        foreach (int r in regions.Concat(new[] { -1 })) foreach (string t in Kinds)
        {
            int n = Deficit(r, t) - result.Changes.Count(p => p.Target == t && Within(cells[p.Index], r));
            if (n > 0) result.Missing.Add((r, t, n));
        }
        return result;
    }
}
