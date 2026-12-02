using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Random = System.Random;

/// <summary>Versioned PlotWeave recipes shared by the draft preview and the runtime floor generator.</summary>
public sealed class SecondFloorMapPools
{
    public const string ResourcePath = "Data/Maps/SecondFloor.map-pools";
    private const string PatternDirectory = "Data/Maps/Patterns/";
    private const string PatternSuffix = ".patterns";
    private static readonly Regex IdPattern = new Regex(@"\A[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant);
    private static readonly Regex HashPattern = new Regex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant);

    public sealed class Pool
    {
        private readonly Dictionary<string, Entry> entriesById;
        public string Id { get; }
        public string Name { get; }
        public int Tier { get; }
        public IReadOnlyList<Entry> Entries { get; }

        internal Pool(string id, string name, List<Entry> entries, int tier = 0)
        {
            Id = id;
            Name = name;
            Tier = tier;
            Entries = entries.AsReadOnly();
            entriesById = entries.ToDictionary(entry => entry.Id, StringComparer.Ordinal);
        }

        public Entry GetEntry(string entryId)
        {
            if (entryId != null && entriesById.TryGetValue(entryId, out var entry)) return entry;
            throw new ArgumentException($"Map pool '{Id}' has no entry '{entryId}'.", nameof(entryId));
        }
    }

    public enum RingSpacing { Legacy, Balanced, Spacious }

    public readonly struct GuaranteeSettings
    {
        public int ShopMin { get; }
        public int RestMin { get; }
        public int PerRegionShopMin { get; }
        public int PerRegionRestMin { get; }

        public static readonly GuaranteeSettings None = new GuaranteeSettings(0, 0, 0, 0);

        internal GuaranteeSettings(int shopMin, int restMin, int perRegionShopMin, int perRegionRestMin)
        {
            ShopMin = Math.Max(0, shopMin);
            RestMin = Math.Max(0, restMin);
            PerRegionShopMin = Math.Max(0, perRegionShopMin);
            PerRegionRestMin = Math.Max(0, perRegionRestMin);
        }
    }

    public readonly struct TeleportOutSpec
    {
        public string Id { get; }
        public int FromSlot { get; }
        public int TargetLevel { get; }
        public string TargetRegionTypeId { get; }
        public string EntryTag { get; }

        internal TeleportOutSpec(string id, int fromSlot, int targetLevel, string targetRegionTypeId, string entryTag)
        {
            Id = id ?? string.Empty;
            FromSlot = fromSlot;
            TargetLevel = targetLevel;
            TargetRegionTypeId = targetRegionTypeId ?? string.Empty;
            EntryTag = entryTag ?? string.Empty;
        }
    }

    public readonly struct EntryPointSpec
    {
        public string Id { get; }
        public string EntryTag { get; }
        public string SourceRegionTypeId { get; }
        public int RegionSlot { get; }

        internal EntryPointSpec(string id, string entryTag, string sourceRegionTypeId, int regionSlot)
        {
            Id = id ?? string.Empty;
            EntryTag = entryTag ?? string.Empty;
            SourceRegionTypeId = sourceRegionTypeId ?? string.Empty;
            RegionSlot = regionSlot;
        }
    }

    public sealed class Entry
    {
        public string Id { get; }
        public string Name { get; }
        public double Weight { get; }
        public string PatternLibraryId { get; }
        /// <summary>Optional SHA-256 of the exact published pattern bytes. Unpublished drafts may omit it.</summary>
        public string PatternSha256 { get; }
        public IReadOnlyList<RegionSlot> Regions { get; }
        public IReadOnlyList<(int From, int To)> RegionLinks { get; }
        public GuaranteeSettings Guarantees { get; }
        public IReadOnlyList<TeleportOutSpec> TeleportsOut { get; }
        public IReadOnlyList<EntryPointSpec> EntryPoints { get; }
        public BudgetTargets Budget { get; }
        public LevelProgression Progression { get; }
        public RingSpacing Spacing { get; }
        /// <summary>Null means random across eligible region slots; 0..N-1 pins spawn to a specific slot.</summary>
        public int? SpawnRegionSlot { get; }
        public int MinCycleLength { get; }
        public int MinLoopsPerRegion { get; }
        public double ExtraLoopChance { get; }
        public double Looseness { get; }
        public bool AllowCrossing { get; }
        public double CrossChance { get; }
        public bool LocalClustering { get; }

        internal Entry(string id, string name, double weight, string patternLibraryId, string patternSha256,
            RegionSlot[] regions, BudgetTargets budget, LevelProgression progression, RingSpacing spacing,
            int? spawnRegionSlot = 0, int minCycleLength = 3, double extraLoopChance = 0d, bool localClustering = false,
            (int From, int To)[] regionLinks = null, GuaranteeSettings? guarantees = null,
            TeleportOutSpec[] teleportsOut = null, EntryPointSpec[] entryPoints = null,
            int minLoopsPerRegion = 1, double looseness = 0d, bool allowCrossing = false, double crossChance = 0d)
        {
            Id = id;
            Name = name;
            Weight = weight;
            PatternLibraryId = patternLibraryId;
            PatternSha256 = patternSha256;
            Regions = Array.AsReadOnly(regions);
            RegionLinks = Array.AsReadOnly(regionLinks ?? DefaultRegionLinks(regions.Length));
            Guarantees = guarantees ?? GuaranteeSettings.None;
            TeleportsOut = Array.AsReadOnly(teleportsOut ?? Array.Empty<TeleportOutSpec>());
            EntryPoints = Array.AsReadOnly(entryPoints ?? Array.Empty<EntryPointSpec>());
            Budget = budget;
            Progression = progression;
            Spacing = spacing;
            SpawnRegionSlot = spawnRegionSlot;
            MinCycleLength = Math.Max(3, minCycleLength);
            MinLoopsPerRegion = Math.Max(1, Math.Min(8, minLoopsPerRegion));
            ExtraLoopChance = Math.Max(0d, Math.Min(1d, extraLoopChance));
            Looseness = Math.Max(0d, Math.Min(1d, looseness));
            AllowCrossing = allowCrossing;
            CrossChance = Math.Max(0d, Math.Min(1d, crossChance));
            LocalClustering = localClustering;
        }
    }

