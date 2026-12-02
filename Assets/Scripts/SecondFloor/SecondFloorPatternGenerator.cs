using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Random = System.Random;
using Template = SecondFloorPatternLibrary.Template;
using Variant = SecondFloorPatternLibrary.Variant;

/// <summary>Native three-slot layout generator. Its result is the same physical model used to read a PlotWeave snapshot.</summary>
internal static partial class SecondFloorPatternGenerator
{
    internal sealed class AssemblyFailedException : InvalidOperationException
    {
        public AssemblyFailedException(string message) : base(message) { }
    }

    private static readonly Vector2Int[] Directions = { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };
    private const int LayoutAttempts = 20;
    private const int MultiRegionLayoutAttempts = 32;
    private const int RegionAttempts = 6;
    private const int PlacementProbes = 2000;

    internal readonly struct SlotSettings
    {
        public readonly string RegionTypeId;
        public readonly int StripCount;
        public readonly int MaxNoLoop;
        private readonly HashSet<string> allowed;
        private readonly bool exact;
        public readonly SecondFloorPatternLibrary PatternLibrary;
        public readonly TopologyOptions? LocalTopology;
        public readonly SecondFloorMapPools.RingSpacing? LocalSpacing;
        public readonly SecondFloorMapPools.BudgetTargets? LocalBudget;
        public readonly SecondFloorMapPools.GuaranteeSettings? LocalGuarantees;
        public readonly SecondFloorCellRanges CellRanges;
        public bool Allows(Template t) => t.MatchesRegion(RegionTypeId) &&
            ((t.Role == "bridge" && PatternLibrary != null) || allowed == null || allowed.Contains(exact ? t.Id : t.FamilyId));
        public SlotSettings(string regionTypeId, int stripCount, int maxNoLoop, IReadOnlyList<string> families = null, IReadOnlyList<string> ids = null,
            SecondFloorPatternLibrary patternLibrary = null, TopologyOptions? localTopology = null,
            SecondFloorMapPools.RingSpacing? localSpacing = null, SecondFloorMapPools.BudgetTargets? localBudget = null,
            SecondFloorMapPools.GuaranteeSettings? localGuarantees = null, SecondFloorCellRanges cellRanges = default)
        {
            CellRanges = cellRanges;
            PatternLibrary = patternLibrary;
            LocalTopology = localTopology;
            LocalSpacing = localSpacing;
            LocalBudget = localBudget;
            LocalGuarantees = localGuarantees;
            exact = ids != null;
            families = ids ?? families;
            allowed = families == null ? null : new HashSet<string>(families, StringComparer.Ordinal);
            RegionTypeId = regionTypeId; StripCount = stripCount; MaxNoLoop = maxNoLoop;
        }
    }

    internal readonly struct TopologyOptions
    {
        public readonly int? SpawnRegionSlot;
        public readonly int MinCycleLength;
        public readonly int MinLoopsPerRegion;
        public readonly double ExtraLoopChance;
        public readonly double Looseness;
        public readonly bool AllowCrossing;
        public readonly double CrossChance;
        public readonly bool LocalClustering;
        public readonly IReadOnlyList<(int From, int To)> RegionLinks;
        public readonly SecondFloorMapPools.GuaranteeSettings Guarantees;
        public readonly IReadOnlyList<SecondFloorMapPools.TeleportOutSpec> TeleportsOut;
        public readonly IReadOnlyList<SecondFloorMapPools.EntryPointSpec> EntryPoints;

        public static readonly TopologyOptions Legacy = new TopologyOptions(0, 3, 0d, false);

        public TopologyOptions(int? spawnRegionSlot, int minCycleLength, double extraLoopChance, bool localClustering)
            : this(spawnRegionSlot, minCycleLength, extraLoopChance, localClustering, null, SecondFloorMapPools.GuaranteeSettings.None, null, null)
        {
        }

        public TopologyOptions(int? spawnRegionSlot, int minCycleLength, double extraLoopChance, bool localClustering,
            IReadOnlyList<(int From, int To)> regionLinks, SecondFloorMapPools.GuaranteeSettings guarantees,
            IReadOnlyList<SecondFloorMapPools.TeleportOutSpec> teleportsOut,
            IReadOnlyList<SecondFloorMapPools.EntryPointSpec> entryPoints,
            int minLoopsPerRegion = 1, double looseness = 0d, bool allowCrossing = false, double crossChance = 0d)
        {
            SpawnRegionSlot = spawnRegionSlot;
            MinCycleLength = Math.Max(3, minCycleLength);
            MinLoopsPerRegion = Math.Max(1, Math.Min(8, minLoopsPerRegion));
            ExtraLoopChance = Math.Max(0d, Math.Min(1d, extraLoopChance));
            Looseness = Math.Max(0d, Math.Min(1d, looseness));
            AllowCrossing = allowCrossing;
            CrossChance = Math.Max(0d, Math.Min(1d, crossChance));
            LocalClustering = localClustering;
            RegionLinks = regionLinks;
            Guarantees = guarantees;
            TeleportsOut = teleportsOut;
            EntryPoints = entryPoints;
        }
    }

    internal sealed class Layout
    {
        public SecondFloorFloorMap Map { get; }
        public double Resource { get; }
        public double Difficulty { get; }
        public int SpawnRegionSlot { get; }
        internal IReadOnlyList<(double Resource, double Difficulty)> SlotMetrics { get; }
        internal IReadOnlyList<Strip> Strips { get; }
        internal IReadOnlyList<Join> Joins { get; }
        internal SecondFloorGuaranteePlanner.Result GuaranteePlan { get; set; }

        internal Layout(SecondFloorFloorMap map, List<Strip> strips, List<Join> joins, double resource, double difficulty, int spawnRegionSlot = 0,
            (double Resource, double Difficulty)[] slotMetrics = null)
        {
            SlotMetrics = Array.AsReadOnly(slotMetrics ?? Array.Empty<(double, double)>());
            Map = map; Strips = strips.AsReadOnly(); Joins = joins.AsReadOnly();
            Resource = resource;
            Difficulty = difficulty;
            SpawnRegionSlot = spawnRegionSlot;
        }
    }

    internal sealed class Strip
    {
        public readonly int Index;
        public readonly int Slot;
        public readonly Template Template;
        public readonly Variant Variant;
        public readonly Vector2Int Origin;
        public Strip(int index, int slot, Template template, Variant variant, Vector2Int origin)
        {
            Index = index; Slot = slot; Template = template; Variant = variant; Origin = origin;
        }
        public Strip Move(Vector2Int offset) => new Strip(Index, Slot, Template, Variant, Origin + offset);
        public IEnumerable<Vector2Int> Positions => Variant.Cells.Select(c => Origin + c.Position);
    }

