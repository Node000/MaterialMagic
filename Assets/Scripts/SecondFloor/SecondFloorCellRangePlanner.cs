using System;
using System.Collections.Generic;
using System.Linq;
using Cell = SecondFloorGuaranteePlanner.Cell;
using Result = SecondFloorGuaranteePlanner.Result;

// Residual network as in PlotWeave's cell-range-planner.js. Supports both region-level
// SecondFloorCellRanges and per-strip SecondFloorTemplateCellRanges jointly.
internal static class SecondFloorCellRangePlanner
{
    private static readonly string[] Keys = { "battle", "elite", "reward", "event" };
    private static readonly HashSet<string> ProtectedSet = new HashSet<string>(StringComparer.Ordinal) { "spawn", "teleport", "shop", "rest" };
    private const int Battle = 0, Elite = 1, Reward = 2, Event = 3, Other = 4;
    private static int Bin(string type) => type == "combat" ? Battle : type == "elite" ? Elite :
        type == "reward" ? Reward : type == "event" ? Event : Other;
    private static bool Protected(string type) => ProtectedSet.Contains(type);

    private sealed class Edge
    {
        public int To, Capacity;
        public Edge Reverse;
    }

    internal static bool TryApply(IReadOnlyList<Cell> cells, int slot, SecondFloorCellRanges ranges, Result plan, out string violation,
        bool commitBestEffort = false)
    {
        violation = null;
        if (slot < 0) return true;
        var indices = Enumerable.Range(0, cells.Count).Where(i => cells[i].Region == slot).ToArray();
        bool hasTemplateRanges = indices.Any(i => cells[i].StripCellRanges != null && cells[i].StripCellRanges.Active);
        if (!ranges.Active && !hasTemplateRanges) return true;

        if (!hasTemplateRanges)
            return TryApplyLegacyRegion(cells, indices, ranges, plan, out violation, commitBestEffort);

        if (!ranges.Active)
            return TryApplyTemplateOnly(cells, indices, plan, out violation, commitBestEffort);

        return TryApplyJoint(cells, indices, ranges, plan, out violation, commitBestEffort);
    }

    private static bool TryApplyLegacyRegion(IReadOnlyList<Cell> cells, int[] indices, SecondFloorCellRanges ranges,
        Result plan, out string violation, bool commitBestEffort)
    {
        violation = null;
        var types = indices.Select(i => cells[i].Type).ToArray();
        if (string.IsNullOrEmpty(ranges.Violation(types))) return true;

        const int sink = 5, start = 6, end = 7;
        var graph = new List<List<Edge>>();
        int Node() { graph.Add(new List<Edge>()); return graph.Count - 1; }
        for (int i = 0; i <= end; i++) Node();
        Edge Connect(int from, int to, int forward, int reverse = 0)
        {
            var a = new Edge { To = to, Capacity = forward };
            var b = new Edge { To = from, Capacity = reverse, Reverse = a };
            a.Reverse = b;
            graph[from].Add(a); graph[to].Add(b);
            return b;
        }

        var choices = new List<(int Local, string Type, Edge Flow)>();
        var counts = new int[Other + 1];
        for (int i = 0; i < indices.Length; i++)
        {
            var c = cells[indices[i]];
            int current = Bin(c.Type);
            counts[current]++;
            if (current == Elite) counts[Battle]++;
            if (c.Locked || Protected(c.Type) || c.Allowed == null || !c.Allowed.Contains(c.Type)) continue;
            var seen = new HashSet<int> { current };
            int n = -1;
            foreach (var t in c.Allowed)
            {
                int bin = Bin(t);
                if (Protected(t) || !seen.Add(bin)) continue;
                if (n < 0) { n = Node(); Connect(n, current, 0, 1); }
                choices.Add((i, t, Connect(n, bin, 1)));
            }
        }

        var balance = new int[end + 1];
        for (int k = 0; k < Keys.Length; k++)
        {
            int to = k == Elite ? Battle : sink;
            int lo = Math.Min(indices.Length, ranges.Min(Keys[k]) ?? 0);
            int hi = Math.Min(indices.Length, ranges.Max(Keys[k]) ?? indices.Length);
            int initial = Math.Max(lo, Math.Min(hi, counts[k]));
            Connect(k, to, hi - initial, initial - lo);
            balance[k] += counts[k] - initial;
            balance[to] -= counts[k] - initial;
        }
        Connect(Other, sink, indices.Length - counts[Other], counts[Other]);
        for (int i = 0; i < balance.Length; i++)
        {
            if (balance[i] > 0) Connect(start, i, balance[i]);
            if (balance[i] < 0) Connect(i, end, -balance[i]);
        }

        RunMaxFlow(graph, start, end);
        foreach (var option in choices) if (option.Flow.Capacity > 0) types[option.Local] = option.Type;
        violation = ranges.Violation(types);
        if (!string.IsNullOrEmpty(violation))
        {
            if (commitBestEffort) CommitChanges(cells, indices, types, plan, "cell-range");
            return false;
        }
        CommitChanges(cells, indices, types, plan, "cell-range");
        return true;
    }