    internal static (int From, int To)[] DefaultRegionLinks(int count)
    {
        if (count <= 1) return Array.Empty<(int, int)>();
        if (count == 2) return new[] { (0, 1) };
        if (count == 3) return new[] { (0, 1), (1, 2), (0, 2) };
        if (count == 5) return new[] { (0, 3), (0, 4), (1, 3), (1, 4), (2, 3), (2, 4) };
        var links = new (int, int)[count];
        for (int i = 0; i < count; i++)
        {
            int a = i, b = (i + 1) % count;
            links[i] = a < b ? (a, b) : (b, a);
        }
        return links;
    }

    public readonly struct RegionSlot
    {
        public string RegionTypeId { get; }
        public int StripMin { get; }
        public int StripMax { get; }
        public int MaxNoLoop { get; }

        /// <summary>Null inherits the entry library's region rules; an empty list allows no families.</summary>
        public IReadOnlyList<string> AllowedTemplateFamilyIds { get; }

        public IReadOnlyList<string> AllowedTemplateIds { get; }

        public string PatternLibraryId { get; }
        public string PatternSha256 { get; }
        public string RecipeId { get; }
        public string RecipeName { get; }
        public long? RecipeRevision { get; }
        internal SecondFloorPatternGenerator.TopologyOptions? LocalTopology { get; }
        public RingSpacing? LocalSpacing { get; }
        public BudgetTargets? LocalBudget { get; }
        public GuaranteeSettings? LocalGuarantees { get; }
        public SecondFloorCellRanges CellRanges { get; }

        internal RegionSlot(string regionTypeId, int stripMin, int stripMax, int maxNoLoop, string[] allowedFamilies = null, string[] allowedIds = null,
            string libraryId = null, string hash = null, string recipeId = null, string recipeName = null, long? revision = null,
            SecondFloorPatternGenerator.TopologyOptions? topology = null, RingSpacing? spacing = null, BudgetTargets? budget = null, GuaranteeSettings? guarantees = null,
            SecondFloorCellRanges cellRanges = default)
        {
            CellRanges = cellRanges;
            PatternLibraryId = libraryId; PatternSha256 = hash;
            RecipeId = recipeId; RecipeName = recipeName; RecipeRevision = revision;
            LocalTopology = topology; LocalSpacing = spacing; LocalBudget = budget; LocalGuarantees = guarantees;
            AllowedTemplateIds = allowedIds == null ? null : Array.AsReadOnly(allowedIds);
            AllowedTemplateFamilyIds = allowedFamilies == null ? null : Array.AsReadOnly(allowedFamilies);
            RegionTypeId = regionTypeId;
            StripMin = stripMin;
            StripMax = stripMax;
            MaxNoLoop = maxNoLoop;
        }
    }

    public readonly struct BudgetTargets
    {
        public double? ResourceMin { get; }
        public double? ResourceMax { get; }
        public double? DifficultyMin { get; }
        public double? DifficultyMax { get; }
        internal bool HasBounds => ResourceMin.HasValue || ResourceMax.HasValue || DifficultyMin.HasValue || DifficultyMax.HasValue;

        internal BudgetTargets(double? resourceMin, double? resourceMax, double? difficultyMin, double? difficultyMax)
        {
            ResourceMin = resourceMin;
            ResourceMax = resourceMax;
            DifficultyMin = difficultyMin;
            DifficultyMax = difficultyMax;
        }

        public bool ContainsResource(double resource) => Distance(resource, ResourceMin, ResourceMax) == 0;
        public bool ContainsDifficulty(double difficulty) => Distance(difficulty, DifficultyMin, DifficultyMax) == 0;

        internal double GetDistance(double resource, double difficulty) =>
            Distance(resource, ResourceMin, ResourceMax) + Distance(difficulty, DifficultyMin, DifficultyMax);

        private static double Distance(double value, double? min, double? max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return double.PositiveInfinity;
            // Normalize by the target's scale and ignore only floating-point summation noise near an exact bound.
            const double relativeTolerance = 1e-14;
            if (min.HasValue && value < min.Value && (min.Value - value) / min.Value > relativeTolerance)
                return (min.Value - value) / Math.Max(1d, min.Value);
            if (max.HasValue && value > max.Value && (max.Value == 0 || (value - max.Value) / max.Value > relativeTolerance))
                return (value - max.Value) / Math.Max(1d, max.Value);
            return 0d;
        }
    }

    public readonly struct LevelProgression
    {
        public int BaseLevel { get; }
        public float LevelPerHop { get; }
        public int MaxLevel { get; }

        internal LevelProgression(int baseLevel, float levelPerHop, int maxLevel)
        {
            BaseLevel = baseLevel;
            LevelPerHop = levelPerHop;
            MaxLevel = maxLevel;
        }
    }