    internal readonly struct Join
    {
        public readonly int Left, Right;
        public readonly Vector2Int From, To;
        public bool IsCross => From == To;
        public Join(int left, int right, Vector2Int from, Vector2Int to)
        {
            Left = left; Right = right; From = from; To = to;
        }
        public Join Move(Vector2Int offset) => new Join(Left, Right, From + offset, To + offset);
    }

    private sealed class Region
    {
        public readonly SlotSettings Settings;
        public string TypeId => Settings.RegionTypeId;
        public readonly List<Strip> Strips = new List<Strip>();
        public readonly List<Join> Joins = new List<Join>();
        public Region(SlotSettings settings) => Settings = settings;

        public Region RotateQuarterTurns(int turns)
        {
            int t = ((turns % 4) + 4) % 4;
            if (t == 0) return this;
            Vector2Int Rot(Vector2Int p) =>
                t == 1 ? new Vector2Int(p.y, -p.x) :
                t == 2 ? new Vector2Int(-p.x, -p.y) :
                         new Vector2Int(-p.y, p.x);

            var r = new Region(Settings);
            foreach (var s in Strips)
            {
                var rotCells = new SecondFloorPatternLibrary.Cell[s.Variant.Cells.Count];
                for (int i = 0; i < rotCells.Length; i++)
                {
                    var c = s.Variant.Cells[i];
                    rotCells[i] = c.At(Rot(s.Origin + c.Position), i);
                }
                var rotEdges = new SecondFloorPatternLibrary.Edge[s.Variant.Edges.Count];
                for (int i = 0; i < rotEdges.Length; i++)
                {
                    var e = s.Variant.Edges[i];
                    rotEdges[i] = new SecondFloorPatternLibrary.Edge(rotCells[e.AIndex], rotCells[e.BIndex]);
                }
                var rotVar = new Variant((s.Variant.QuarterTurns + t) % 4, rotCells, rotEdges);
                r.Strips.Add(new Strip(s.Index, s.Slot, s.Template, rotVar, Vector2Int.zero));
            }
            foreach (var j in Joins)
            {
                r.Joins.Add(new Join(j.Left, j.Right, Rot(j.From), Rot(j.To)));
            }
            return r;
        }
    }

    internal static Layout Generate(SecondFloorPatternLibrary library, IReadOnlyList<SlotSettings> slots, int seed,
        int baseLevel, float levelPerHop, int maxLevel, Func<Layout, double> targetDistance = null, string mapId = null,
        SecondFloorMapPools.RingSpacing spacing = SecondFloorMapPools.RingSpacing.Legacy) =>
        Generate(library, slots, seed, baseLevel, levelPerHop, maxLevel, targetDistance, mapId, spacing, TopologyOptions.Legacy);

