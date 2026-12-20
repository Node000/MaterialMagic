using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>Uses PlotWeave's exported start-region previews without rerolling cells or joining adjacent walls.</summary>
internal static class ResidentialDemoMap
{
    private static readonly Vector2Int[] Directions =
        { Vector2Int.up, Vector2Int.right, Vector2Int.down, Vector2Int.left };

    public static RunMapGridModel Generate(RunManager run, ChapterData chapter, Func<LevelType, LevelData> resolve)
    {
        var maps = (JArray)JObject.Parse(Resources.Load<TextAsset>("Data/Maps/ResidentialDemo").text)["maps"];
        // Seeds 1..N can be compared directly with the browser's start-region preview.
        int index = (int)(((long)run.PlayerStatus.RunRandomSeed - 1) % maps.Count + maps.Count) % maps.Count;
        var map = SecondFloorFloorMap.Read(maps[index].ToString(Newtonsoft.Json.Formatting.None));
        return Convert(map, run.ResolveChapterBoss(chapter), resolve);
    }

    public static void RestoreRooms(RunMapGridModel grid)
    {
        if (grid == null || !grid.residentialDemo) return;
        // Pre-room saves have exits only. Match the entire graph, never replace saved encounters.
        if (!grid.cells.Any(c => c.demoDoors != 0))
        {
            var maps = (JArray)JObject.Parse(Resources.Load<TextAsset>("Data/Maps/ResidentialDemo").text)["maps"];
            foreach (var cell in grid.cells) cell.demoDoors = cell.demoExits;
            foreach (var source in maps)
            {
                if (source["cells"].Count() != grid.CellCount) continue;
                var candidate = Convert(SecondFloorFloorMap.Read(source.ToString()), null, _ => null);
                if (candidate.cells.Any(c => grid.GetCell(c.x, c.y)?.demoExits != c.demoExits)) continue;
                foreach (var c in candidate.cells) grid.GetCell(c.x, c.y).demoDoors = c.demoDoors;
                break;
            }
        }
        grid.RevealDistrictRooms();
    }

    internal static RunMapGridModel Convert(SecondFloorFloorMap map, LevelData boss, Func<LevelType, LevelData> resolve)
    {
        var tiles = map.Tiles.ToDictionary(t => t.Position);
        int left = tiles.Keys.Min(p => p.x), bottom = tiles.Keys.Min(p => p.y);
        var grid = new RunMapGridModel
        {
            residentialDemo = true, width = tiles.Keys.Max(p => p.x) - left + 1,
            height = tiles.Keys.Max(p => p.y) - bottom + 1,
            playerX = map.Spawn.x - left, playerY = map.Spawn.y - bottom
        };
        // Use the furthest empty dead end. The boss never blocks a route or replaces a reward.
        RunMapCellModel end = null;
        var queue = new Queue<Vector2Int>();
        var seen = new HashSet<Vector2Int> { map.Spawn };
        queue.Enqueue(map.Spawn);
        while (queue.Count > 0)
        {
            var p = queue.Dequeue();
            var cell = new RunMapCellModel { x = p.x - left, y = p.y - bottom };
            int degree = 0;
            for (int d = 0; d < Directions.Length; d++)
            {
                var next = p + Directions[d];
                var edge = map.GetEdge(p, next);
                if (edge == SecondFloorEdgeKind.Wall) continue;
                if (edge == SecondFloorEdgeKind.Door) cell.demoDoors |= 1 << d;
                degree++;
                cell.demoExits |= 1 << d;
                if (seen.Add(next)) queue.Enqueue(next);
            }
            switch (tiles[p].Type)
            {
                case "spawn": break;
                case "empty":
                    if (degree == 1 && p != map.Spawn) end = cell;
                    break;
                case "combat": cell.level = resolve(LevelType.Battle); break;
                case "elite": cell.level = resolve(LevelType.Elite); break;
                case "reward": cell.level = resolve(LevelType.Reward); break;
                case "event": cell.level = resolve(LevelType.Event); break;
                case "shop": cell.level = resolve(LevelType.Shop); break;
                case "rest": cell.level = resolve(LevelType.Rest); break;
                default: throw new FormatException($"Unknown district tile: {tiles[p].Type}");
            }
            grid.cells.Add(cell);
        }
        if (end == null) throw new FormatException($"No empty boss dead end in {map.Id}");
        end.isBoss = end.isEnd = true;
        end.level = boss;
        return grid;
    }
}
