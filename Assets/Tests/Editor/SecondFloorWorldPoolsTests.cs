using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed class SecondFloorWorldPoolsTests
{
    private static TextAsset LoadSamplePatternsFixture()
    {
        string path = System.IO.Path.Combine(Application.dataPath, "..", "ExternalTool", "PlotWeave", "tests", "fixtures", "Sample.patterns.json");
        Assert.That(System.IO.File.Exists(path), Is.True, $"Missing sample fixture: {path}");
        return new TextAsset(System.IO.File.ReadAllText(path)) { name = "Sample.patterns" };
    }

    [Test]
    public void ReadsFourTierWorldPoolJsonAndGeneratesByTier()
    {
        var samplePatterns = LoadSamplePatternsFixture();
        try
        {
            Assert.That(samplePatterns, Is.Not.Null);

            string json = BuildFourTierJson();
            var pools = SecondFloorMapPools.Read(json);
            Assert.That(pools.Pools.Count, Is.EqualTo(4));

            for (int tier = 1; tier <= 4; tier++)
            {
                var pool = pools.GetPoolForTier(tier);
                Assert.That(pool.Tier, Is.EqualTo(tier));
                Assert.That(pool.Id, Is.EqualTo($"level-{tier}"));

                var generated = pools.GenerateForTier(tier, 100 + tier, samplePatterns);
                Assert.That(generated.Strips.Count(s => s.Slot < 0), Is.EqualTo(3));
                Assert.That(ShortestRegionCycle(generated), Is.GreaterThanOrEqualTo(4));
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(samplePatterns); }
    }

    [Test]
    public void MinCycleLengthPreventsShortThreeStripCyclesAcrossSeeds()
    {
        var samplePatterns = LoadSamplePatternsFixture();
        try
        {
            Assert.That(samplePatterns, Is.Not.Null);

            var doc = JObject.Parse(BuildFourTierJson());
            var entry = (JObject)doc["pools"][0]["entries"][0];
            entry["minCycleLength"] = 4;
            entry["extraLoopChance"] = 0.6;
            entry["localClustering"] = true;

            var pools = SecondFloorMapPools.Read(doc.ToString());
            foreach (int seed in new[] { 11, 23, 37, 53, 71, 89 })
            {
                var generated = pools.Generate("level-1", "tier1_standard", seed, samplePatterns);
                int girth = ShortestRegionCycle(generated);
                Assert.That(girth, Is.GreaterThanOrEqualTo(4), $"Seed {seed} produced short cycle of length {girth}");
            }
        }
        finally { UnityEngine.Object.DestroyImmediate(samplePatterns); }
    }

    [Test]
    public void SpawnRegionSlotSupportsExplicitSlotAndRandomAcrossRegions()
    {
        var samplePatterns = LoadSamplePatternsFixture();
        try
        {
            Assert.That(samplePatterns, Is.Not.Null);

            foreach (var (code, expectedSlot) in new[] { ("A", 0), ("B", 1), ("C", 2) })
            {
                var doc = JObject.Parse(BuildFourTierJson());
                doc["pools"][0]["entries"][0]["spawnRegionSlot"] = code;
                var pools = SecondFloorMapPools.Read(doc.ToString());
                var generated = pools.Generate("level-1", "tier1_standard", 42, samplePatterns);
                Assert.That(generated.SpawnRegionSlot, Is.EqualTo(expectedSlot));
                var spawnStrip = generated.Strips.Single(s =>
                    generated.Map.Tiles.Any(t => t.Position == generated.Map.Spawn && t.StripIds.Contains(s.Id)));
                Assert.That(spawnStrip.Slot, Is.EqualTo(expectedSlot));
            }

            var randomDoc = JObject.Parse(BuildFourTierJson());
            randomDoc["pools"][0]["entries"][0]["spawnRegionSlot"] = "random";
            var randomPools = SecondFloorMapPools.Read(randomDoc.ToString());
            var seen = new HashSet<int>();
            for (int seed = 1; seed <= 20; seed++)
            {
                var generated = randomPools.Generate("level-1", "tier1_standard", seed, samplePatterns);
                seen.Add(generated.SpawnRegionSlot);
            }
            Assert.That(seen.Count, Is.GreaterThanOrEqualTo(2));
        }
        finally { UnityEngine.Object.DestroyImmediate(samplePatterns); }
    }

    [Test]
    public void ThreeLevelDefaultPoolGeneratesK32Level1SingleRegionLevel2With3EntriesAndSpaceLevel3()
    {
        var mainPatterns = Resources.Load<TextAsset>("Data/Maps/Patterns/Main.patterns");
        var poolAsset = Resources.Load<TextAsset>(SecondFloorMapPools.ResourcePath);
        Assert.That(mainPatterns, Is.Not.Null);
        Assert.That(poolAsset, Is.Not.Null);

        var pools = SecondFloorMapPools.Read(poolAsset.text);
        Assert.That(pools.Pools.Count, Is.EqualTo(3));

        // 1级地图：5区 6桥（含之前报错的种子 -779386330），5个单向传送，至少2商店2休整，且全图仅唯一1个出生点格
        foreach (int seed in new[] { 2026, -779386330 })
        {
            var lv1 = pools.GenerateForTier(1, seed, mainPatterns);
            Assert.That(lv1.StripCounts.Count, Is.EqualTo(5));
            Assert.That(lv1.Strips.Count(s => s.Slot < 0), Is.EqualTo(6));
            Assert.That(lv1.Map.Teleports.Count, Is.EqualTo(5));
            Assert.That(lv1.Map.Tiles.Count(t => t.Type == "spawn"), Is.EqualTo(1));
            Assert.That(lv1.Map.Tiles.Count(t => t.Type == "shop"), Is.GreaterThanOrEqualTo(2));
            Assert.That(lv1.Map.Tiles.Count(t => t.Type == "rest"), Is.GreaterThanOrEqualTo(2));
        }

        // 2级地图：1区 0桥，3个对应入口点（A1：仍仅唯一1个spawn格），1个通往3级太空的传送，至少1商店1休整
        var lv2 = pools.GenerateForTier(2, 2027, mainPatterns);
        Assert.That(lv2.StripCounts.Count, Is.EqualTo(1));
        Assert.That(lv2.Strips.Count(s => s.Slot < 0), Is.EqualTo(0));
        Assert.That(lv2.Map.EntryPoints.Count, Is.EqualTo(3));
        Assert.That(lv2.Map.Tiles.Count(t => t.Type == "spawn"), Is.EqualTo(1));
        Assert.That(lv2.Map.Teleports.Count, Is.EqualTo(1));
        Assert.That(lv2.Map.Teleports[0].TargetLevel, Is.EqualTo(3));
        Assert.That(lv2.Map.Tiles.Count(t => t.Type == "shop"), Is.GreaterThanOrEqualTo(1));
        Assert.That(lv2.Map.Tiles.Count(t => t.Type == "rest"), Is.GreaterThanOrEqualTo(1));

        // 3级地图：3区全太空（三角3桥），3个对应入口点（A1：仍仅唯一1个spawn格），至少2商店2休整
        var lv3 = pools.GenerateForTier(3, 2028, mainPatterns);
        Assert.That(lv3.StripCounts.Count, Is.EqualTo(3));
        Assert.That(lv3.Strips.Count(s => s.Slot < 0), Is.EqualTo(3));
        Assert.That(lv3.Map.EntryPoints.Count, Is.EqualTo(3));
        Assert.That(lv3.Map.Tiles.Count(t => t.Type == "spawn"), Is.EqualTo(1));
        Assert.That(lv3.Map.Tiles.Count(t => t.Type == "shop"), Is.GreaterThanOrEqualTo(2));
        Assert.That(lv3.Map.Tiles.Count(t => t.Type == "rest"), Is.GreaterThanOrEqualTo(2));
    }

    [Test]
    public void CustomFamilyListsDistinguishInheritanceEmptyAndMissingFamilies()
    {
        var doc = JObject.Parse(BuildFourTierJson());
        var regions = (JArray)doc["pools"][0]["entries"][0]["regions"];
        regions[1]["allowedTemplateFamilyIds"] = new JArray();
        var pools = SecondFloorMapPools.Read(doc.ToString());
        var slots = pools.Pools[0].Entries[0].Regions;
        Assert.That(slots[0].AllowedTemplateFamilyIds, Is.Null);
        Assert.That(slots[1].AllowedTemplateFamilyIds, Is.Empty);
        var ex = Assert.Throws<InvalidOperationException>(() => pools.GenerateForTier(1, 42));
        StringAssert.Contains("区域 B", ex.Message);
        regions[1]["allowedTemplateFamilyIds"] = new JArray("deleted-family");
        ex = Assert.Throws<InvalidOperationException>(() => SecondFloorMapPools.Read(doc.ToString()).GenerateForTier(1, 42));
        StringAssert.Contains("deleted-family", ex.Message);
        StringAssert.Contains("Sample", ex.Message);
        regions[1]["allowedTemplateFamilyIds"] = JValue.CreateNull();
        Assert.Throws<FormatException>(() => SecondFloorMapPools.Read(doc.ToString()));
    }

    [Test]
    public void SameTypeSlotsMustShareABridgeFamily()
    {
        var samplePatterns = LoadSamplePatternsFixture();
        try
        {
            var doc = JObject.Parse(BuildFourTierJson());
            var regions = (JArray)doc["pools"][0]["entries"][0]["regions"];
            var templates = (JArray)JObject.Parse(samplePatterns.text)["stripTemplates"];
            var normal = templates.Where(t => (string)t["role"] != "bridge" && t["parentTemplateId"]?.Type != JTokenType.String).Select(t => (string)t["id"]).ToArray();
            for (int i = 0; i < 2; i++)
            {
                regions[i]["regionTypeId"] = "city";
                var families = new JArray(normal);
                families.Add(i == 0 ? "tpl_bridge_airlock4" : "tpl_bridge_cargo5");
                regions[i]["allowedTemplateFamilyIds"] = families;
            }
            var ex = Assert.Throws<InvalidOperationException>(() => SecondFloorMapPools.Read(doc.ToString()).GenerateForTier(1, 42, samplePatterns));
            StringAssert.Contains("区域 A (city)", ex.Message);
            StringAssert.Contains("区域 B (city)", ex.Message);
            StringAssert.Contains("桥接", ex.Message);
        }
        finally { UnityEngine.Object.DestroyImmediate(samplePatterns); }
    }

    [Test]
    public void ExactChildSelectionAppliesToSpawnNormalAndBothBridgeEnds()
    {
        var samplePatterns = LoadSamplePatternsFixture();
        try
        {
            var doc = JObject.Parse(BuildFourTierJson());
            var regions = (JArray)doc["pools"][0]["entries"][0]["regions"];
            var library = JObject.Parse(samplePatterns.text);
            var templates = (JArray)library["stripTemplates"];
            var children = new List<string>();
            var roots = templates.Where(t => t["parentTemplateId"]?.Type != JTokenType.String).ToArray();
            foreach (var root in roots)
            {
                var child = root.DeepClone();
                string id = (string)root["id"] + "_selected";
                child["parentTemplateId"] = (string)root["id"];
                child["id"] = id;
                templates.Add(child);
                children.Add(id);
            }
            foreach (var region in regions)
            {
                region["allowedTemplateFamilyIds"] = new JArray("obsolete");
                region["allowedTemplateIds"] = new JArray(children);
            }
            var patterns = new TextAsset(library.ToString()) { name = "Sample.patterns" };
            try
            {
                var result = SecondFloorMapPools.Read(doc.ToString()).GenerateForTier(1, 101, patterns);
                Assert.That(result.Strips.Count(s => s.Slot < 0), Is.EqualTo(3));
                Assert.That(result.Strips.All(s => children.Contains(s.TemplateId)), Is.True);
                regions[1]["allowedTemplateIds"] = new JArray(roots.Select(t => (string)t["id"]));
                var error = Assert.Throws<InvalidOperationException>(() => SecondFloorMapPools.Read(doc.ToString()).GenerateForTier(1, 101, patterns));
                StringAssert.Contains("桥接", error.Message);
            }
            finally { UnityEngine.Object.DestroyImmediate(patterns); }
        }
        finally { UnityEngine.Object.DestroyImmediate(samplePatterns); }
    }

    [Test]
    public void AssemblyResolvesDistinctRegionLibrariesAndUsesMainLibraryForBridge()
    {
        var sample = LoadSamplePatternsFixture();
        var doc = JObject.Parse(BuildFourTierJson());
        doc["kind"] = "plotweave-world-assembly";
        var entry = (JObject)doc["pools"][0]["entries"][0];
        var regions = (JArray)entry["regions"];
        regions.RemoveAt(2);
        entry["regionLinks"] = new JArray(new JArray(0, 1));
        entry["spawnRegionSlot"] = "A";
        var assets = new Dictionary<string, TextAsset> { ["Sample"] = sample };
        var resolved = new List<string>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                string id = "Area" + i;
                var library = JObject.Parse(sample.text);
                foreach (var template in ((JArray)library["stripTemplates"]).OfType<JObject>().ToArray())
                {
                    if ((string)template["role"] == "bridge") { template.Remove(); continue; }
                    template["id"] = id + "_" + (string)template["id"];
                    if (template["parentTemplateId"]?.Type == JTokenType.String)
                        template["parentTemplateId"] = id + "_" + (string)template["parentTemplateId"];
                }
                assets[id] = new TextAsset(library.ToString()) { name = id + ".patterns" };
                regions[i]["patternLibraryId"] = id;
                regions[i]["recipeId"] = "recipe_" + i;
                regions[i]["recipeName"] = id;
                regions[i]["recipeRevision"] = 1;
            }
            TextAsset Resolve(string id) { resolved.Add(id); return assets[id]; }
            var generated = SecondFloorMapPools.Read(doc.ToString()).Generate("level-1", "tier1_standard", 101, Resolve);
            Assert.That(resolved.Distinct(), Is.EquivalentTo(assets.Keys));
            Assert.That(generated.Strips.Count(s => s.Slot < 0), Is.EqualTo(1));
            foreach (var strip in generated.Strips.Where(s => s.Slot >= 0))
                StringAssert.StartsWith("Area" + strip.Slot + "_", strip.TemplateId);
            regions[1]["patternSha256"] = new string('0', 64);
            Assert.Throws<InvalidOperationException>(() => SecondFloorMapPools.Read(doc.ToString()).Generate("level-1", "tier1_standard", 101, Resolve));
        }
        finally
        {
            foreach (var asset in assets.Values) UnityEngine.Object.DestroyImmediate(asset);
        }
    }

    private static string BuildFourTierJson()
    {
        var tiers = new JArray();
        for (int tier = 1; tier <= 4; tier++)
        {
            tiers.Add(new JObject
            {
                ["id"] = $"level-{tier}",
                ["name"] = $"等级 {tier}",
                ["tier"] = tier,
                ["entries"] = new JArray
                {
                    new JObject
                    {
                        ["id"] = $"tier{tier}_standard",
                        ["name"] = $"等级 {tier} 标准图",
                        ["weight"] = 1,
                        ["patternLibraryId"] = "Sample",
                        ["ringSpacing"] = "balanced",
                        ["spawnRegionSlot"] = "random",
                        ["minCycleLength"] = 4,
                        ["extraLoopChance"] = 0.4,
                        ["localClustering"] = true,
                        ["regions"] = new JArray
                        {
                            new JObject { ["regionTypeId"] = "city", ["stripMin"] = 6, ["stripMax"] = 6, ["maxNoLoop"] = 1 },
                            new JObject { ["regionTypeId"] = "factory", ["stripMin"] = 6, ["stripMax"] = 6, ["maxNoLoop"] = 1 },
                            new JObject { ["regionTypeId"] = "suburb", ["stripMin"] = 6, ["stripMax"] = 6, ["maxNoLoop"] = 1 },
                        },
                        ["budget"] = new JObject
                        {
                            ["resourceMin"] = null,
                            ["resourceMax"] = null,
                            ["difficultyMin"] = null,
                            ["difficultyMax"] = null,
                        },
                        ["progression"] = new JObject
                        {
                            ["baseLevel"] = tier,
                            ["levelPerHop"] = 0.75,
                            ["maxLevel"] = 20,
                        },
                    }
                }
            });
        }
        return new JObject
        {
            ["kind"] = "plotweave-map-pools",
            ["schemaVersion"] = 1,
            ["pools"] = tiers,
        }.ToString();
    }

    [Test]
    public void RegionBoundsMatchPlotWeaveFixtures()
    {
        string path = System.IO.Path.Combine(Application.dataPath, "..", "ExternalTool", "PlotWeave",
            "tests", "fixtures", "region-bounds.json");
        var cases = JArray.Parse(System.IO.File.ReadAllText(path));
        Assert.That(cases.Count, Is.Positive);
        var doc = JObject.Parse(BuildFourTierJson());
        doc["kind"] = "plotweave-world-assembly";
        var entry = (JObject)doc["pools"][0]["entries"][0];
        entry["patternLibraryId"] = "Main";
        entry["spawnRegionSlot"] = "A";
        entry["regionLinks"] = new JArray();
        var slot = new JObject { ["regionTypeId"] = "suburb_1", ["stripMin"] = 5, ["stripMax"] = 6, ["maxNoLoop"] = 1 };
        entry["regions"] = new JArray(slot);
        foreach (var item in cases)
        {
            slot["cellRanges"] = item["ranges"];
            string json = doc.ToString();
            if ((bool)item["valid"])
                Assert.DoesNotThrow(() => SecondFloorMapPools.Read(json), item.ToString());
            else
                Assert.Throws<FormatException>(() => SecondFloorMapPools.Read(json), item.ToString());
        }
    }

    [Test]
    public void RegionCellRangesApplyShopRewardAndRejectImpossibleBounds()
    {
        var doc = JObject.Parse(BuildFourTierJson());
        doc["kind"] = "plotweave-world-assembly";
        var entry = (JObject)doc["pools"][0]["entries"][0];
        entry["patternLibraryId"] = "Main";
        entry["spawnRegionSlot"] = "A";
        entry["regionLinks"] = new JArray();
        var slot = new JObject { ["regionTypeId"] = "suburb_1", ["stripMin"] = 5, ["stripMax"] = 6, ["maxNoLoop"] = 1,
            ["guarantees"] = new JObject { ["shopMin"] = 1 }, ["cellRanges"] = JObject.Parse("{reward:{min:1,max:null}}") };
        entry["regions"] = new JArray(slot);
        var lib = Resources.Load<TextAsset>("Data/Maps/Patterns/Main.patterns");
        Assert.That(lib, Is.Not.Null);
        var floor = SecondFloorMapPools.Read(doc.ToString()).Generate("level-1", "tier1_standard", 1, lib);
        Assert.That(floor.Map.Tiles.Count(t => t.Type == "reward"), Is.GreaterThanOrEqualTo(1));
        Assert.That(floor.Map.Tiles.Count(t => t.Type == "shop"), Is.GreaterThanOrEqualTo(1));
        slot["cellRanges"] = JObject.Parse("{battle:{max:0},elite:{min:1}}");
        Assert.Throws<FormatException>(() => SecondFloorMapPools.Read(doc.ToString()));
    }

    [Test]
    public void TemplateCellRangesEnforcePerStripBoundsJointlyWithRegionAndExemptPostProcessing()
    {
        var mainAsset = Resources.Load<TextAsset>("Data/Maps/Patterns/Main.patterns");
        Assert.That(mainAsset, Is.Not.Null);
        var library = JObject.Parse(mainAsset.text);
        var templates = (JArray)library["stripTemplates"];

        // 1) Infeasible template cellRanges must be rejected at parse time
        var badDoc = (JObject)library.DeepClone();
        var firstNormal = ((JArray)badDoc["stripTemplates"]).OfType<JObject>().First(t => (string)t["role"] == "normal");
        firstNormal["cellRanges"] = JObject.Parse("{battle:{min:99}}");
        var badAsset = new TextAsset(badDoc.ToString()) { name = "Bad.patterns" };
        try { Assert.Throws<FormatException>(() => SecondFloorPatternLibrary.Read(badAsset)); }
        finally { UnityEngine.Object.DestroyImmediate(badAsset); }

        // 2) Apply a battle [1..1] + empty [0..2] bound on a fuzzy-heavy normal template and test joint solver + exemption
        var cells = new List<SecondFloorGuaranteePlanner.Cell>
        {
            new SecondFloorGuaranteePlanner.Cell { Strip = "s0", Region = 0, Type = "combat", Allowed = new[] { "combat", "empty", "event" },
                StripCellRanges = new SecondFloorTemplateCellRanges(new Dictionary<string, (int?, int?)> { ["battle"] = (1, 1) }) },
            new SecondFloorGuaranteePlanner.Cell { Strip = "s0", Region = 0, Type = "combat", Allowed = new[] { "combat", "empty", "event" },
                StripCellRanges = new SecondFloorTemplateCellRanges(new Dictionary<string, (int?, int?)> { ["battle"] = (1, 1) }) },
            new SecondFloorGuaranteePlanner.Cell { Strip = "s1", Region = 0, Type = "empty", Allowed = new[] { "combat", "empty", "event" },
                StripCellRanges = new SecondFloorTemplateCellRanges(new Dictionary<string, (int?, int?)> { ["battle"] = (1, 1) }) },
            new SecondFloorGuaranteePlanner.Cell { Strip = "s1", Region = 0, Type = "empty", Allowed = new[] { "combat", "empty", "event" },
                StripCellRanges = new SecondFloorTemplateCellRanges(new Dictionary<string, (int?, int?)> { ["battle"] = (1, 1) }) },
        };
        var plan = new SecondFloorGuaranteePlanner.Result();
        var regionRanges = new SecondFloorCellRanges((2, 2), (null, null), (null, null), (null, null));
        Assert.That(SecondFloorCellRangePlanner.TryApply(cells, 0, regionRanges, plan, out string violation), Is.True, violation);
        Assert.That(cells.Where(c => c.Strip == "s0").Count(c => c.Type == "combat" || c.Type == "elite"), Is.EqualTo(1));
        Assert.That(cells.Where(c => c.Strip == "s1").Count(c => c.Type == "combat" || c.Type == "elite"), Is.EqualTo(1));

        // 3) Post-processed cell exempts template min shortfall
        var tpStripRange = new SecondFloorTemplateCellRanges(new Dictionary<string, (int?, int?)> { ["battle"] = (1, 2) });
        Assert.That(tpStripRange.Violation(new[] { ("teleport", true), ("empty", false) }), Is.Null);
        Assert.That(tpStripRange.Violation(new[] { ("empty", false), ("empty", false) }), Is.Not.Null);
    }

    private static int ShortestRegionCycle(SecondFloorMapPools.GeneratedMap generated)
    {
        int best = int.MaxValue;
        foreach (int slot in new[] { 0, 1, 2 })
        {
            var nodes = new HashSet<int>(generated.Strips.Where(s => s.Slot == slot).Select(s => s.Index));
            var adj = nodes.ToDictionary(n => n, _ => new List<int>());
            var edges = new List<(int A, int B)>();
            foreach (var join in generated.Joins)
            {
                if (!nodes.Contains(join.Left) || !nodes.Contains(join.Right)) continue;
                adj[join.Left].Add(join.Right);
                adj[join.Right].Add(join.Left);
                edges.Add((join.Left, join.Right));
            }
            foreach (var (u, v) in edges)
            {
                var dist = new Dictionary<int, int> { [u] = 0 };
                var queue = new Queue<int>();
                queue.Enqueue(u);
                while (queue.Count > 0)
                {
                    int cur = queue.Dequeue();
                    int d = dist[cur];
                    if (d + 1 >= best) break;
                    foreach (int nxt in adj[cur])
                    {
                        if ((cur == u && nxt == v) || (cur == v && nxt == u)) continue;
                        if (nxt == v)
                        {
                            best = Math.Min(best, d + 2);
                            break;
                        }
                        if (!dist.ContainsKey(nxt))
                        {
                            dist[nxt] = d + 1;
                            queue.Enqueue(nxt);
                        }
                    }
                }
            }
        }
        return best;
    }
}