    public sealed class GeneratedMap
    {
        public SecondFloorFloorMap Map { get; }
        public string PoolId { get; }
        public string EntryId { get; }
        public string PatternLibraryId { get; }
        public int Seed { get; }
        public int SpawnRegionSlot { get; }
        public double Resource { get; }
        public double Difficulty { get; }
        public BudgetTargets Budget { get; }
        public bool ResourceWithinBudget => Budget.ContainsResource(Resource);
        public bool DifficultyWithinBudget => Budget.ContainsDifficulty(Difficulty);
        public bool WithinBudget => ResourceWithinBudget && DifficultyWithinBudget && SlotsWithinBudget;
        public bool SlotsWithinBudget { get; }
        public IReadOnlyList<(double Resource, double Difficulty)> SlotMetrics { get; }
        /// <summary>The actual number of strips in each ordered region slot, excluding bridges.</summary>
        public IReadOnlyList<int> StripCounts { get; }
        public IReadOnlyList<GeneratedStrip> Strips { get; }
        public IReadOnlyList<GeneratedJoin> Joins { get; }

        internal GeneratedMap(string poolId, Entry entry, int seed, int[] stripCounts, SecondFloorPatternGenerator.Layout layout)
        {
            Map = layout.Map;
            PoolId = poolId;
            EntryId = entry.Id;
            PatternLibraryId = entry.PatternLibraryId;
            Seed = seed;
            SpawnRegionSlot = layout.SpawnRegionSlot;
            Resource = layout.Resource;
            Difficulty = layout.Difficulty;
            Budget = entry.Budget;
            SlotMetrics = layout.SlotMetrics;
            SlotsWithinBudget = true;
            for (int i = 0; i < entry.Regions.Count; i++)
                if (entry.Regions[i].LocalBudget is BudgetTargets local && local.HasBounds &&
                    local.GetDistance(SlotMetrics[i].Resource, SlotMetrics[i].Difficulty) != 0d) SlotsWithinBudget = false;
            StripCounts = Array.AsReadOnly(stripCounts);
            Strips = Array.AsReadOnly(layout.Strips.Select(strip => new GeneratedStrip(strip)).ToArray());
            Joins = Array.AsReadOnly(layout.Joins.Select(join => new GeneratedJoin(join)).ToArray());
        }
    }

    public readonly struct GeneratedStrip
    {
        public int Index { get; }
        public string Id => "s" + Index.ToString(CultureInfo.InvariantCulture);
        /// <summary>0/1/2 for A/B/C, or -1 for a bridge.</summary>
        public int Slot { get; }
        public string TemplateId { get; }
        /// <summary>Origin in Unity X/Z grid coordinates.</summary>
        public Vector2Int Origin { get; }
        public int QuarterTurns { get; }

        internal GeneratedStrip(SecondFloorPatternGenerator.Strip strip)
        {
            Index = strip.Index;
            Slot = strip.Slot;
            TemplateId = strip.Template.Id;
            Origin = strip.Origin;
            QuarterTurns = strip.Variant.QuarterTurns;
        }
    }

    public readonly struct GeneratedJoin
    {
        public int Left { get; }
        public int Right { get; }
        public Vector2Int From { get; }
        public Vector2Int To { get; }

        internal GeneratedJoin(SecondFloorPatternGenerator.Join join)
        {
            Left = join.Left;
            Right = join.Right;
            From = join.From;
            To = join.To;
        }
    }

    private readonly Dictionary<string, Pool> poolsById;
    public IReadOnlyList<Pool> Pools { get; }

    private SecondFloorMapPools(List<Pool> pools)
    {
        Pools = pools.AsReadOnly();
        poolsById = pools.ToDictionary(pool => pool.Id, StringComparer.Ordinal);
    }