    private static bool TryApplyTemplateOnly(IReadOnlyList<Cell> cells, int[] indices, Result plan, out string violation, bool commitBestEffort)
    {
        violation = null;
        var types = indices.Select(i => cells[i].Type).ToArray();
        var byStrip = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        for (int local = 0; local < indices.Length; local++)
        {
            string sid = cells[indices[local]].Strip;
            if (!byStrip.TryGetValue(sid, out var list)) byStrip[sid] = list = new List<int>();
            list.Add(local);
        }

        string firstViolation = null;
        foreach (var pair in byStrip)
        {
            var stripLocals = pair.Value;
            var sRanges = cells[indices[stripLocals[0]]].StripCellRanges;
            if (sRanges == null || !sRanges.Active) continue;

            var entries = new SecondFloorTemplateCellRanges.RepairEntry[stripLocals.Count];
            bool hasPostProcessed = false;
            for (int j = 0; j < stripLocals.Count; j++)
            {
                var c = cells[indices[stripLocals[j]]];
                if (c.PostProcessed) hasPostProcessed = true;
                entries[j] = new SecondFloorTemplateCellRanges.RepairEntry
                {
                    Type = c.Type,
                    Allowed = c.Allowed != null && c.Allowed.Length >= 2 ? c.Allowed : new[] { c.Type },
                    Locked = c.Locked || Protected(c.Type),
                    PostProcessed = c.PostProcessed
                };
            }

            bool ok = sRanges.TryRepair(entries, out var repaired, null, relaxByExempt: false, protectedTypes: ProtectedSet);
            if (!ok && hasPostProcessed)
                ok = sRanges.TryRepair(entries, out repaired, null, relaxByExempt: true, protectedTypes: ProtectedSet);

            var check = new (string Type, bool PostProcessed)[stripLocals.Count];
            for (int j = 0; j < stripLocals.Count; j++)
            {
                types[stripLocals[j]] = repaired[j];
                check[j] = (repaired[j], entries[j].PostProcessed);
            }
            string stripViolation = sRanges.Violation(check, ignoreExempt: false);
            if (!string.IsNullOrEmpty(stripViolation))
            {
                firstViolation ??= $"条带 {pair.Key}：{stripViolation}";
                if (!commitBestEffort)
                {
                    violation = firstViolation;
                    return false;
                }
            }
        }

        CommitChanges(cells, indices, types, plan, "template-cell-range");
        if (!string.IsNullOrEmpty(firstViolation))
        {
            violation = firstViolation;
            return false;
        }
        return true;
    }

    private static bool TryApplyJoint(IReadOnlyList<Cell> cells, int[] indices, SecondFloorCellRanges ranges,
        Result plan, out string violation, bool commitBestEffort)
    {
        violation = null;
        bool hasAnyPostProcessed = indices.Any(i => cells[i].PostProcessed);
        if (TrySolveJoint(cells, indices, ranges, relaxByExempt: false, out var types, out violation))
        {
            CommitChanges(cells, indices, types, plan, "cell-range");
            return true;
        }
        string[] bestTypes = types;
        if (hasAnyPostProcessed)
        {
            if (TrySolveJoint(cells, indices, ranges, relaxByExempt: true, out var relaxedTypes, out violation))
            {
                CommitChanges(cells, indices, relaxedTypes, plan, "cell-range");
                return true;
            }
            if (relaxedTypes != null) bestTypes = relaxedTypes;
        }
        if (commitBestEffort && bestTypes != null) CommitChanges(cells, indices, bestTypes, plan, "cell-range");
        return false;
    }

