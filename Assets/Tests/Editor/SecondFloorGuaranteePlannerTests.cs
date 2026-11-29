using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using UnityEngine;

public sealed class SecondFloorGuaranteePlannerTests
{
    [Test]
    public void SharedPlotWeaveFixturesMatchUnityPlacementsAndShortfalls()
    {
        string path = Path.Combine(Application.dataPath, "..", "ExternalTool", "PlotWeave", "tests", "fixtures", "guarantees.json");
        var cases = (JArray)JObject.Parse(File.ReadAllText(path))["cases"];
        Assert.That(cases.Count, Is.GreaterThan(0));
        foreach (var item in cases)
        {
            var cells = item["cells"].Select(c => new SecondFloorGuaranteePlanner.Cell {
                X = (int)c["x"], Y = (int)c["y"], Strip = (string)c["strip"], Region = (int)c["region"],
                Type = (string)c["type"], Rolled = (string)c["rolled"] ?? (string)c["type"],
                Normal = (bool?)c["normal"] ?? true, Locked = (bool?)c["locked"] ?? false,
                Allowed = c["pool"]?.Values<string>().ToArray() ?? Array.Empty<string>()
            }).ToArray();
            int Get(string key) => (int?)item["guarantees"][key] ?? 0;
            var result = SecondFloorGuaranteePlanner.Plan(cells, Enumerable.Range(0, (int)item["regionCount"]),
                Get("shopMin"), Get("restMin"), Get("perRegionShopMin"), Get("perRegionRestMin"));
            var expected = item["expected"].Select(p => ((int)p[0], (int)p[1], (string)p[2])).ToArray();
            var missing = (item["missing"] ?? new JArray()).Select(m => ((int)m[0], (string)m[1], (int)m[2])).ToArray();
            Assert.That(result.Changes.Select(p => (p.X, p.Y, p.Target)), Is.EquivalentTo(expected), (string)item["name"]);
            Assert.That(result.Missing, Is.EquivalentTo(missing), (string)item["name"]);
        }
    }
}
