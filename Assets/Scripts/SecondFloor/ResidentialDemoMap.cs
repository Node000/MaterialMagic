using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>One short residential district. Only street geometry comes from PlotWeave.</summary>
internal static class ResidentialDemoMap
{
    private static readonly Vector2Int[] Directions =
        { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

    public static RunMapGridModel Generate(RunManager run, ChapterData chapter, Func<LevelType, LevelData> resolve)
    {
        var recipes = JObject.Parse(Resources.Load<TextAsset>("Data/Maps/SecondFloor.region-recipes").text);
        var recipe = recipes["recipes"].First(r => (string)r["id"] == "region_1");
        var library = SecondFloorPatternLibrary.Read(Resources.Load<TextAsset>(
            "Data/Maps/Patterns/" + (string)recipe["patternLibraryId"] + ".patterns"));
        var slots = new[] { new SecondFloorPatternGenerator.SlotSettings(
            (string)recipe["regionTypeId"], 6, 2, ids: recipe["allowedTemplateIds"].ToObject<string[]>()) };

        // Prefer compact rolls. The final seed is a known connected six-strip layout.
        for (int attempt = 0; attempt <= 4; attempt++)
        {
            int seed = attempt == 4 ? 70 : run.NextRandomInt(1, int.MaxValue);
            SecondFloorFloorMap map;
            try { map = SecondFloorPatternGenerator.Generate(library, slots, seed, 1, 0, 1).Map; }
            catch (SecondFloorPatternGenerator.AssemblyFailedException) when (attempt < 4) { continue; }

            var order = new List<Vector2Int> { map.Spawn };
            var distance = new Dictionary<Vector2Int, int> { [map.Spawn] = 0 };
            for (int i = 0; i < order.Count; i++)
            {
                Vector2Int p = order[i];
                foreach (Vector2Int direction in Directions)
                {
                    Vector2Int next = p + direction;
                    if (distance.ContainsKey(next) || !map.CanStep(p, next)) continue;
                    distance[next] = distance[p] + 1;
                    order.Add(next);
                }
            }
            if (order.Count < 16 || order.Count > 42 || order.Count != map.Tiles.Count()) continue;

            // The last BFS vertex is a leaf of the spanning tree. Locking it cannot cut off an elite.
            var boss = order[order.Count - 1];
            int left = order.Min(p => p.x), bottom = order.Min(p => p.y);
            var grid = new RunMapGridModel
            {
                residentialDemo = true, width = order.Max(p => p.x) - left + 1,
                height = order.Max(p => p.y) - bottom + 1,
                playerX = map.Spawn.x - left, playerY = map.Spawn.y - bottom
            };
            foreach (Vector2Int p in order)
            {
                var cell = new RunMapCellModel { x = p.x - left, y = p.y - bottom };
                for (int d = 0; d < Directions.Length; d++)
                    if (map.CanStep(p, p + Directions[d])) cell.demoExits |= 1 << d;
                if (p == boss)
                {
                    cell.isBoss = cell.isEnd = cell.isRevealed = true;
                    cell.level = run.ResolveChapterBoss(chapter);
                }
                grid.cells.Add(cell);
            }

            var free = grid.cells.Skip(1).Take(order.Count - 2).ToList();
            void Place(RunMapCellModel cell, LevelType type)
            {
                free.Remove(cell);
                cell.level = resolve(type);
                cell.demoElite = type == LevelType.Elite;
                cell.isRevealed = cell.demoElite;
            }
            var first = free[free.Count / 2];
            Place(first, LevelType.Elite);
            var second = free.Skip(free.Count / 3)
                .OrderByDescending(c => Math.Abs(c.x - first.x) + Math.Abs(c.y - first.y)).First();
            Place(second, LevelType.Elite);
            Place(free[0], LevelType.Battle);
            Place(free[0], LevelType.Reward);
            Place(free[free.Count - 1], LevelType.Rest);
            foreach (LevelType type in new[] { LevelType.Battle, LevelType.Battle, LevelType.Battle,
                LevelType.Battle, LevelType.Reward, LevelType.Reward, LevelType.Event, LevelType.Event, LevelType.Shop })
                Place(free[run.NextRandomInt(0, free.Count)], type);
            return grid;
        }
        throw new InvalidOperationException("No connected residential demo layout available.");
    }
}