    private static bool TrySolveJoint(IReadOnlyList<Cell> cells, int[] indices, SecondFloorCellRanges ranges,
        bool relaxByExempt, out string[] resultTypes, out string violation)
    {
        var baseTypes = indices.Select(i => cells[i].Type).ToArray();
        var overrides = new Dictionary<string, (int? Lo, int? Hi, int TargetElite)>(StringComparer.Ordinal);
        bool regionHasEliteBound = ranges.Min("elite").HasValue || ranges.Max("elite").HasValue;

        string[] working = baseTypes;
        for (int iter = 0; iter < 5; iter++)
        {
            working = SolveJointOnce(cells, indices, working, ranges, relaxByExempt, overrides, out var stripViolations, out string regionViol);
            if (string.IsNullOrEmpty(regionViol) && stripViolations.Count == 0)
            {
                resultTypes = working;
                violation = null;
                return true;
            }
            if (!regionHasEliteBound || iter == 4 || stripViolations.Count == 0)
            {
                resultTypes = working;
                violation = !string.IsNullOrEmpty(regionViol) ? regionViol : stripViolations[0].Message;
                return false;
            }
            bool adjusted = false;
            foreach (var sv in stripViolations)
            {
                if (!sv.BattleViolated) continue;
                overrides.TryGetValue(sv.StripId, out var prev);
                if (sv.BattleExceedsMax && sv.CurrentElite > 0)
                {
                    overrides[sv.StripId] = (prev.Lo, sv.CurrentElite - 1, sv.CurrentElite - 1);
                    adjusted = true;
                }
                else
                {
                    overrides[sv.StripId] = (prev.Lo, prev.Hi, sv.CurrentElite);
                    adjusted = true;
                }
            }
            if (!adjusted)
            {
                resultTypes = working;
                violation = !string.IsNullOrEmpty(regionViol) ? regionViol : stripViolations[0].Message;
                return false;
            }
        }
        resultTypes = working;
        violation = "无法同时满足区域格数范围与单模板地块上下限。";
        return false;
    }

    private struct StripViolationInfo
    {
        public string StripId;
        public string Message;
        public bool BattleViolated;
        public bool BattleExceedsMax;
        public int CurrentElite;
    }

