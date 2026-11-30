using System;
using System.Collections.Generic;
using System.Linq;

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

/// <summary>Inclusive per-template cell quotas supporting 'battle' (combat + elite) and any non-structural cell type.</summary>
public sealed class SecondFloorTemplateCellRanges
{
    public static readonly SecondFloorTemplateCellRanges Empty =
        new SecondFloorTemplateCellRanges(new Dictionary<string, (int? Min, int? Max)>(StringComparer.Ordinal));

    private static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.Ordinal) { "spawn", "teleport" };

    public IReadOnlyDictionary<string, (int? Min, int? Max)> Bounds { get; }
    public bool Active => Bounds.Count > 0;

    internal SecondFloorTemplateCellRanges(Dictionary<string, (int? Min, int? Max)> bounds)
    {
        Bounds = bounds;
    }

    public static bool IsSupportedKey(string key, IReadOnlyDictionary<string, SecondFloorPatternLibrary.CellType> types) =>
        key == "battle" || (!Excluded.Contains(key) && types != null && types.ContainsKey(key));

    public bool TryGet(string key, out (int? Min, int? Max) bound) => Bounds.TryGetValue(key, out bound);

    public string Violation(IReadOnlyList<(string Type, bool PostProcessed)> cells, bool ignoreExempt = false)
    {
        if (!Active) return null;
        int exempt = 0;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int battles = 0;
        for (int i = 0; i < cells.Count; i++)
        {
            if (cells[i].PostProcessed)
            {
                exempt++;
                continue;
            }
            string t = cells[i].Type ?? "empty";
            counts[t] = counts.TryGetValue(t, out int prev) ? prev + 1 : 1;
            if (t == "combat" || t == "elite") battles++;
        }
        int relax = ignoreExempt ? 0 : exempt;
        foreach (var pair in Bounds)
        {
            int actual = pair.Key == "battle" ? battles : (counts.TryGetValue(pair.Key, out int c) ? c : 0);
            int effectiveMin = pair.Value.Min.HasValue ? Math.Max(0, pair.Value.Min.Value - relax) : 0;
            if (actual < effectiveMin)
                return $"单模板 {pair.Key}：实际 {actual} 格，至少需要 {effectiveMin} 格。";
            if (pair.Value.Max.HasValue && actual > pair.Value.Max.Value)
                return $"单模板 {pair.Key}：实际 {actual} 格，最多允许 {pair.Value.Max.Value} 格。";
        }
        return null;
    }

    internal struct RepairEntry
    {
        public string Type;
        public string[] Allowed;
        public bool Locked;
        public bool PostProcessed;
    }

    private sealed class Edge
    {
        public int To, Capacity;
        public Edge Reverse;
    }

    internal bool TryRepair(IReadOnlyList<RepairEntry> entries, out string[] repaired, Random random = null,
        bool relaxByExempt = false, HashSet<string> protectedTypes = null)
    {
        var next = new string[entries.Count];
        for (int i = 0; i < entries.Count; i++) next[i] = entries[i].Type;
        repaired = next;
        if (!Active) return true;

        var activeIndices = new List<int>(entries.Count);
        int exempt = 0;
        for (int i = 0; i < entries.Count; i++)
        {
            if (entries[i].PostProcessed) exempt++;
            else activeIndices.Add(i);
        }
        int relax = relaxByExempt ? exempt : 0;

        var checkCells = activeIndices.Select(i => (next[i], false)).ToArray();
        if (string.IsNullOrEmpty(CheckWithRelax(checkCells, relax))) return true;

        var graph = new List<List<Edge>>();
        var balance = new List<int>();
        int Node() { graph.Add(new List<Edge>()); balance.Add(0); return graph.Count - 1; }
        Edge Connect(int from, int to, int forward, int reverse = 0)
        {
            var a = new Edge { To = to, Capacity = forward };
            var b = new Edge { To = from, Capacity = reverse, Reverse = a };
            a.Reverse = b;
            graph[from].Add(a);
            graph[to].Add(b);
            return b;
        }

        int sink = Node(), start = Node(), end = Node();
        var allTypes = new HashSet<string>(StringComparer.Ordinal) { "combat", "elite" };
        foreach (string key in Bounds.Keys) if (key != "battle") allTypes.Add(key);
        foreach (int idx in activeIndices)
        {
            allTypes.Add(entries[idx].Type);
            if (entries[idx].Allowed != null)
                foreach (string t in entries[idx].Allowed) allTypes.Add(t);
        }

        var typeBins = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (string t in allTypes) typeBins[t] = Node();
        int battleBin = Node();

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (int idx in activeIndices)
        {
            string t = entries[idx].Type;
            counts[t] = counts.TryGetValue(t, out int prev) ? prev + 1 : 1;
        }
        int battleCount = (counts.TryGetValue("combat", out int cc) ? cc : 0) + (counts.TryGetValue("elite", out int ec) ? ec : 0);

        var order = new List<int>(activeIndices);
        if (random != null) Shuffle(order, random);

        var choices = new List<(int Index, string Type, Edge Flow)>();
        foreach (int idx in order)
        {
            var e = entries[idx];
            if (e.Locked || e.Allowed == null || e.Allowed.Length < 2 || !e.Allowed.Contains(e.Type)) continue;
            var others = new List<string>();
            foreach (string t in e.Allowed)
            {
                if (t == e.Type) continue;
                if (protectedTypes != null && protectedTypes.Contains(t)) continue;
                if (!others.Contains(t)) others.Add(t);
            }
            if (others.Count == 0) continue;
            if (random != null) Shuffle(others, random);
            int n = Node();
            Connect(n, typeBins[e.Type], 0, 1);
            foreach (string t in others)
                choices.Add((idx, t, Connect(n, typeBins[t], 1, 0)));
        }

        int totalActive = activeIndices.Count;
        void ConnectBounded(int from, int to, int count, string key)
        {
            int rawLo = Bounds.TryGetValue(key, out var b) && b.Min.HasValue ? Math.Max(0, b.Min.Value - relax) : 0;
            int lo = Math.Min(totalActive, rawLo);
            int hi = Math.Min(totalActive, b.Max.HasValue ? b.Max.Value : totalActive);
            if (hi < lo) hi = lo;
            int initial = Math.Max(lo, Math.Min(hi, count));
            Connect(from, to, Math.Max(0, hi - initial), Math.Max(0, initial - lo));
            balance[from] += count - initial;
            balance[to] -= count - initial;
        }

        foreach (var pair in typeBins)
        {
            int to = (pair.Key == "combat" || pair.Key == "elite") ? battleBin : sink;
            ConnectBounded(pair.Value, to, counts.TryGetValue(pair.Key, out int c) ? c : 0, pair.Key);
        }
        ConnectBounded(battleBin, sink, battleCount, "battle");

        for (int i = 0; i < balance.Count; i++)
        {
            if (balance[i] > 0) Connect(start, i, balance[i]);
            if (balance[i] < 0) Connect(i, end, -balance[i]);
        }

        var previous = new Edge[graph.Count];
        var queue = new Queue<int>();
        for (;;)
        {
            Array.Clear(previous, 0, previous.Length);
            queue.Clear();
            queue.Enqueue(start);
            while (queue.Count > 0 && previous[end] == null)
            {
                int from = queue.Dequeue();
                foreach (var e in graph[from])
                {
                    if (e.Capacity <= 0 || e.To == start || previous[e.To] != null) continue;
                    previous[e.To] = e;
                    queue.Enqueue(e.To);
                }
            }
            if (previous[end] == null) break;
            int amount = int.MaxValue;
            for (int p = end; p != start; p = previous[p].Reverse.To) amount = Math.Min(amount, previous[p].Capacity);
            for (int p = end; p != start; p = previous[p].Reverse.To)
            {
                previous[p].Capacity -= amount;
                previous[p].Reverse.Capacity += amount;
            }
        }

        foreach (var choice in choices)
            if (choice.Flow.Capacity > 0) next[choice.Index] = choice.Type;

        var finalCheck = activeIndices.Select(i => (next[i], false)).ToArray();
        return string.IsNullOrEmpty(CheckWithRelax(finalCheck, relax));
    }

    internal string ValidateStaticFeasibility(IReadOnlyList<SecondFloorPatternLibrary.Cell> cells)
    {
        if (!Active) return null;
        if (TryGet("battle", out var b))
        {
            TryGet("combat", out var c);
            TryGet("elite", out var e);
            if (b.Max.HasValue && (c.Min ?? 0) + (e.Min ?? 0) > b.Max.Value)
                return "combat and elite minimums cannot exceed the battle maximum.";
            if (b.Min.HasValue && c.Max.HasValue && e.Max.HasValue && b.Min.Value > c.Max.Value + e.Max.Value)
                return "battle minimum cannot exceed the sum of combat and elite maximums.";
        }

        var entries = new RepairEntry[cells.Count];
        foreach (var pair in Bounds)
        {
            int fixedCount = 0, possibleCount = 0;
            for (int i = 0; i < cells.Count; i++)
            {
                var allowed = AllowedOf(cells[i]);
                bool allMatch = allowed.All(t => MatchesKey(t, pair.Key));
                bool anyMatch = allowed.Any(t => MatchesKey(t, pair.Key));
                if (allMatch) fixedCount++;
                if (anyMatch) possibleCount++;
            }
            if (pair.Value.Max.HasValue && pair.Value.Max.Value < fixedCount)
                return $"cellRanges.{pair.Key}.max ({pair.Value.Max.Value}) is smaller than fixed cell count ({fixedCount}).";
            if (pair.Value.Min.HasValue && pair.Value.Min.Value > possibleCount)
                return $"cellRanges.{pair.Key}.min ({pair.Value.Min.Value}) exceeds possible cell count ({possibleCount}).";
        }
        for (int i = 0; i < cells.Count; i++)
        {
            var allowed = AllowedOf(cells[i]);
            entries[i] = new RepairEntry { Type = allowed[0], Allowed = allowed, Locked = allowed.Length < 2, PostProcessed = false };
        }
        if (!TryRepair(entries, out _))
            return "cellRanges bounds have no feasible cell assignment for this template.";
        return null;
    }

    internal string[] RollConstrainedTypes(IReadOnlyList<SecondFloorPatternLibrary.Cell> cells, Random random)
    {
        if (!Active)
        {
            var direct = new string[cells.Count];
            for (int i = 0; i < cells.Count; i++) direct[i] = PickSingleType(cells[i], random);
            return direct;
        }

        string[] lastRoll = null;
        for (int attempt = 0; attempt < 16; attempt++)
        {
            var rolled = new string[cells.Count];
            var check = new (string Type, bool PostProcessed)[cells.Count];
            for (int i = 0; i < cells.Count; i++)
            {
                rolled[i] = PickSingleType(cells[i], random);
                check[i] = (rolled[i], false);
            }
            lastRoll = rolled;
            if (string.IsNullOrEmpty(Violation(check, ignoreExempt: true)))
                return rolled;
        }

        var entries = new RepairEntry[cells.Count];
        for (int i = 0; i < cells.Count; i++)
        {
            var allowed = AllowedOf(cells[i]);
            entries[i] = new RepairEntry { Type = lastRoll[i], Allowed = allowed, Locked = allowed.Length < 2, PostProcessed = false };
        }
        TryRepair(entries, out var repaired, random, relaxByExempt: false);
        return repaired;
    }

    private string CheckWithRelax((string Type, bool PostProcessed)[] activeCells, int relax)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        int battles = 0;
        for (int i = 0; i < activeCells.Length; i++)
        {
            string t = activeCells[i].Type ?? "empty";
            counts[t] = counts.TryGetValue(t, out int prev) ? prev + 1 : 1;
            if (t == "combat" || t == "elite") battles++;
        }
        foreach (var pair in Bounds)
        {
            int actual = pair.Key == "battle" ? battles : (counts.TryGetValue(pair.Key, out int c) ? c : 0);
            int effectiveMin = pair.Value.Min.HasValue ? Math.Max(0, pair.Value.Min.Value - relax) : 0;
            if (actual < effectiveMin) return pair.Key;
            if (pair.Value.Max.HasValue && actual > pair.Value.Max.Value) return pair.Key;
        }
        return null;
    }

    private static string[] AllowedOf(SecondFloorPatternLibrary.Cell cell)
    {
        if (cell.TypePool != null && cell.TypePool.Count >= 2)
        {
            var opts = cell.TypePool.Where(o => o.Weight > 0).Select(o => o.Type).Distinct(StringComparer.Ordinal).ToArray();
            if (opts.Length > 0) return opts;
        }
        return new[] { cell.Type };
    }

    private static bool MatchesKey(string type, string key) =>
        key == "battle" ? (type == "combat" || type == "elite") : type == key;

    private static string PickSingleType(SecondFloorPatternLibrary.Cell cell, Random random)
    {
        if (cell.TypePool == null || cell.TypePool.Count < 2)
            return cell.Type;
        double total = 0;
        foreach (var option in cell.TypePool) total += option.Weight;
        if (!(total > 0)) return cell.Type;
        double roll = random.NextDouble() * total;
        foreach (var option in cell.TypePool)
        {
            roll -= option.Weight;
            if (roll < 0) return option.Type;
        }
        return cell.TypePool[cell.TypePool.Count - 1].Type;
    }

    private static void Shuffle<T>(List<T> list, Random random)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }
}
