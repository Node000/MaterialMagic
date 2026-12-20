using System.Collections.Generic;
using UnityEngine;

public class RunMapNodeModel
{
    public LevelData leftLevel;
    public LevelData rightLevel;
    public LevelData selectedLevel;
    public bool fixedSingleChoice;
    public bool leftHidden;
    public bool rightHidden;
}

public class RunMapCellModel
{
    public int x;
    public int y;
    public LevelData level;
    public bool isBoss;
    public bool isEnd;
    public int demoExits;
    public int demoDoors;
    public bool isCompleted;
    public bool isAvailable = true;
    public bool isRevealed;
    public bool isHidden;
    public bool reachableSearchVisited;

    // A boss marker is always visible but does not explore its surroundings.
    public bool IsContentVisible => isRevealed || isBoss || previewThroughDoor;
    internal bool previewThroughDoor;
    public LevelType DisplayType => isBoss ? LevelType.Elite : level != null ? level.levelType : LevelType.Battle;
}

public class RunMapGridModel
{
    public int width;
    public int height;
    public int playerX;
    public int playerY;
    public bool bossMapActive;
    public bool residentialDemo;
    public readonly List<RunMapCellModel> cells = new List<RunMapCellModel>();
    private readonly Queue<RunMapCellModel> reachableQueue = new Queue<RunMapCellModel>();

    public int CellCount => cells.Count;

    public bool HasFixedBossPath
    {
        get
        {
            for (int i = 0; i < cells.Count; i++)
            {
                RunMapCellModel cell = cells[i];
                if (cell != null && cell.isEnd)
                    return true;
            }
            return false;
        }
    }

    public bool IsCurrentCellEnd
    {
        get
        {
            RunMapCellModel cell = GetCurrentCell();
            return cell != null && cell.isEnd;
        }
    }

    public bool IsShapeVisible(RunMapCellModel cell)
        => cell?.isBoss == true || IsWithinExploredArea(cell);

    private readonly HashSet<RunMapCellModel> outlined = new HashSet<RunMapCellModel>();

    public bool IsWithinExploredArea(RunMapCellModel cell)
        => cell != null && (!residentialDemo || cell.isRevealed || outlined.Contains(cell));

    // Expand through open floor twice. Only the transition between passes may cross a door.
    public void RevealDistrictRooms()
    {
        var queue = new Queue<RunMapCellModel>();
        var current = GetCurrentCell();
        if (current == null) return;
        current.isRevealed = true;
        outlined.Clear();
        foreach (var cell in cells)
        {
            // A look through a door is temporary and must never seed room exploration.
            cell.previewThroughDoor = !cell.isRevealed && cell.isAvailable &&
                (current.demoDoors & DirectionBit(current, cell)) != 0 && HasPassage(current, cell);
            if (cell.isRevealed) queue.Enqueue(cell);
        }

        void Expand(bool preview)
        {
            while (queue.Count > 0)
            {
                var from = queue.Dequeue();
                foreach (var next in cells)
                {
                    if (next.isRevealed || !next.isAvailable || !HasPassage(from, next)) continue;
                    if ((from.demoDoors & DirectionBit(from, next)) != 0)
                    {
                        if (!preview) outlined.Add(next);
                        continue;
                    }
                    if (preview && !outlined.Add(next)) continue;
                    if (!preview) next.isRevealed = true;
                    queue.Enqueue(next);
                }
            }
        }
        Expand(false);
        foreach (var cell in outlined)
            if (!cell.isRevealed) queue.Enqueue(cell);
        Expand(true);
    }

    private static int DirectionBit(RunMapCellModel from, RunMapCellModel to)
    {
        int dx = to.x - from.x, dy = to.y - from.y;
        if (System.Math.Abs(dx) + System.Math.Abs(dy) != 1) return 0;
        return dy == 1 ? 1 : dx == 1 ? 2 : dy == -1 ? 4 : 8;
    }

    // North, east, south and west. A wall may separate two adjacent streets.
    public bool HasPassage(RunMapCellModel from, RunMapCellModel to)
    {
        if (!residentialDemo) return true;
        if (from == null || to == null) return false;
        return (from.demoExits & DirectionBit(from, to)) != 0;
    }

    public bool CanEnterCell(RunMapCellModel target)
    {
        if (target == null || !target.isAvailable)
            return false;

        if (residentialDemo)
            return HasPassage(GetCurrentCell(), target);

        if (!HasFixedBossPath || !target.isBoss)
            return true;

        if (target.isCompleted)
            return true;

        for (int i = 0; i < cells.Count; i++)
        {
            RunMapCellModel cell = cells[i];
            if (cell != null && cell.isBoss && cell.x == target.x && cell.y < target.y && !cell.isCompleted)
                return false;
        }
        return true;
    }

    public RunMapCellModel GetCell(int x, int y)
    {
        for (int i = 0; i < cells.Count; i++)
        {
            RunMapCellModel cell = cells[i];
            if (cell != null && cell.x == x && cell.y == y)
                return cell;
        }
        return null;
    }

    public RunMapCellModel GetCurrentCell()
    {
        return GetCell(playerX, playerY);
    }

    public bool IsCellReachable(int x, int y)
    {
        RunMapCellModel target = GetCell(x, y);
        if (target == null || !target.isAvailable)
            return false;

        RunMapCellModel start = GetCurrentCell();
        if (start == null || !start.isAvailable)
            return false;

        for (int i = 0; i < cells.Count; i++)
        {
            RunMapCellModel cell = cells[i];
            if (cell != null)
                cell.reachableSearchVisited = false;
        }

        reachableQueue.Clear();
        start.reachableSearchVisited = true;
        reachableQueue.Enqueue(start);
        while (reachableQueue.Count > 0)
        {
            RunMapCellModel cell = reachableQueue.Dequeue();
            if (cell == target)
                return true;

            EnqueueReachableNeighbor(cell, cell.x, cell.y + 1);
            EnqueueReachableNeighbor(cell, cell.x, cell.y - 1);
            EnqueueReachableNeighbor(cell, cell.x - 1, cell.y);
            EnqueueReachableNeighbor(cell, cell.x + 1, cell.y);
        }
        return false;
    }

    private void EnqueueReachableNeighbor(RunMapCellModel from, int x, int y)
    {
        RunMapCellModel cell = GetCell(x, y);
        if (cell == null || !cell.isAvailable || cell.reachableSearchVisited ||
            !HasPassage(from, cell))
            return;

        cell.reachableSearchVisited = true;
        reachableQueue.Enqueue(cell);
    }

    public void ClampPosition(ref int x, ref int y)
    {
        int safeWidth = Mathf.Max(1, width);
        int safeHeight = Mathf.Max(1, height);
        x = Mathf.Clamp(x, 0, safeWidth - 1);
        y = Mathf.Clamp(y, 0, safeHeight - 1);
    }
}