    private static string[] SolveJointOnce(IReadOnlyList<Cell> cells, int[] indices, string[] currentTypes,
        SecondFloorCellRanges ranges, bool relaxByExempt,
        Dictionary<string, (int? Lo, int? Hi, int TargetElite)> eliteOverrides,
        out List<StripViolationInfo> stripViolations, out string regionViolation)
    {
        var graph = new List<List<Edge>>();
        var balance = new List<int>();
        int Node() { graph.Add(new List<Edge>()); balance.Add(0); return graph.Count - 1; }
        Edge Connect(int from, int to, int forward, int reverse = 0)
        {
            var a = new Edge { To = to, Capacity = forward };
            var b = new Edge { To = from, Capacity = reverse, Reverse = a };
            a.Reverse = b;
            graph[from].Add(a); graph[to].Add(b);
            return b;
        }

        int sink = Node(), start = Node(), end = Node();
        var regionBins = new int[Other + 1];
        for (int k = 0; k <= Other; k++) regionBins[k] = Node();
        bool regionHasEliteBound = ranges.Min("elite").HasValue || ranges.Max("elite").HasValue;

        var byStrip = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var regionCounts = new int[Other + 1];
        for (int local = 0; local < indices.Length; local++)
        {
            string sid = cells[indices[local]].Strip;
            if (!byStrip.TryGetValue(sid, out var list)) byStrip[sid] = list = new List<int>();
            list.Add(local);
            int bin = Bin(currentTypes[local]);
            regionCounts[bin]++;
            if (bin == Elite) regionCounts[Battle]++;
        }

        var choices = new List<(int Local, string Type, Edge Flow)>();
        foreach (var pair in byStrip)
        {
            var stripLocals = pair.Value;
            var sRanges = cells[indices[stripLocals[0]]].StripCellRanges;
            if (sRanges == null || !sRanges.Active)
            {
                foreach (int local in stripLocals)
                {
                    var c = cells[indices[local]];
                    string curType = currentTypes[local];
                    if (c.Locked || c.PostProcessed || Protected(curType) || c.Allowed == null || !c.Allowed.Contains(curType)) continue;
                    int curBin = Bin(curType);
                    var seen = new HashSet<int> { curBin };
                    int n = -1;
                    foreach (var t in c.Allowed)
                    {
                        int bin = Bin(t);
                        if (Protected(t) || !seen.Add(bin)) continue;
                        if (n < 0) { n = Node(); Connect(n, regionBins[curBin], 0, 1); }
                        choices.Add((local, t, Connect(n, regionBins[bin], 1)));
                    }
                }
                continue;
            }

            var active = stripLocals.Where(l => !cells[indices[l]].PostProcessed).ToList();
            int exemptCount = relaxByExempt ? stripLocals.Count - active.Count : 0;
            int totalActive = active.Count;

            var sTypes = new HashSet<string>(StringComparer.Ordinal) { "combat", "elite" };
            foreach (string key in sRanges.Bounds.Keys) if (key != "battle") sTypes.Add(key);
            foreach (int local in active)
            {
                sTypes.Add(currentTypes[local]);
                var allowed = cells[indices[local]].Allowed;
                if (allowed != null) foreach (string t in allowed) if (!Protected(t)) sTypes.Add(t);
            }
            var stripTypeBins = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string t in sTypes) stripTypeBins[t] = Node();

            var sCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (int local in active)
            {
                string t = currentTypes[local];
                sCounts[t] = sCounts.TryGetValue(t, out int prev) ? prev + 1 : 1;
            }
            int sCombat = sCounts.TryGetValue("combat", out int sc) ? sc : 0;
            int sElite = sCounts.TryGetValue("elite", out int se) ? se : 0;
            int sBattle = sCombat + sElite;

            foreach (int local in active)
            {
                var c = cells[indices[local]];
                string curType = currentTypes[local];
                if (c.Locked || Protected(curType) || c.Allowed == null || !c.Allowed.Contains(curType)) continue;
                var opts = new List<string>();
                foreach (string t in c.Allowed)
                    if (!Protected(t) && t != curType && !opts.Contains(t)) opts.Add(t);
                if (opts.Count == 0) continue;
                int n = Node();
                Connect(n, stripTypeBins[curType], 0, 1);
                foreach (string t in opts)
                    choices.Add((local, t, Connect(n, stripTypeBins[t], 1)));
            }

            void ConnectBounded(int from, int to, int count, int loRaw, int hiRaw)
            {
                int lo = Math.Min(totalActive, Math.Max(0, loRaw));
                int hi = Math.Min(totalActive, Math.Max(lo, hiRaw));
                int initial = Math.Max(lo, Math.Min(hi, count));
                Connect(from, to, Math.Max(0, hi - initial), Math.Max(0, initial - lo));
                balance[from] += count - initial;
                balance[to] -= count - initial;
            }

            (int Lo, int Hi) SBound(string key)
            {
                if (!sRanges.TryGet(key, out var b)) return (0, totalActive);
                return (b.Min.HasValue ? Math.Max(0, b.Min.Value - exemptCount) : 0, b.Max ?? totalActive);
            }

            bool stripHasBattleBound = sRanges.TryGet("battle", out var bBound) && (bBound.Min.HasValue || bBound.Max.HasValue);
            var cb = SBound("combat");
            var eb = SBound("elite");
            var bb = SBound("battle");
            if (stripHasBattleBound && !regionHasEliteBound)
            {
                int stripBattleBin = Node();
                ConnectBounded(stripTypeBins["combat"], stripBattleBin, sCombat, cb.Lo, cb.Hi);
                ConnectBounded(stripTypeBins["elite"], stripBattleBin, sElite, eb.Lo, eb.Hi);
                ConnectBounded(stripBattleBin, regionBins[Battle], sBattle, bb.Lo, bb.Hi);
            }
            else
            {
                bool hasOv = eliteOverrides.TryGetValue(pair.Key, out var ov);
                int eliteLo = hasOv && ov.Lo.HasValue ? ov.Lo.Value : eb.Lo;
                int eliteHi = Math.Min(hasOv && ov.Hi.HasValue ? ov.Hi.Value : eb.Hi, bb.Hi);
                int curElite = hasOv ? ov.TargetElite : sElite;
                int combatLo = stripHasBattleBound ? Math.Max(cb.Lo, bb.Lo - curElite) : cb.Lo;
                int combatHi = stripHasBattleBound ? Math.Min(cb.Hi, Math.Max(0, bb.Hi - curElite)) : cb.Hi;
                ConnectBounded(stripTypeBins["elite"], regionBins[Elite], sElite, eliteLo, eliteHi);
                ConnectBounded(stripTypeBins["combat"], regionBins[Battle], sCombat, combatLo, combatHi);
            }

            foreach (var kv in stripTypeBins)
            {
                if (kv.Key == "combat" || kv.Key == "elite") continue;
                var b = SBound(kv.Key);
                int cnt = sCounts.TryGetValue(kv.Key, out int v) ? v : 0;
                ConnectBounded(kv.Value, regionBins[Bin(kv.Key)], cnt, b.Lo, b.Hi);
            }
        }