    internal static Layout Generate(SecondFloorPatternLibrary library, IReadOnlyList<SlotSettings> slots, int seed,
        int baseLevel, float levelPerHop, int maxLevel, Func<Layout, double> targetDistance, string mapId,
        SecondFloorMapPools.RingSpacing spacing, TopologyOptions topology)
    {
        if (library == null) throw new ArgumentNullException(nameof(library));
        if (slots == null || slots.Count < 1 || slots.Count > 12) throw new ArgumentException("Expected 1 to 12 ordered region slots.", nameof(slots));
        if (baseLevel < 1 || maxLevel < baseLevel || levelPerHop < 0 || float.IsNaN(levelPerHop) || float.IsInfinity(levelPerHop))
            throw new ArgumentException("Invalid floor level progression.");

        int regionCount = slots.Count;
        var regionLinks = topology.RegionLinks ?? SecondFloorMapPools.DefaultRegionLinks(regionCount);
        int minCycleLength = Math.Max(3, topology.MinCycleLength);
        var pools = new Template[regionCount][];
        var spawnsBySlot = new Template[regionCount][];
        for (int i = 0; i < regionCount; i++)
        {
            var setting = slots[i];
            if (string.IsNullOrWhiteSpace(setting.RegionTypeId) || setting.StripCount < 3 || setting.StripCount > 24 || setting.MaxNoLoop < 0)
                throw new ArgumentException($"Invalid settings for region slot {i}.", nameof(slots));
            pools[i] = (setting.PatternLibrary ?? library).FamilyRoots.Where(t => t.Role == "normal" && Capacity(t) > 0 && t.FamilyVersions.Any(setting.Allows)).ToArray();
            spawnsBySlot[i] = pools[i].Where(t => t.SpawnEligible && t.Variants[0].Cells.Count(c => c.Type == "spawn") == 1).ToArray();
        }

        string Label(int slot) => $"区域 {(char)('A' + slot)} ({slots[slot].RegionTypeId})";
        int spawnSlot;
        if (topology.SpawnRegionSlot.HasValue)
        {
            spawnSlot = topology.SpawnRegionSlot.Value;
            if (spawnSlot < 0 || spawnSlot >= regionCount)
                throw new ArgumentException($"Invalid spawn region slot {spawnSlot}.", nameof(topology));
        }
        else
        {
            var tier1Eligible = Enumerable.Range(0, regionCount)
                .Where(i => spawnsBySlot[i].Length > 0 && !slots[i].RegionTypeId.EndsWith("_2", StringComparison.Ordinal) && !slots[i].RegionTypeId.EndsWith("_3", StringComparison.Ordinal))
                .ToArray();
            var eligibleSpawnSlots = tier1Eligible.Length > 0
                ? tier1Eligible
                : Enumerable.Range(0, regionCount).Where(i => spawnsBySlot[i].Length > 0).ToArray();
            if (eligibleSpawnSlots.Length == 0)
                throw new InvalidOperationException($"{string.Join("、", Enumerable.Range(0, regionCount).Select(Label))} 均无可用出生条带，请至少在一个区域启用含一个出生格的出生模板。");
            spawnSlot = eligibleSpawnSlots[new Random(seed ^ 0x5350574E).Next(eligibleSpawnSlots.Length)];
        }

        for (int i = 0; i < regionCount; i++)
        {
            if (pools[i].Sum(t => t.SpawnEligible || HasSpawnCell(t) || t.NoLoop ? 0 : Capacity(t)) < (i == spawnSlot ? 2 : 3))
                throw new InvalidOperationException($"{Label(i)} 的普通条带不足以成环，请启用更多可成环的非出生普通条带。");
        }
        var spawns = spawnsBySlot[spawnSlot];
        if (spawns.Length == 0) throw new InvalidOperationException($"{Label(spawnSlot)} 没有可用出生条带，请启用含一个出生格的出生模板。");
        var bridges = library.FamilyRoots.Where(t => t.Role == "bridge" && !HasSpawnCell(t) && Capacity(t) > 0).ToArray();
        foreach (var (u, v) in regionLinks)
        {
            if (!bridges.Any(t => t.FamilyVersions.Any(vt => slots[u].Allows(vt) && slots[v].Allows(vt))))
                throw new InvalidOperationException($"{Label(u)} 与 {Label(v)} 没有共同可用的桥接条带，请在两区启用同一个适用的桥接模板。");
        }

        var normalizedTopology = new TopologyOptions(spawnSlot, minCycleLength, topology.ExtraLoopChance, topology.LocalClustering,
            regionLinks, topology.Guarantees, topology.TeleportsOut, topology.EntryPoints,
            topology.MinLoopsPerRegion, topology.Looseness, topology.AllowCrossing, topology.CrossChance);
        var random = new Random(seed);
        // Content choices must not perturb the seeded root ordering or geometry search.
        var versionRandom = new Random(seed ^ 0x56455253);
        int regionsBuilt = 0;
        int fullLayouts = 0;
        Layout closest = null;
        int bestLoopDeficit = int.MaxValue;
        int bestContentViolations = int.MaxValue;
        int fewestMissing = int.MaxValue;
        string lastContentConflict = null;
        bool hasCellRanges = slots.Any(slot => slot.CellRanges.Active);
        bool hasLocalGuarantees = slots.Any(slot => slot.LocalGuarantees.HasValue);
        double closestDistance = double.PositiveInfinity;
        double closestContact = double.PositiveInfinity;
        bool improveSpacing = spacing != SecondFloorMapPools.RingSpacing.Legacy;
        int spacingSamples = 0;
        int totalTargetStrips = slots.Sum(s => s.StripCount);
        int regionRetries = totalTargetStrips >= 50 ? 2 : RegionAttempts;
        int maxFullLayouts = totalTargetStrips >= 50 ? 2 : 8;
        int maxAttempts = totalTargetStrips >= 50 ? 6 : (regionCount >= 4 ? MultiRegionLayoutAttempts : LayoutAttempts);
        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            var regions = new Region[regionCount];
            var counts = new Dictionary<string, int>();
            var byLibrary = new Dictionary<SecondFloorPatternLibrary, Dictionary<string, int>> { [library] = counts };
            int nextIndex = 0;
            bool allBuilt = true;
            int attemptLoopDeficit = 0;
            for (int i = 0; i < regionCount; i++)
            {
                var slot = slots[i];
                var source = slot.PatternLibrary ?? library;
                if (!byLibrary.TryGetValue(source, out var sourceCounts)) byLibrary[source] = sourceCounts = new Dictionary<string, int>();
                var regionTopology = slot.LocalTopology ?? normalizedTopology;
                int targetLoops = Math.Max(1, regionTopology.MinLoopsPerRegion);
                Region bestRegion = null;
                int bestCycles = -1;
                for (int retry = 0; retry < regionRetries; retry++)
                {
                    var candidate = TryBuildRegion(slot, i, i == spawnSlot, nextIndex, pools[i], spawns, sourceCounts, random, versionRandom,
                        retry < regionRetries - 1 ? slot.LocalSpacing ?? spacing : SecondFloorMapPools.RingSpacing.Legacy, regionTopology);
                    if (candidate == null) continue;
                    int cycles = candidate.Joins.Count - candidate.Strips.Count + 1;
                    if (bestRegion == null || cycles > bestCycles || (cycles == bestCycles && candidate.Strips.Count > bestRegion.Strips.Count))
                    {
                        bestRegion = candidate;
                        bestCycles = cycles;
                    }
                    if (cycles >= targetLoops) break;
                }
                if (bestRegion == null) { allBuilt = false; break; }
                regions[i] = bestRegion;
                attemptLoopDeficit += Math.Max(0, targetLoops - bestCycles);
                foreach (var strip in regions[i].Strips) RecordUse(sourceCounts, strip.Template);
                nextIndex += regions[i].Strips.Count;
            }
            if (!allBuilt) continue;
            regionsBuilt++;
            if (!TryAssembleGraph(regions, regionLinks, bridges, counts, random, versionRandom, out var strips, out var joins)) continue;
            // Per-attempt content stream: retries must not change which types a successful layout draws.
            var contentRandom = new Random(seed ^ 0x54595045 ^ attempt);
            var layout = BuildLayout(mapId ?? $"pattern-preview-{seed}", strips, joins, library, baseLevel, levelPerHop,
                maxLevel, contentRandom, spawnSlot, normalizedTopology, slots, hasCellRanges, out string conflict, out int contentViolations);
            if (layout == null) { lastContentConflict = conflict; continue; }
            double distance = targetDistance?.Invoke(layout) ?? 0;
            for (int i = 0; i < slots.Count; i++)
            {
                var metrics = layout.SlotMetrics[i];
                distance += slots[i].LocalBudget?.GetDistance(metrics.Resource, metrics.Difficulty) ?? 0d;
            }
            int missing = (hasLocalGuarantees || hasCellRanges) ? layout.GuaranteePlan.Missing.Sum(m => m.Count) : 0;
            if (!improveSpacing && attemptLoopDeficit == 0 && contentViolations == 0 && distance == 0 && missing == 0) return layout;
            double contact = improveSpacing ? FloorContactCost(layout, spacing) : 0;
            bool isBetter = closest == null
                || attemptLoopDeficit < bestLoopDeficit
                || (attemptLoopDeficit == bestLoopDeficit && contentViolations < bestContentViolations)
                || (attemptLoopDeficit == bestLoopDeficit && contentViolations == bestContentViolations && missing < fewestMissing)
                || (attemptLoopDeficit == bestLoopDeficit && contentViolations == bestContentViolations && missing == fewestMissing &&
                    (distance < closestDistance || (distance == closestDistance && contact < closestContact)));
            if (isBetter)
            {
                closest = layout;
                bestLoopDeficit = attemptLoopDeficit;
                bestContentViolations = contentViolations;
                fewestMissing = missing;
                closestDistance = distance;
                closestContact = contact;
            }
            // Budget stays the first priority; within it compare a few complete valid layouts.
            if (improveSpacing && attemptLoopDeficit == 0 && contentViolations == 0 && missing == 0 && distance == 0 &&
                (++spacingSamples >= (spacing == SecondFloorMapPools.RingSpacing.Spacious ? 5 : 4) || contact == 0)) break;
            if (++fullLayouts >= maxFullLayouts) break;
        }
        if (closest != null) return closest;
        if (improveSpacing && totalTargetStrips < 50) return Generate(library, slots, seed, baseLevel, levelPerHop, maxLevel, targetDistance, mapId,
            SecondFloorMapPools.RingSpacing.Legacy, normalizedTopology);
        if (lastContentConflict != null) throw new AssemblyFailedException($"地图种子 {seed} 未找到满足区域格数和保底要求的候选：{lastContentConflict}");
        throw new AssemblyFailedException($"Cannot assemble floor for seed {seed}: {regionsBuilt}/{maxAttempts} attempts built all {regionCount} rings, with no valid bridged layout. Check region pattern eligibility, limits and shapes.");
    }

    private static Region TryBuildRegion(SlotSettings settings, int slot, bool isSpawnSlot, int startIndex, Template[] templates,
        Template[] spawnTemplates, Dictionary<string, int> used, Random random, Random versionRandom,
        SecondFloorMapPools.RingSpacing spacing, TopologyOptions topology)
    {
        var region = new Region(settings);
        var count = new Dictionary<string, int>(used);
        var owners = new Dictionary<Vector2Int, (Strip Strip, bool IsPort)>();
        var crossPositions = new HashSet<Vector2Int>();
        bool ring = false;
        int noLoopCount = 0;
        int effectiveMinCycle = Math.Min(Math.Max(3, topology.MinCycleLength), settings.StripCount);
        int targetMinLoops = Math.Max(1, topology.MinLoopsPerRegion);
        bool useMinCycleCheck = effectiveMinCycle > 3;
        bool useExtraLoops = topology.ExtraLoopChance > 0d || targetMinLoops > 1;
        bool useLooseness = topology.Looseness > 0d;
        bool useCrossing = topology.AllowCrossing && topology.CrossChance > 0d;
        bool useClustering = topology.LocalClustering && settings.StripCount >= 5;
        int clusterQuota = useClustering ? Math.Min(3, Math.Max(2, settings.StripCount * 2 / 5)) : 0;
        var clusterStrips = new HashSet<int>();
        int clusterPlaced = 0;

        var firstRoot = WeightedOrder(isSpawnSlot ? spawnTemplates : templates.Where(t => !t.SpawnEligible && !HasSpawnCell(t) && !t.NoLoop), random)
            .FirstOrDefault(t => Used(count, t) < Capacity(t));
        if (firstRoot == null) return null;
        var first = SelectVersion(firstRoot.FamilyVersions.Where(settings.Allows).ToArray(), versionRandom);
        var firstVariants = PlacementVariants(first);
        Add(new Strip(startIndex, slot, first, firstVariants[random.Next(firstVariants.Count)], Vector2Int.zero));
        while (region.Strips.Count < settings.StripCount)
        {
            int left = settings.StripCount - region.Strips.Count;
            int cycleCount = region.Joins.Count - region.Strips.Count + 1;
            // Respect minCycleLength & minLoopsPerRegion: close cycles once enough strips exist.
            bool needPrimaryRing = !ring && region.Strips.Count >= effectiveMinCycle - 1;
            bool needMoreLoops = cycleCount < targetMinLoops && region.Strips.Count >= effectiveMinCycle - 1;
            bool tryClose = needPrimaryRing || needMoreLoops;
            bool allowNoLoopNow = ring && cycleCount >= targetMinLoops && noLoopCount < settings.MaxNoLoop;
            var eligible = WeightedOrder(templates.Where(t => !t.SpawnEligible && !HasSpawnCell(t) && Used(count, t) < Capacity(t) &&
                (!t.NoLoop || allowNoLoopNow)), random)
                .Select(root => SelectVersion(root.FamilyVersions.Where(settings.Allows).ToArray(), versionRandom)).ToArray();
            if (tryClose && TryPlace(eligible, 2)) continue;
            if ((needPrimaryRing && left == 1) || !TryPlace(eligible, 1)) return null;
        }
        if (!ring) return null;

        // Post-placement pass: satisfy minLoopsPerRegion first, then open extra doors by extraLoopChance.
        if (useExtraLoops)
        {
            AddExtraAdjacentDoors();
        }
        return region;

        int ShortestStripPath(int fromIndex, int toIndex)
        {
            if (fromIndex == toIndex) return 0;
            var visited = new HashSet<int> { fromIndex };
            var queue = new Queue<(int Id, int Dist)>();
            queue.Enqueue((fromIndex, 0));
            while (queue.Count > 0)
            {
                var (cur, dist) = queue.Dequeue();
                foreach (var j in region.Joins)
                {
                    int nxt = j.Left == cur ? j.Right : j.Right == cur ? j.Left : -1;
                    if (nxt < 0) continue;
                    if (nxt == toIndex) return dist + 1;
                    if (visited.Add(nxt)) queue.Enqueue((nxt, dist + 1));
                }
            }
            return int.MaxValue / 4;
        }

        int StripDegree(int stripIndex)
        {
            int deg = 0;
            foreach (var j in region.Joins)
                if (j.Left == stripIndex || j.Right == stripIndex) deg++;
            return deg;
        }

        bool HasJoin(int a, int b)
        {
            foreach (var j in region.Joins)
                if ((j.Left == a && j.Right == b) || (j.Left == b && j.Right == a)) return true;
            return false;
        }

        void Add(Strip strip)
        {
            bool restricted = strip.Variant.Cells.Any(c => c.IsPortal);
            foreach (var cell in strip.Variant.Cells)
            {
                var pos = strip.Origin + cell.Position;
                if (owners.ContainsKey(pos))
                    crossPositions.Add(pos);
                else
                    owners.Add(pos, (strip, !restricted || cell.IsPortal));
            }
            region.Strips.Add(strip);
            RecordUse(count, strip.Template);
            if (strip.Template.NoLoop) noLoopCount++;
            else if (useClustering && clusterStrips.Count == 0 && region.Strips.Count >= 2)
                clusterStrips.Add(strip.Index);
        }

        void AddExtraAdjacentDoors()
        {
            var pairDoors = new Dictionary<(int, int), List<Join>>();
            foreach (var pair in owners)
            {
                var a = pair.Value;
                if (!a.IsPort || a.Strip.Template.NoLoop) continue;
                foreach (var d in Directions)
                {
                    var neighborPos = pair.Key + d;
                    if (!owners.TryGetValue(neighborPos, out var b) || !b.IsPort || b.Strip.Template.NoLoop) continue;
                    if (a.Strip.Index >= b.Strip.Index) continue;
                    if (HasJoin(a.Strip.Index, b.Strip.Index)) continue;
                    var key = (a.Strip.Index, b.Strip.Index);
                    if (!pairDoors.TryGetValue(key, out var list)) pairDoors.Add(key, list = new List<Join>());
                    list.Add(new Join(a.Strip.Index, b.Strip.Index, pair.Key, neighborPos));
                }
            }
            var ranked = pairDoors.Keys
                .Select(k => (Key: k, Leaf: (StripDegree(k.Item1) <= 1 ? 1 : 0) + (StripDegree(k.Item2) <= 1 ? 1 : 0),
                    Dist: ShortestStripPath(k.Item1, k.Item2)))
                .Where(x => x.Dist + 1 >= effectiveMinCycle)
                .OrderByDescending(x => x.Leaf)
                .ThenByDescending(x => x.Dist)
                .ToArray();
            foreach (var item in ranked)
            {
                if (HasJoin(item.Key.Item1, item.Key.Item2)) continue;
                if (ShortestStripPath(item.Key.Item1, item.Key.Item2) + 1 < effectiveMinCycle) continue;
                int cycleCount = region.Joins.Count - region.Strips.Count + 1;
                bool mustOpen = cycleCount < targetMinLoops;
                if (!mustOpen && random.NextDouble() >= topology.ExtraLoopChance) continue;
                var doors = pairDoors[item.Key];
                region.Joins.Add(doors[random.Next(doors.Count)]);
            }
        }

        bool TryPlace(Template[] candidates, int requiredJoins)
        {
            var anchors = owners.Where(p => p.Value.IsPort && !p.Value.Strip.Template.NoLoop)
                .SelectMany(p => Directions.Where(d => !owners.ContainsKey(p.Key + d)).Select(d => p.Key + d))
                .Distinct().OrderBy(_ => random.Next()).ToArray();
            int probes = PlacementProbes;
            bool inClusterPhase = useClustering && clusterStrips.Count > 0 && clusterPlaced < clusterQuota && requiredJoins == 1;
            bool improve = spacing != SecondFloorMapPools.RingSpacing.Legacy || inClusterPhase || useExtraLoops || useLooseness;
            int index = startIndex + region.Strips.Count;
            Func<int, int, bool> validCyclePair = useMinCycleCheck
                ? (a, b) => ShortestStripPath(a, b) + 2 >= effectiveMinCycle
                : (Func<int, int, bool>)null;

            // 预计算当前区域质心（供 looseness 松散度评分使用）
            double centroidX = 0d, centroidY = 0d;
            if (useLooseness && owners.Count > 0)
            {
                foreach (var pos in owners.Keys) { centroidX += pos.x; centroidY += pos.y; }
                centroidX /= owners.Count;
                centroidY /= owners.Count;
            }

            // 若开启交叉且本步允许交叉，先按 crossChance 尝试单格正交交叉放置
            bool tryCrossFirst = useCrossing && requiredJoins == 1 && random.NextDouble() < topology.CrossChance;
            if (tryCrossFirst)
            {
                int crossProbes = 400;
                var crossHosts = owners
                    .Where(p => p.Value.IsPort && !p.Value.Strip.Template.NoLoop && !crossPositions.Contains(p.Key))
                    .OrderBy(_ => random.Next())
                    .ToArray();
                foreach (var template in candidates)
                {
                    if (template.NoLoop) continue;
                    foreach (var variant in PlacementVariants(template).OrderBy(_ => random.Next()))
                    {
                        bool restricted = variant.Cells.Any(c => c.IsPortal);
                        var ports = variant.Cells.Where(c => !restricted || c.IsPortal).OrderBy(_ => random.Next()).ToArray();
                        foreach (var hostEntry in crossHosts)
                        {
                            var hostPos = hostEntry.Key;
                            var hostStrip = hostEntry.Value.Strip;
                            bool hostIsEmpty = false;
                            bool hostIsSpawn = false;
                            foreach (var hc in hostStrip.Variant.Cells)
                            {
                                if (hostStrip.Origin + hc.Position == hostPos)
                                {
                                    hostIsEmpty = hc.Type == "empty";
                                    hostIsSpawn = hc.Type == "spawn";
                                    break;
                                }
                            }
                            if (hostIsSpawn) continue;

                            foreach (var port in ports)
                            {
                                if (--crossProbes < 0) goto AfterCross;
                                if (!hostIsEmpty && port.Type != "empty") continue;
                                if (port.Type == "spawn") continue;
                                var origin = hostPos - port.Position;
                                bool overlapOk = true;
                                foreach (var c in variant.Cells)
                                {
                                    var p = origin + c.Position;
                                    if (p == hostPos) continue;
                                    if (owners.ContainsKey(p)) { overlapOk = false; break; }
                                }
                                if (!overlapOk) continue;
                                var crossJoin = new Join(hostStrip.Index, index, hostPos, hostPos);
                                var strip = new Strip(index, slot, template, variant, origin);
                                Add(strip);
                                region.Joins.Add(crossJoin);
                                return true;
                            }
                        }
                    }
                }
            }
            AfterCross:

            foreach (var template in candidates)
            {
                Variant bestVariant = null;
                Vector2Int bestOrigin = default;
                Join[] bestJoins = null;
                double bestScore = double.PositiveInfinity;
                int sampled = 0;
                foreach (var variant in PlacementVariants(template).OrderBy(_ => random.Next()))
                {
                    bool restricted = variant.Cells.Any(c => c.IsPortal);
                    var ports = variant.Cells.Where(c => !restricted || c.IsPortal).OrderBy(_ => random.Next()).ToArray();
                    var tried = new HashSet<Vector2Int>();
                    foreach (var target in anchors)
                    foreach (var port in ports)
                    {
                        var origin = target - port.Position;
                        if (!tried.Add(origin)) continue;
                        if (--probes < 0) goto ChoosePlacement;
                        if (variant.Cells.Any(c => owners.ContainsKey(origin + c.Position))) continue;
                        var matches = new Dictionary<int, Join>();
                        var alternatives = (improve && requiredJoins == 2) || (useMinCycleCheck && requiredJoins == 2) ||
                            (useExtraLoops && ring && !template.NoLoop)
                            ? new List<Join>() : null;
                        foreach (var entry in ports)
                        {
                            var to = origin + entry.Position;
                            foreach (var d in Directions)
                            {
                                var from = to + d;
                                if (!owners.TryGetValue(from, out var host) || !host.IsPort || host.Strip.Template.NoLoop) continue;
                                var join = new Join(host.Strip.Index, index, from, to);
                                matches.TryAdd(host.Strip.Index, join);
                                alternatives?.Add(join);
                            }
                        }
                        if (matches.Count < requiredJoins) continue;

                        if (!improve)
                        {
                            if (requiredJoins == 2 && useMinCycleCheck)
                            {
                                var validPair = FindFirstValidPair(matches.Values.ToArray(), validCyclePair);
                                if (validPair == null) continue;
                                return Commit(variant, origin, validPair);
                            }
                            return Commit(variant, origin, matches.Values.Take(requiredJoins));
                        }

                        var contacts = PlacementContacts(variant, origin, owners);
                        Join[] joins;
                        if (requiredJoins == 2)
                        {
                            joins = ChooseClosure(alternatives, contacts, spacing, validCyclePair);
                            if (joins == null) continue;
                        }
                        else if (useExtraLoops && ring && !template.NoLoop && matches.Count >= 2 && random.NextDouble() < topology.ExtraLoopChance)
                        {
                            var extraPair = ChooseClosure(alternatives, contacts, spacing, validCyclePair);
                            joins = extraPair ?? new[] { PickSingleJoin(matches, inClusterPhase, clusterStrips) };
                        }
                        else
                        {
                            joins = new[] { PickSingleJoin(matches, inClusterPhase, clusterStrips) };
                        }

                        double score = ContactCost(contacts, spacing, joins) - ClosureBonus(joins, spacing);
                        if (useLooseness)
                        {
                            double sx = 0d, sy = 0d;
                            foreach (var c in variant.Cells) { sx += origin.x + c.Position.x; sy += origin.y + c.Position.y; }
                            sx /= variant.Cells.Count;
                            sy /= variant.Cells.Count;
                            double dist = Math.Abs(sx - centroidX) + Math.Abs(sy - centroidY);
                            score += contacts.Count * topology.Looseness * 12d - dist * topology.Looseness * 2.5d;
                        }
                        if (joins.Length == 2 && requiredJoins == 1) score -= 18;
                        if (inClusterPhase)
                        {
                            bool joinsCluster = joins.Any(j => clusterStrips.Contains(j.Left));
                            int clusterContacts = contacts.Count(w => clusterStrips.Contains(w.First) || clusterStrips.Contains(w.Second));
                            if (joinsCluster) score -= 45 + Math.Min(clusterContacts, 4) * 6;
                            else score += 20;
                        }

                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestVariant = variant;
                            bestOrigin = origin;
                            bestJoins = joins;
                        }
                        if (++sampled >= 48 || (requiredJoins == 1 && !inClusterPhase && !useExtraLoops && score == 0)) goto ChoosePlacement;
                    }
                }
            ChoosePlacement:
                if (bestVariant != null) return Commit(bestVariant, bestOrigin, bestJoins);
                if (probes < 0) return false;

                bool Commit(Variant variant, Vector2Int origin, IEnumerable<Join> joins)
                {
                    var joinArray = joins as Join[] ?? joins.ToArray();
                    var strip = new Strip(index, slot, template, variant, origin);
                    Add(strip);
                    region.Joins.AddRange(joinArray);
                    if (requiredJoins == 2 || joinArray.Length >= 2) ring = true;
                    if (inClusterPhase && !template.NoLoop && joinArray.Any(j => clusterStrips.Contains(j.Left)))
                    {
                        clusterStrips.Add(index);
                        clusterPlaced++;
                    }
                    return true;
                }
            }
            return false;
        }
    }

    private static Join[] FindFirstValidPair(Join[] joins, Func<int, int, bool> validCyclePair)
    {
        for (int i = 0; i < joins.Length; i++)
        for (int j = i + 1; j < joins.Length; j++)
            if (joins[i].Left != joins[j].Left && (validCyclePair == null || validCyclePair(joins[i].Left, joins[j].Left)))
                return new[] { joins[i], joins[j] };
        return null;
    }

    private static Join PickSingleJoin(Dictionary<int, Join> matches, bool preferCluster, HashSet<int> clusterStrips)
    {
        if (preferCluster)
            foreach (var pair in matches)
                if (clusterStrips.Contains(pair.Key)) return pair.Value;
        return matches.Values.First();
    }

    private static Layout BuildLayout(string mapId, List<Strip> strips, List<Join> joins, SecondFloorPatternLibrary library,
        int baseLevel, float levelPerHop, int maxLevel, Random contentRandom, int spawnSlot, TopologyOptions? topologyOpt,
        IReadOnlyList<SlotSettings> slots, bool hasCellRanges, out string conflict, out int contentViolations)
    {
        conflict = null;
        contentViolations = 0;
        SecondFloorPatternLibrary Source(int slot) => slot < 0 ? library : slots[slot].PatternLibrary ?? library;
        var topology = topologyOpt ?? TopologyOptions.Legacy;
        var spawnStrip = strips.Single(s => s.Template.SpawnEligible);
        var spawn = spawnStrip.Origin + spawnStrip.Variant.Cells.Single(c => c.Type == "spawn").Position;
        var graph = new List<int>[strips.Count];
        for (int i = 0; i < graph.Length; i++) graph[i] = new List<int>();
        foreach (var link in joins)
        {
            graph[link.Left].Add(link.Right);
            graph[link.Right].Add(link.Left);
        }

        // 先构造可变格表，支持多入口点、单向传送格与商店/休整保底修正
        var tileRecords = new List<(Strip Strip, Vector2Int Pos, string Type, int DifficultyOffset, string StripId)>();
        var guaranteeCells = new List<SecondFloorGuaranteePlanner.Cell>();
        var edges = new List<(Vector2Int From, Vector2Int To, SecondFloorEdgeKind Kind)>();
        var seenEdges = new HashSet<(Vector2Int, Vector2Int)>();
        void AddEdgeOnce(Vector2Int a, Vector2Int b, SecondFloorEdgeKind kind)
        {
            var key = a.x < b.x || (a.x == b.x && a.y <= b.y) ? (a, b) : (b, a);
            if (seenEdges.Add(key)) edges.Add((a, b, kind));
        }
        foreach (var strip in strips)
        {
            var stripId = $"s{strip.Index}";
            var rolledTypes = strip.Template.CellRanges.Active
                ? strip.Template.CellRanges.RollConstrainedTypes(strip.Variant.Cells, contentRandom)
                : null;
            for (int ci = 0; ci < strip.Variant.Cells.Count; ci++)
            {
                var cell = strip.Variant.Cells[ci];
                string actualType = rolledTypes != null ? rolledTypes[ci] : PickCellType(cell, library, contentRandom);
                var pos = strip.Origin + cell.Position;
                tileRecords.Add((strip, pos, actualType, cell.DifficultyOffset, stripId));
                guaranteeCells.Add(new SecondFloorGuaranteePlanner.Cell {
                    Strip = stripId, Region = strip.Slot, Normal = strip.Template.Role == "normal", X = pos.x, Y = pos.y, Rolled = actualType,
                    StripCellRanges = strip.Template.CellRanges.Active ? strip.Template.CellRanges : null,
                    Allowed = cell.TypePool != null && cell.TypePool.Count > 1
                        ? cell.TypePool.Where(o => o.Weight > 0).Select(o => o.Type).Distinct().ToArray() : Array.Empty<string>()
                });
            }
            foreach (var edge in strip.Variant.Edges)
                AddEdgeOnce(strip.Origin + edge.A, strip.Origin + edge.B, SecondFloorEdgeKind.Open);
        }
        foreach (var join in joins)
        {
            if (join.IsCross) continue;
            AddEdgeOnce(join.From, join.To, SecondFloorEdgeKind.Door);
        }

        var lockedPositions = new HashSet<Vector2Int> { spawn };

        // 1. 多入口点分配（A1：全图仅保留 1 个出生点格，额外入口点作为安全落脚空格挂接 EntryPoint）
        var resolvedEntries = new List<SecondFloorFloorMap.EntryPoint>();
        var entryStripIndices = new List<int>();
        if (topology.EntryPoints != null && topology.EntryPoints.Count > 0)
        {
            for (int eIdx = 0; eIdx < topology.EntryPoints.Count; eIdx++)
            {
                var spec = topology.EntryPoints[eIdx];
                int chosenRecordIdx = -1;
                if (eIdx == 0 && spawnStrip.Slot == spec.RegionSlot)
                {
                    chosenRecordIdx = tileRecords.FindIndex(r => r.Pos == spawn);
                }
                if (chosenRecordIdx < 0)
                {
                    double bestScore = double.NegativeInfinity;
                    for (int ri = 0; ri < tileRecords.Count; ri++)
                    {
                        var rec = tileRecords[ri];
                        if (rec.Strip.Slot != spec.RegionSlot || lockedPositions.Contains(rec.Pos)) continue;
                        if (rec.Type == "teleport") continue;
                        double minDist = resolvedEntries.Count == 0
                            ? 10d
                            : resolvedEntries.Min(ep => Math.Abs(rec.Pos.x - ep.Position.x) + Math.Abs(rec.Pos.y - ep.Position.y));
                        double typeBonus = rec.Type == "empty" ? 6d : rec.Type == "event" ? 2d : -4d;
                        double score = minDist * 4d + typeBonus + contentRandom.NextDouble() * 0.5;
                        if (score > bestScore) { bestScore = score; chosenRecordIdx = ri; }
                    }
                }
                if (chosenRecordIdx >= 0)
                {
                    var rec = tileRecords[chosenRecordIdx];
                    bool isPrimary = rec.Pos == spawn;
                    string entryCellType = isPrimary ? "spawn" : "empty";
                    tileRecords[chosenRecordIdx] = (rec.Strip, rec.Pos, entryCellType, 0, rec.StripId);
                    if (!isPrimary) guaranteeCells[chosenRecordIdx].PostProcessed = true;
                    lockedPositions.Add(rec.Pos);
                    entryStripIndices.Add(rec.Strip.Index);
                    resolvedEntries.Add(new SecondFloorFloorMap.EntryPoint(spec.Id, spec.EntryTag, spec.SourceRegionTypeId, rec.Pos));
                }
            }
        }

        // 2. 单向跨级传送格注入
        var resolvedTeleports = new List<SecondFloorFloorMap.TeleportPoint>();
        if (topology.TeleportsOut != null && topology.TeleportsOut.Count > 0)
        {
            var anchorPositions = resolvedEntries.Count > 0
                ? resolvedEntries.Select(ep => ep.Position).ToList()
                : new List<Vector2Int> { spawn };
            foreach (var spec in topology.TeleportsOut)
            {
                int chosenIdx = -1;
                for (int ri = 0; ri < tileRecords.Count; ri++)
                {
                    var rec = tileRecords[ri];
                    if (rec.Strip.Slot == spec.FromSlot && rec.Type == "teleport" && !lockedPositions.Contains(rec.Pos))
                    {
                        chosenIdx = ri;
                        break;
                    }
                }
                if (chosenIdx < 0)
                {
                    double bestScore = double.NegativeInfinity;
                    for (int ri = 0; ri < tileRecords.Count; ri++)
                    {
                        var rec = tileRecords[ri];
                        if (rec.Strip.Slot != spec.FromSlot || lockedPositions.Contains(rec.Pos)) continue;
                        if (rec.Type == "spawn") continue;
                        double minAnchor = anchorPositions.Min(a => Math.Abs(rec.Pos.x - a.x) + Math.Abs(rec.Pos.y - a.y));
                        double typeBonus = rec.Type == "empty" ? 12d : rec.Type == "event" ? 5d : rec.Type == "combat" ? 1d :
                            (rec.Type == "shop" || rec.Type == "rest") ? -20d : -5d;
                        double noLoopBonus = rec.Strip.Template.NoLoop ? 8d : 0d;
                        double score = minAnchor * 1.5 + typeBonus + noLoopBonus + contentRandom.NextDouble() * 0.5;
                        if (score > bestScore) { bestScore = score; chosenIdx = ri; }
                    }
                }
                if (chosenIdx >= 0)
                {
                    var rec = tileRecords[chosenIdx];
                    tileRecords[chosenIdx] = (rec.Strip, rec.Pos, "teleport", 0, rec.StripId);
                    guaranteeCells[chosenIdx].PostProcessed = true;
                    lockedPositions.Add(rec.Pos);
                    resolvedTeleports.Add(new SecondFloorFloorMap.TeleportPoint(
                        spec.Id, rec.Pos, spec.TargetLevel, spec.TargetRegionTypeId, spec.EntryTag, true));
                }
            }
        }

        // 3. 交叉双非空格冲突自动清理（对齐网页端 resolveCrossOverlapConflicts）与商店 / 休整保底修正
        var g = topology.Guarantees;
        var crossPositions = new HashSet<Vector2Int>(joins.Where(j => j.IsCross).Select(j => j.From));
        var occupiedCrosses = new Dictionary<Vector2Int, int>();
        static bool IsProtectedCrossType(string t) => t == "spawn" || t == "teleport" || t == "shop" || t == "rest";
        for (int i = 0; i < tileRecords.Count; i++)
        {
            var rec = tileRecords[i];
            if (crossPositions.Contains(rec.Pos) && rec.Type != "empty")
            {
                if (occupiedCrosses.TryGetValue(rec.Pos, out int prevIdx))
                {
                    var prev = tileRecords[prevIdx];
                    bool clearCurrent = IsProtectedCrossType(prev.Type) && !IsProtectedCrossType(rec.Type);
                    if (clearCurrent)
                    {
                        rec = (rec.Strip, rec.Pos, "empty", 0, rec.StripId);
                        tileRecords[i] = rec;
                        guaranteeCells[i].PostProcessed = true;
                    }
                    else
                    {
                        tileRecords[prevIdx] = (prev.Strip, prev.Pos, "empty", 0, prev.StripId);
                        guaranteeCells[prevIdx].Type = "empty";
                        guaranteeCells[prevIdx].PostProcessed = true;
                        occupiedCrosses[rec.Pos] = i;
                    }
                }
                else
                {
                    occupiedCrosses[rec.Pos] = i;
                }
            }
            bool constrained = rec.Strip.Slot >= 0 && slots[rec.Strip.Slot].CellRanges.Active;
            guaranteeCells[i].PoolOnly = constrained;
            guaranteeCells[i].Type = rec.Type;
            guaranteeCells[i].Locked = rec.Strip.Slot < 0 || lockedPositions.Contains(rec.Pos) || crossPositions.Contains(rec.Pos);
        }
        bool hasTemplateCellRanges = strips.Any(s => s.Template.CellRanges.Active);
        var plan = SecondFloorGuaranteePlanner.Plan(guaranteeCells, strips.Where(s => s.Slot >= 0).Select(s => s.Slot),
            g.ShopMin, g.RestMin, g.PerRegionShopMin, g.PerRegionRestMin, slots.Select(s => s.LocalGuarantees).ToArray());
        if (hasCellRanges || hasTemplateCellRanges)
        {
            if (hasCellRanges && plan.Missing.Count > 0)
            {
                var m = plan.Missing[0];
                string where = m.Region < 0 ? "全图" : $"区域槽 {m.Region + 1}";
                conflict = $"{where}的 {m.Type} 保底缺 {m.Count} 个，不能改写固定格或使用池外类型。";
            }
            foreach (var change in plan.Changes) guaranteeCells[change.Index].Type = change.Target;
            for (int i = 0; i < slots.Count; i++)
            {
                if (SecondFloorCellRangePlanner.TryApply(guaranteeCells, i, slots[i].CellRanges, plan, out string violation, commitBestEffort: true)) continue;
                contentViolations++;
                conflict ??= $"区域槽 {i + 1}（{slots[i].RegionTypeId}）：{violation}";
            }
        }
        foreach (var change in plan.Changes)
        {
            var rec = tileRecords[change.Index];
            tileRecords[change.Index] = (rec.Strip, rec.Pos, change.Target, 0, rec.StripId);
        }

        // 4. 多源 BFS 距离计算与最终 Tile / 指标汇总
        var distance = Enumerable.Repeat(-1, strips.Count).ToArray();
        var pending = new Queue<int>();
        if (entryStripIndices.Count > 0)
        {
            foreach (int sid in entryStripIndices)
            {
                if (distance[sid] < 0) { distance[sid] = 0; pending.Enqueue(sid); }
            }
        }
        else
        {
            distance[spawnStrip.Index] = 0;
            pending.Enqueue(spawnStrip.Index);
        }
        while (pending.Count != 0)
        {
            int from = pending.Dequeue();
            foreach (int to in graph[from])
            {
                if (distance[to] >= 0) continue;
                distance[to] = distance[from] + 1;
                pending.Enqueue(to);
            }
        }
        if (distance.Contains(-1)) throw new InvalidOperationException("Generated strip graph is disconnected.");

        var tilesByPos = new Dictionary<Vector2Int, (string Type, int? EnemyLevel, List<string> StripIds)>(tileRecords.Count);
        var tileOrder = new List<Vector2Int>(tileRecords.Count);
        var stripResourceMap = new Dictionary<int, double>();
        var stripDifficultyMap = new Dictionary<int, double>();
        foreach (var rec in tileRecords)
        {
            int level = (int)Math.Min(maxLevel, Math.Floor(baseLevel + (double)levelPerHop * distance[rec.Strip.Index] + 0.5));
            bool hasDef = Source(rec.Strip.Slot).CellTypes.TryGetValue(rec.Type, out var type);
            double res = hasDef ? type.Resource : 0d;
            double diff = hasDef ? type.Difficulty : 0d;
            stripResourceMap[rec.Strip.Index] = (stripResourceMap.TryGetValue(rec.Strip.Index, out var sr) ? sr : 0d) + res;
            stripDifficultyMap[rec.Strip.Index] = (stripDifficultyMap.TryGetValue(rec.Strip.Index, out var sd) ? sd : 0d) + diff;
            int? enemyLevel = hasDef && type.SupportsOffset
                ? (int)Math.Min(maxLevel, Math.Max(1L, (long)level + rec.DifficultyOffset)) : (int?)null;
            if (!tilesByPos.TryGetValue(rec.Pos, out var merged))
            {
                tileOrder.Add(rec.Pos);
                tilesByPos[rec.Pos] = (rec.Type, enemyLevel, new List<string> { rec.StripId });
            }
            else
            {
                if (!merged.StripIds.Contains(rec.StripId)) merged.StripIds.Add(rec.StripId);
                // 交叉重叠格：保留非空格（优先 spawn/teleport）
                if (merged.Type == "empty" && rec.Type != "empty")
                    tilesByPos[rec.Pos] = (rec.Type, enemyLevel, merged.StripIds);
            }
        }
        var tiles = new List<SecondFloorFloorMap.Tile>(tileOrder.Count);
        foreach (var pos in tileOrder)
        {
            var merged = tilesByPos[pos];
            tiles.Add(new SecondFloorFloorMap.Tile(pos, merged.Type, merged.EnemyLevel, merged.StripIds.ToArray()));
        }

        double totalResource = 0;
        double totalDifficulty = 0;
        var slotMetrics = new (double Resource, double Difficulty)[slots.Count];
        foreach (var strip in strips)
        {
            double resource = strip.Template.ResourceOverride ?? stripResourceMap[strip.Index];
            double difficulty = strip.Template.DifficultyOverride ?? stripDifficultyMap[strip.Index];
            totalResource += resource;
            totalDifficulty += difficulty;
            if (strip.Slot < 0) continue;
            slotMetrics[strip.Slot].Resource += resource;
            slotMetrics[strip.Slot].Difficulty += difficulty;
        }
        var visualTypes = strips.Select(strip => ($"s{strip.Index}", strip.Template.VisualTypeId));
        return new Layout(
            SecondFloorFloorMap.FromLayout(mapId, spawn, tiles, edges, visualTypes, resolvedTeleports, resolvedEntries),
            strips, joins, totalResource, totalDifficulty, spawnSlot, slotMetrics) { GuaranteePlan = plan };
    }

    private static string PickCellType(SecondFloorPatternLibrary.Cell cell, SecondFloorPatternLibrary library, Random random)
    {
        if (cell.TypePool == null || cell.TypePool.Count < 2)
            return cell.Type;
        double total = 0;
        foreach (var option in cell.TypePool)
            total += option.Weight;
        if (!(total > 0))
            return cell.Type;
        double roll = random.NextDouble() * total;
        foreach (var option in cell.TypePool)
        {
            roll -= option.Weight;
            if (roll < 0)
                return option.Type;
        }
        return cell.TypePool[cell.TypePool.Count - 1].Type;
    }

    private static bool HasSpawnCell(Template t) => t.Variants[0].Cells.Any(c => c.Type == "spawn");
    private static int Capacity(Template t) => t.InstanceLimit;
    private static int Used(Dictionary<string, int> counts, Template t) => counts.TryGetValue(t.FamilyId, out int count) ? count : 0;
    private static void RecordUse(Dictionary<string, int> counts, Template t) => counts[t.FamilyId] = Used(counts, t) + 1;
    private static IEnumerable<Template> WeightedOrder(IEnumerable<Template> roots, Random random) =>
        roots.OrderBy(t => -Math.Log(1d - random.NextDouble()) / t.Weight);
    private static Template SelectVersion(IReadOnlyList<Template> versions, Random random) => versions.Count == 1
        ? versions[0] : versions[random.Next(versions.Count)];
    private static IReadOnlyList<Variant> PlacementVariants(Template template) => template.PlacementVariants;
}