    public static SecondFloorMapPools Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new FormatException("Map pool document is empty.");
        try
        {
            using (var text = new StringReader(json))
            using (var reader = new JsonTextReader(text) { DateParseHandling = DateParseHandling.None })
            {
                var root = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new FormatException("Unexpected content after the map pool document.");
                return ReadDocument(root);
            }
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Invalid map pool JSON: {ex.Message}", ex);
        }
        catch (ArithmeticException ex)
        {
            throw new FormatException("Map pool contains a number outside the supported range.", ex);
        }
    }

    public Pool GetPool(string poolId)
    {
        if (poolId != null && poolsById.TryGetValue(poolId, out var pool)) return pool;
        throw new ArgumentException($"Unknown map pool '{poolId}'.", nameof(poolId));
    }

    /// <summary>Resolve a tier pool (1..4) by explicit tier field, 'level-{tier}' id, or ordered index.</summary>
    public Pool GetPoolForTier(int tier)
    {
        if (tier < 1) throw new ArgumentOutOfRangeException(nameof(tier), "Tier must be >= 1.");
        var byTier = Pools.FirstOrDefault(p => p.Tier == tier);
        if (byTier != null) return byTier;
        if (poolsById.TryGetValue($"level-{tier.ToString(CultureInfo.InvariantCulture)}", out var byId)) return byId;
        if (tier <= Pools.Count) return Pools[tier - 1];
        throw new ArgumentException($"No map pool found for tier {tier}.", nameof(tier));
    }

    public GeneratedMap GenerateForTier(int tier, int seed)
    {
        var pool = GetPoolForTier(tier);
        return Generate(pool.Id, seed);
    }

    public GeneratedMap GenerateForTier(int tier, int seed, TextAsset patterns)
    {
        var pool = GetPoolForTier(tier);
        return Generate(pool.Id, SelectEntry(pool.Id, seed).Id, seed, patterns);
    }

    public Entry GetEntry(string poolId, string entryId) => GetPool(poolId).GetEntry(entryId);

    /// <summary>Deterministic weighted choice among the ordered entries of the requested pool.</summary>
    public Entry SelectEntry(string poolId, int seed)
    {
        var entries = GetPool(poolId).Entries;
        // Scale before summing so all finite positive weights are accepted, even near double.MaxValue.
        double maxWeight = entries.Max(entry => entry.Weight);
        double total = entries.Sum(entry => entry.Weight / maxWeight);
        double target = new Random(seed ^ 0x504F4F4C).NextDouble() * total;
        double cumulative = 0;
        foreach (var entry in entries)
        {
            cumulative += entry.Weight / maxWeight;
            if (target < cumulative) return entry;
        }
        return entries[entries.Count - 1];
    }

    /// <summary>Game convenience overload: select a recipe by weight, then resolve its declared pattern resource.</summary>
    public GeneratedMap Generate(string poolId, int seed) => Generate(poolId, SelectEntry(poolId, seed).Id, seed);

    public GeneratedMap Generate(string poolId, string entryId, int seed)
    {
        return Generate(poolId, entryId, seed, LoadPattern);
    }

    /// <summary>Explicit recipe and pattern input for both draft previews and an Inspector-bound runtime preview.</summary>
    public GeneratedMap Generate(string poolId, string entryId, int seed, TextAsset patterns)
    {
        var entry = GetEntry(poolId, entryId);
        return Generate(poolId, entryId, seed, id => id == entry.PatternLibraryId ? patterns : LoadPattern(id));
    }

    private static TextAsset LoadPattern(string id) => Resources.Load<TextAsset>(PatternDirectory + id + PatternSuffix);

    public GeneratedMap Generate(string poolId, string entryId, int seed, Func<string, TextAsset> resolvePattern)
    {
        if (resolvePattern == null) throw new ArgumentNullException(nameof(resolvePattern));
        var entry = GetEntry(poolId, entryId);
        var loaded = new Dictionary<string, (SecondFloorPatternLibrary Library, TextAsset Asset)>(StringComparer.Ordinal);
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        SecondFloorPatternLibrary Resolve(string id, string expectedHash, string context)
        {
            if (!loaded.TryGetValue(id, out var data))
            {
                var asset = resolvePattern(id);
                if (!asset || asset.name != id + PatternSuffix)
                    throw new InvalidOperationException($"{poolId}/{entryId} {context} requires '{id}{PatternSuffix}.json'.");
                data = (SecondFloorPatternLibrary.Read(asset), asset);
                loaded.Add(id, data);
            }
            if (expectedHash != null)
            {
                if (!hashes.TryGetValue(id, out var actual))
                {
                    using (var sha = SHA256.Create()) actual = BitConverter.ToString(sha.ComputeHash(data.Asset.bytes)).Replace("-", "").ToLowerInvariant();
                    hashes.Add(id, actual);
                }
                if (actual != expectedHash) throw new InvalidOperationException($"{poolId}/{entryId} {context}: '{id}' does not match the published SHA-256.");
            }
            return data.Library;
        }
        var library = Resolve(entry.PatternLibraryId, entry.PatternSha256, "main");
        var slotLibraries = new SecondFloorPatternLibrary[entry.Regions.Count];
        for (int i = 0; i < entry.Regions.Count; i++)
        {
            var region = entry.Regions[i];
            var slotLibrary = region.PatternLibraryId == null ? library : Resolve(region.PatternLibraryId, region.PatternSha256, $"slot {(char)('A' + i)}");
            var knownIds = new HashSet<string>(slotLibrary.Templates.Select(t => t.Id), StringComparer.Ordinal);
            var knownFamilies = new HashSet<string>(slotLibrary.FamilyRoots.Select(t => t.FamilyId), StringComparer.Ordinal);
            if (region.AllowedTemplateIds != null)
            {
                foreach (var id in region.AllowedTemplateIds)
                    if (!knownIds.Contains(id)) throw new InvalidOperationException($"区域 {(char)('A' + i)} ({region.RegionTypeId})：模板库 {region.PatternLibraryId ?? entry.PatternLibraryId} 中没有模板 {id}，请重新选择或恢复默认。");
            }
            else if (region.AllowedTemplateFamilyIds != null)
                foreach (var family in region.AllowedTemplateFamilyIds)
                    if (!knownFamilies.Contains(family)) throw new InvalidOperationException($"区域 {(char)('A' + i)} ({region.RegionTypeId})：模板库 {region.PatternLibraryId ?? entry.PatternLibraryId} 中没有家族 {family}，请重新选择或恢复默认。");
            slotLibraries[i] = region.PatternLibraryId == null ? null : slotLibrary;
        }
        var progression = entry.Progression;
        var budget = entry.Budget;
        Func<SecondFloorPatternGenerator.Layout, double> targetDistance = null;
        if (budget.HasBounds) targetDistance = layout => budget.GetDistance(layout.Resource, layout.Difficulty);
        string mapId = $"map-pool/{poolId}/{entry.Id}/{seed.ToString(CultureInfo.InvariantCulture)}";

        bool hasExtraBridges = entry.RegionLinks.Count > Math.Max(0, entry.Regions.Count - 1);
        int maxFallbackStage = hasExtraBridges ? 6 : 5;
        SecondFloorPatternGenerator.AssemblyFailedException lastFailure = null;

        for (int stage = 0; stage <= maxFallbackStage; stage++)
        {
            int attemptSeed = stage == 0 ? seed : DeriveFallbackSeed(seed, stage);
            bool compact = stage >= 4;
            bool spanningTreeOnly = stage >= 6;
            var random = new Random(attemptSeed ^ 0x534C4F54);
            var slots = new SecondFloorPatternGenerator.SlotSettings[entry.Regions.Count];
            var counts = new int[slots.Length];
            for (int i = 0; i < slots.Length; i++)
            {
                var region = entry.Regions[i];
                counts[i] = compact ? region.StripMin : random.Next(region.StripMin, region.StripMax + 1);
                var localSpacing = compact ? (RingSpacing?)RingSpacing.Legacy : region.LocalSpacing;
                slots[i] = new SecondFloorPatternGenerator.SlotSettings(region.RegionTypeId, counts[i], region.MaxNoLoop,
                    region.AllowedTemplateFamilyIds, region.AllowedTemplateIds, slotLibraries[i],
                    region.LocalTopology, localSpacing, region.LocalBudget, region.LocalGuarantees, region.CellRanges);
            }
            var links = spanningTreeOnly ? BuildSpanningTreeLinks(entry.RegionLinks, entry.Regions.Count) : entry.RegionLinks;
            var spacing = compact ? RingSpacing.Legacy : entry.Spacing;
            var topology = new SecondFloorPatternGenerator.TopologyOptions(
                entry.SpawnRegionSlot,
                entry.MinCycleLength,
                entry.ExtraLoopChance,
                entry.LocalClustering,
                links,
                entry.Guarantees,
                entry.TeleportsOut,
                entry.EntryPoints,
                entry.MinLoopsPerRegion,
                entry.Looseness,
                entry.AllowCrossing,
                entry.CrossChance);
            try
            {
                var result = SecondFloorPatternGenerator.Generate(library, slots, attemptSeed, progression.BaseLevel,
                    progression.LevelPerHop, progression.MaxLevel, targetDistance, mapId, spacing, topology);
                if (double.IsInfinity(result.Resource) || double.IsNaN(result.Resource) ||
                    double.IsInfinity(result.Difficulty) || double.IsNaN(result.Difficulty))
                    throw new InvalidOperationException($"Map pool '{poolId}' entry '{entry.Id}' produced non-finite metrics. Check pattern weights and metrics.");
                return new GeneratedMap(poolId, entry, seed, counts, result);
            }
            catch (SecondFloorPatternGenerator.AssemblyFailedException ex)
            {
                lastFailure = ex;
            }
        }
        throw lastFailure ?? new InvalidOperationException($"Cannot assemble floor for seed {seed}.");
    }

    private static int DeriveFallbackSeed(int seed, int step) =>
        unchecked(seed + (int)((uint)step * 0x9E3779B9u) ^ (step * 0x45D9F3B));

    private static IReadOnlyList<(int From, int To)> BuildSpanningTreeLinks(IReadOnlyList<(int From, int To)> links, int regionCount)
    {
        if (links == null || links.Count <= Math.Max(0, regionCount - 1)) return links;
        var parent = Enumerable.Range(0, regionCount).ToArray();
        int Find(int x) => parent[x] == x ? x : (parent[x] = Find(parent[x]));
        var tree = new List<(int From, int To)>(Math.Max(0, regionCount - 1));
        foreach (var edge in links)
        {
            if (edge.From < 0 || edge.From >= regionCount || edge.To < 0 || edge.To >= regionCount) continue;
            int ra = Find(edge.From), rb = Find(edge.To);
            if (ra == rb) continue;
            parent[ra] = rb;
            tree.Add(edge);
        }
        return tree;
    }

    private static SecondFloorMapPools ReadDocument(JObject root)
    {
        CheckFields(root, "kind", "schemaVersion", "pools");
        string kind = Text(root, "kind");
        bool assembly = kind == "plotweave-world-assembly";
        if (!assembly && kind != "plotweave-map-pools") throw Invalid(root, "expected a map pool or world assembly.");
        Integer(root, "schemaVersion", 1, 1);
        var rawPools = ArrayField(root, "pools", 1, 64);
        var pools = new List<Pool>(rawPools.Count);
        var poolIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawPool in rawPools)
        {
            var pool = Object(rawPool);
            CheckFields(pool, "id", "name", "tier", "level", "entries");
            string id = Id(pool, "id");
            if (!poolIds.Add(id)) throw Invalid(pool, $"duplicate pool ID '{id}'.");
            int tier = pool.Property("level") != null
                ? Integer(pool, "level", 1, 64)
                : (pool.Property("tier") == null ? 0 : Integer(pool, "tier", 1, 64));
            var rawEntries = ArrayField(pool, "entries", 1, 64);
            var entries = new List<Entry>(rawEntries.Count);
            var entryIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawEntry in rawEntries)
            {
                var entry = ReadEntry(Object(rawEntry), assembly);
                if (!entryIds.Add(entry.Id)) throw Invalid(rawEntry, $"duplicate entry ID '{entry.Id}' in pool '{id}'.");
                entries.Add(entry);
            }
            pools.Add(new Pool(id, Text(pool, "name"), entries, tier));
        }
        return new SecondFloorMapPools(pools);
    }

    private static Entry ReadEntry(JObject entry, bool assembly)
    {
        CheckFields(entry, "id", "name", "weight", "patternLibraryId", "patternSha256", "regions", "regionLinks",
            "guarantees", "teleportsOut", "entryPoints", "budget", "progression",
            "ringSpacing", "spawnRegionSlot", "minCycleLength", "minLoopsPerRegion", "extraLoopChance",
            "looseness", "allowCrossing", "crossChance", "localClustering", "topology");
        string id = Id(entry, "id");
        string patternId = Id(entry, "patternLibraryId");
        string hash = ReadHash(entry);

        var rawRegions = ArrayField(entry, "regions", 1, 12);
        var regions = new RegionSlot[rawRegions.Count];
        for (int i = 0; i < regions.Length; i++)
        {
            var region = Object(rawRegions[i]);
            if (assembly) CheckFields(region, "regionTypeId", "stripMin", "stripMax", "maxNoLoop", "allowedTemplateFamilyIds", "allowedTemplateIds",
                "patternLibraryId", "patternSha256", "recipeId", "recipeName", "recipeRevision", "budget", "topology", "guarantees", "ringSpacing", "cellRanges");
            else CheckFields(region, "regionTypeId", "stripMin", "stripMax", "maxNoLoop", "allowedTemplateFamilyIds", "allowedTemplateIds");
            bool exact = region.Property("allowedTemplateIds") != null;
            string field = exact ? "allowedTemplateIds" : "allowedTemplateFamilyIds";
            string[] allowed = null;
            if (region.Property(field) != null)
            {
                if (!(region[field] is JArray list)) throw Invalid(region, $"{field} must be an array of IDs, or omitted to inherit defaults.");
                if (list.Any(t => t.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)t)))
                    throw Invalid(list, $"{field} must contain non-empty string IDs.");
                allowed = list.Values<string>().Distinct(StringComparer.Ordinal).ToArray();
            }
            int min = Integer(region, "stripMin", 3, 24);
            string libraryId = region.Property("patternLibraryId") == null ? null : Id(region, "patternLibraryId");
            string localHash = ReadHash(region);
            string recipeId = region.Property("recipeId") == null ? null : Id(region, "recipeId");
            if ((recipeId != null || localHash != null) && libraryId == null) throw Invalid(region, "pinned recipes and hashes require patternLibraryId.");
            long? revision = null;
            if (region.Property("recipeRevision") != null)
            {
                double value = Number(region, "recipeRevision", 1);
                if (value > 9007199254740991d || value != Math.Truncate(value)) throw Invalid(region["recipeRevision"], "expected a positive safe integer.");
                revision = (long)value;
            }
            var localGuarantees = region.Property("guarantees") == null ? (GuaranteeSettings?)null : ReadGuarantees(region);
            regions[i] = new RegionSlot(Id(region, "regionTypeId"), min, Integer(region, "stripMax", min, 24),
                Integer(region, "maxNoLoop", 0, 20), exact ? null : allowed, exact ? allowed : null, libraryId, localHash, recipeId,
                region.Property("recipeName") == null ? null : Text(region, "recipeName"), revision,
                ReadLocalTopology(region, entry), region.Property("ringSpacing") == null ? (RingSpacing?)null : ReadSpacing(region),
                region.Property("budget") == null ? (BudgetTargets?)null : ReadBudget(region, true), localGuarantees, ReadCellRanges(region));
        }

        var regionLinks = ReadRegionLinks(entry, regions.Length);
        var guarantees = ReadGuarantees(entry);
        var teleportsOut = ReadTeleportsOut(entry, regions.Length);
        var entryPoints = ReadEntryPoints(entry, regions.Length);

        var budget = ReadBudget(entry, false);

        var progression = ObjectField(entry, "progression");
        CheckFields(progression, "baseLevel", "levelPerHop", "maxLevel");
        int baseLevel = Integer(progression, "baseLevel", 1, int.MaxValue);
        double levelPerHop = Number(progression, "levelPerHop", 0);
        if (levelPerHop > 3.4028234e38) throw Invalid(progression["levelPerHop"], "value exceeds the supported range.");
        int maxLevel = Integer(progression, "maxLevel", baseLevel, int.MaxValue);
        var spacing = entry.Property("ringSpacing") == null ? RingSpacing.Legacy : Text(entry, "ringSpacing") switch
        {
            "legacy" => RingSpacing.Legacy,
            "balanced" => RingSpacing.Balanced,
            "spacious" => RingSpacing.Spacious,
            _ => throw Invalid(entry["ringSpacing"], "expected legacy, balanced or spacious.")
        };

        var topology = entry.Property("topology") != null ? ObjectField(entry, "topology") : null;
        int? spawnRegionSlot = ReadSpawnRegionSlot(entry, regions.Length);
        int minCycleLength = entry.Property("minCycleLength") != null
            ? Integer(entry, "minCycleLength", 3, 20)
            : (topology?.Property("minCycleLength") != null ? Integer(topology, "minCycleLength", 3, 20) : 3);
        int minLoopsPerRegion = entry.Property("minLoopsPerRegion") != null
            ? Integer(entry, "minLoopsPerRegion", 1, 8)
            : (topology?.Property("minLoopsPerRegion") != null ? Integer(topology, "minLoopsPerRegion", 1, 8) : 1);
        double extraLoopChance = entry.Property("extraLoopChance") != null
            ? UnitInterval(entry, "extraLoopChance")
            : (topology?.Property("extraLoopChance") != null ? UnitInterval(topology, "extraLoopChance") : 0d);
        double looseness = entry.Property("looseness") != null
            ? UnitInterval(entry, "looseness")
            : (topology?.Property("looseness") != null ? UnitInterval(topology, "looseness") : 0d);
        bool allowCrossing = entry.Property("allowCrossing") != null
            ? BooleanField(entry, "allowCrossing")
            : (topology?.Property("allowCrossing") != null && BooleanField(topology, "allowCrossing"));
        double crossChance = entry.Property("crossChance") != null
            ? UnitInterval(entry, "crossChance")
            : (topology?.Property("crossChance") != null ? UnitInterval(topology, "crossChance") : 0d);
        bool localClustering = entry.Property("localClustering") != null
            ? BooleanField(entry, "localClustering")
            : (topology?.Property("localClustering") != null && BooleanField(topology, "localClustering"));

        return new Entry(id, Text(entry, "name"), Number(entry, "weight", double.Epsilon), patternId, hash, regions,
            budget,
            new LevelProgression(baseLevel, (float)levelPerHop, maxLevel), spacing,
            spawnRegionSlot, minCycleLength, extraLoopChance, localClustering,
            regionLinks, guarantees, teleportsOut, entryPoints,
            minLoopsPerRegion, looseness, allowCrossing, crossChance);
    }

    private static SecondFloorCellRanges ReadCellRanges(JObject region)
    {
        var token = region["cellRanges"];
        if (token == null || token.Type == JTokenType.Null) return default;
        var ranges = Object(token);
        CheckFields(ranges, "battle", "elite", "reward", "event");

        int? ReadCount(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return null;
            if (value.Type != JTokenType.Integer || !int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int count))
                throw Invalid(value, $"expected null or a non-negative integer up to {int.MaxValue}.");
            return count;
        }

        (int? Min, int? Max) ReadRange(string key)
        {
            var row = ranges[key];
            if (row == null || row.Type == JTokenType.Null) return default;
            var bounds = Object(row);
            CheckFields(bounds, "min", "max");
            var min = ReadCount(bounds["min"]);
            var max = ReadCount(bounds["max"]);
            if (min > max) throw Invalid(bounds, "minimum must not exceed maximum.");
            return (min, max);
        }

        var result = new SecondFloorCellRanges(ReadRange("battle"), ReadRange("elite"), ReadRange("reward"), ReadRange("event"));
        if (result.Min("elite") > result.Max("battle")) throw Invalid(ranges, "elite minimum must not exceed battle maximum (battle includes elite).");
        return result;
    }

    private static string ReadHash(JObject obj)
    {
        if (obj.Property("patternSha256") == null) return null;
        var hash = Text(obj, "patternSha256");
        if (!HashPattern.IsMatch(hash)) throw Invalid(obj["patternSha256"], "expected 64 lowercase hexadecimal digits.");
        return hash;
    }

    private static RingSpacing ReadSpacing(JObject obj) => Text(obj, "ringSpacing") switch
    {
        "legacy" => RingSpacing.Legacy, "balanced" => RingSpacing.Balanced, "spacious" => RingSpacing.Spacious,
        _ => throw Invalid(obj["ringSpacing"], "expected legacy, balanced or spacious.")
    };

    private static BudgetTargets ReadBudget(JObject obj, bool optionalBounds)
    {
        var b = ObjectField(obj, "budget");
        CheckFields(b, "resourceMin", "resourceMax", "difficultyMin", "difficultyMax");
        double? Get(string field) => optionalBounds && b.Property(field) == null ? null : Bound(b, field);
        var result = new BudgetTargets(Get("resourceMin"), Get("resourceMax"), Get("difficultyMin"), Get("difficultyMax"));
        if (result.ResourceMin > result.ResourceMax || result.DifficultyMin > result.DifficultyMax) throw Invalid(b, "budget minimum must not exceed maximum.");
        return result;
    }

    private static SecondFloorPatternGenerator.TopologyOptions? ReadLocalTopology(JObject slot, JObject entry)
    {
        if (slot.Property("topology") == null) return null;
        var local = ObjectField(slot, "topology");
        CheckFields(local, "minCycleLength", "minLoopsPerRegion", "extraLoopChance", "looseness", "allowCrossing", "crossChance", "localClustering");
        var parent = entry["topology"] as JObject;
        JObject Owner(string key) => local.Property(key) != null ? local : entry.Property(key) != null ? entry : parent?.Property(key) != null ? parent : null;
        int Int(string key, int min, int max, int fallback) => Owner(key) is JObject o ? Integer(o, key, min, max) : fallback;
        double Rate(string key) => Owner(key) is JObject o ? UnitInterval(o, key) : 0d;
        bool Flag(string key) => Owner(key) is JObject o && BooleanField(o, key);
        return new SecondFloorPatternGenerator.TopologyOptions(null, Int("minCycleLength", 3, 20, 3), Rate("extraLoopChance"), Flag("localClustering"),
            null, GuaranteeSettings.None, null, null, Int("minLoopsPerRegion", 1, 8, 1), Rate("looseness"), Flag("allowCrossing"), Rate("crossChance"));
    }

    private static (int From, int To)[] ReadRegionLinks(JObject entry, int regionCount)
    {
        var prop = entry.Property("regionLinks");
        if (prop == null) return DefaultRegionLinks(regionCount);
        var rawLinks = ArrayField(entry, "regionLinks", 0, 64);
        var result = new List<(int, int)>();
        var seen = new HashSet<(int, int)>();
        foreach (var item in rawLinks)
        {
            int a, b;
            if (item is JArray pair && pair.Count == 2)
            {
                a = (int)pair[0];
                b = (int)pair[1];
            }
            else if (item is JObject obj)
            {
                a = Integer(obj, "from", 0, regionCount - 1);
                b = Integer(obj, "to", 0, regionCount - 1);
            }
            else
            {
                throw Invalid(item, "expected [from, to] pair or { from, to } object.");
            }
            if (a < 0 || a >= regionCount || b < 0 || b >= regionCount || a == b)
                throw Invalid(item, "region link indices out of range or identical.");
            var key = a < b ? (a, b) : (b, a);
            if (seen.Add(key)) result.Add(key);
        }
        return result.ToArray();
    }

    private static GuaranteeSettings ReadGuarantees(JObject entry)
    {
        if (entry.Property("guarantees") == null) return GuaranteeSettings.None;
        var g = ObjectField(entry, "guarantees");
        int shopMin = g.Property("shopMin") != null ? Integer(g, "shopMin", 0, 20) : 0;
        int restMin = g.Property("restMin") != null ? Integer(g, "restMin", 0, 20) : 0;
        int perShop = g.Property("perRegionShopMin") != null ? Integer(g, "perRegionShopMin", 0, 10) : 0;
        int perRest = g.Property("perRegionRestMin") != null ? Integer(g, "perRegionRestMin", 0, 10) : 0;
        return new GuaranteeSettings(shopMin, restMin, perShop, perRest);
    }

    private static TeleportOutSpec[] ReadTeleportsOut(JObject entry, int regionCount)
    {
        if (entry.Property("teleportsOut") == null) return Array.Empty<TeleportOutSpec>();
        var raw = ArrayField(entry, "teleportsOut", 0, 32);
        var result = new TeleportOutSpec[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var obj = Object(raw[i]);
            string id = obj.Property("id") != null ? (string)obj["id"] : $"tp_out_{i + 1}";
            int fromSlot = Integer(obj, "fromSlot", 0, regionCount - 1);
            int targetLevel = Integer(obj, "targetLevel", 1, 9);
            string targetRegion = obj.Property("targetRegionTypeId") != null ? ((string)obj["targetRegionTypeId"] ?? "") : "";
            string entryTag = obj.Property("entryTag") != null ? ((string)obj["entryTag"] ?? "") : "";
            result[i] = new TeleportOutSpec(id, fromSlot, targetLevel, targetRegion, entryTag);
        }
        return result;
    }

    private static EntryPointSpec[] ReadEntryPoints(JObject entry, int regionCount)
    {
        if (entry.Property("entryPoints") == null) return Array.Empty<EntryPointSpec>();
        var raw = ArrayField(entry, "entryPoints", 0, 32);
        var result = new EntryPointSpec[raw.Count];
        for (int i = 0; i < raw.Count; i++)
        {
            var obj = Object(raw[i]);
            string id = obj.Property("id") != null ? (string)obj["id"] : $"entry_{i + 1}";
            string entryTag = obj.Property("entryTag") != null ? ((string)obj["entryTag"] ?? id) : id;
            string sourceRegion = obj.Property("sourceRegionTypeId") != null ? ((string)obj["sourceRegionTypeId"] ?? "") : "";
            int slot = obj.Property("regionSlot") != null ? Integer(obj, "regionSlot", 0, regionCount - 1) : 0;
            result[i] = new EntryPointSpec(id, entryTag, sourceRegion, slot);
        }
        return result;
    }

    private static int? ReadSpawnRegionSlot(JObject entry, int regionCount)
    {
        var prop = entry.Property("spawnRegionSlot");
        if (prop == null) return 0;
        var token = prop.Value;
        if (token.Type == JTokenType.Null) return null;
        if (token.Type == JTokenType.Integer)
        {
            return Integer(entry, "spawnRegionSlot", 0, regionCount - 1);
        }
        if (token.Type == JTokenType.String)
        {
            string value = ((string)token)?.Trim();
            if (string.IsNullOrEmpty(value) || string.Equals(value, "random", StringComparison.OrdinalIgnoreCase))
                return null;
            if (value.Length == 1 && char.IsLetter(value[0]))
            {
                int idx = char.ToUpperInvariant(value[0]) - 'A';
                if (idx >= 0 && idx < regionCount) return idx;
            }
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num) && num >= 0 && num < regionCount)
                return num;
        }
        throw Invalid(token, $"expected 'random', valid region letter/index (0..{regionCount - 1}), or null.");
    }

    private static double UnitInterval(JObject obj, string field)
    {
        double value = Number(obj, field, 0);
        if (value > 1d) throw Invalid(obj[field], "expected a number in [0, 1].");
        return value;
    }

    private static bool BooleanField(JObject obj, string field)
    {
        var token = obj[field];
        if (token?.Type != JTokenType.Boolean)
            throw Invalid(obj, $"'{field}' must be a JSON boolean.");
        return (bool)token;
    }

    private static void CheckFields(JObject obj, params string[] names)
    {
        foreach (var field in obj.Properties())
            if (!names.Contains(field.Name, StringComparer.Ordinal)) throw Invalid(field, $"unknown field '{field.Name}'.");
    }

    private static string Id(JObject obj, string field)
    {
        string id = Text(obj, field);
        if (!IdPattern.IsMatch(id)) throw Invalid(obj[field], "expected an ID of 1–64 ASCII letters, digits, underscores or hyphens.");
        return id;
    }

    private static string Text(JObject obj, string field)
    {
        var value = obj[field];
        if (value?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value))
            throw Invalid(obj, $"'{field}' must be a non-empty string.");
        return (string)value;
    }

    private static int Integer(JObject obj, string field, int min, int max)
    {
        double value = Number(obj, field, min);
        if (value > max || value != Math.Truncate(value)) throw Invalid(obj[field], $"expected an integer in [{min}, {max}].");
        return (int)value;
    }

    private static double Number(JObject obj, string field, double min)
    {
        var token = obj[field];
        if (token?.Type != JTokenType.Integer && token?.Type != JTokenType.Float)
            throw Invalid(obj, $"'{field}' must be a JSON number.");
        double value = (double)token;
        if (double.IsNaN(value) || double.IsInfinity(value) || value < min)
            throw Invalid(token, $"expected a finite number greater than or equal to {min}.");
        return value;
    }

    private static double? Bound(JObject obj, string field) =>
        obj[field]?.Type == JTokenType.Null ? (double?)null : Number(obj, field, 0);

    private static JArray ArrayField(JObject obj, string field, int min, int max)
    {
        if (!(obj[field] is JArray array) || array.Count < min || array.Count > max)
            throw Invalid(obj, $"'{field}' must be an array with {min}–{max} items.");
        return array;
    }

    private static JObject ObjectField(JObject obj, string field) =>
        obj[field] as JObject ?? throw Invalid(obj, $"'{field}' must be an object.");

    private static JObject Object(JToken token) => token as JObject ?? throw Invalid(token, "expected a JSON object.");

    private static FormatException Invalid(JToken token, string message) =>
        new FormatException($"Map pools {(string.IsNullOrEmpty(token.Path) ? "$" : token.Path)}: {message}");
}