        for (int k = 0; k < Keys.Length; k++)
        {
            int from = regionBins[k];
            int to = k == Elite ? regionBins[Battle] : sink;
            int lo = Math.Min(indices.Length, ranges.Min(Keys[k]) ?? 0);
            int hi = Math.Min(indices.Length, ranges.Max(Keys[k]) ?? indices.Length);
            int initial = Math.Max(lo, Math.Min(hi, regionCounts[k]));
            Connect(from, to, Math.Max(0, hi - initial), Math.Max(0, initial - lo));
            balance[from] += regionCounts[k] - initial;
            balance[to] -= regionCounts[k] - initial;
        }
        int other = indices.Length - regionCounts[Battle] - regionCounts[Reward] - regionCounts[Event];
        Connect(regionBins[Other], sink, Math.Max(0, indices.Length - other), Math.Max(0, other));
        for (int i = 0; i < balance.Count; i++)
        {
            if (balance[i] > 0) Connect(start, i, balance[i]);
            if (balance[i] < 0) Connect(i, end, -balance[i]);
        }

        RunMaxFlow(graph, start, end);
        var nextTypes = (string[])currentTypes.Clone();
        foreach (var option in choices) if (option.Flow.Capacity > 0) nextTypes[option.Local] = option.Type;

        regionViolation = ranges.Violation(nextTypes);
        stripViolations = new List<StripViolationInfo>();
        foreach (var pair in byStrip)
        {
            var sRanges = cells[indices[pair.Value[0]]].StripCellRanges;
            if (sRanges == null || !sRanges.Active) continue;
            var check = pair.Value.Select(l => (nextTypes[l], cells[indices[l]].PostProcessed)).ToArray();
            string msg = sRanges.Violation(check, ignoreExempt: !relaxByExempt);
            if (!string.IsNullOrEmpty(msg))
            {
                int curElite = check.Count(x => !x.PostProcessed && x.Item1 == "elite");
                int curBattle = check.Count(x => !x.PostProcessed && (x.Item1 == "combat" || x.Item1 == "elite"));
                bool hasBattle = sRanges.TryGet("battle", out var bb);
                int relax = relaxByExempt ? check.Count(x => x.PostProcessed) : 0;
                int effMin = bb.Min.HasValue ? Math.Max(0, bb.Min.Value - relax) : 0;
                bool battleViol = hasBattle && (curBattle < effMin || (bb.Max.HasValue && curBattle > bb.Max.Value));
                stripViolations.Add(new StripViolationInfo
                {
                    StripId = pair.Key,
                    Message = $"条带 {pair.Key}：{msg}",
                    BattleViolated = battleViol,
                    BattleExceedsMax = hasBattle && bb.Max.HasValue && curBattle > bb.Max.Value,
                    CurrentElite = curElite
                });
            }
        }
        return nextTypes;
    }

    private static void RunMaxFlow(List<List<Edge>> graph, int start, int end)
    {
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
    }

    private static void CommitChanges(IReadOnlyList<Cell> cells, int[] indices, string[] types, Result plan, string reason)
    {
        for (int i = 0; i < indices.Length; i++)
        {
            var c = cells[indices[i]];
            if (c.Type == types[i]) continue;
            plan.Changes.Add((indices[i], c.X, c.Y, c.Strip, c.Type, types[i], reason));
            c.Type = types[i];
        }
    }
}
