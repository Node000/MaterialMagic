using System;
using System.Collections.Generic;
using System.Linq;
using Cell = SecondFloorGuaranteePlanner.Cell;
using Result = SecondFloorGuaranteePlanner.Result;

// Residual network as in PlotWeave's cell-range-planner.js. A cell starts with its roll;
// alternate edges exist only for distinct categories in its positive-weight pool.
internal static class SecondFloorCellRangePlanner
{
    private static readonly string[] Keys = { "battle", "elite", "reward", "event" };
    private const int Battle = 0, Elite = 1, Reward = 2, Event = 3, Other = 4;
    private static int Bin(string type) => type == "combat" ? Battle : type == "elite" ? Elite :
        type == "reward" ? Reward : type == "event" ? Event : Other;
    private static bool Protected(string type) => type == "spawn" || type == "teleport" || type == "shop" || type == "rest";

    private sealed class Edge
    {
        public int To, Capacity;
        public Edge Reverse;
    }

    internal static bool TryApply(IReadOnlyList<Cell> cells, int slot, SecondFloorCellRanges ranges, Result plan, out string violation)
    {
        violation = null;
        if (slot < 0 || !ranges.Active) return true;
        var indices = Enumerable.Range(0, cells.Count).Where(i => cells[i].Region == slot).ToArray();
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

        // Elite flows through the battle bound too. Clamp capacities to the physical
        // size, but check original (possibly impossible) bounds before committing.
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

        var previous = new Edge[graph.Count];
        var queue = new Queue<int>();
        for (;;)
        {
            Array.Clear(previous, 0, previous.Length);
            queue.Clear(); queue.Enqueue(start);
            while (queue.Count > 0 && previous[end] == null)
            {
                int from = queue.Dequeue();
                foreach (var e in graph[from])
                {
                    if (e.Capacity <= 0 || e.To == start || previous[e.To] != null) continue;
                    previous[e.To] = e; queue.Enqueue(e.To);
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
        foreach (var option in choices) if (option.Flow.Capacity > 0) types[option.Local] = option.Type;
        violation = ranges.Violation(types);
        if (!string.IsNullOrEmpty(violation)) return false;
        for (int i = 0; i < indices.Length; i++)
        {
            var c = cells[indices[i]];
            if (c.Type == types[i]) continue;
            plan.Changes.Add((indices[i], c.X, c.Y, c.Strip, c.Type, types[i], "cell-range"));
            c.Type = types[i];
        }
        return true;
    }
}
