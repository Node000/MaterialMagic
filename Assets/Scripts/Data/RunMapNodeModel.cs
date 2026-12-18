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
    public bool demoElite;
    public int demoExits;
    public bool isCompleted;
    public bool isAvailable = true;
    public bool isRevealed;
    public bool isHidden;
    public bool reachableSearchVisited;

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
    public bool demoBossUnlocked;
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

    // North, east, south and west. A wall may separate two adjacent streets.
    public bool HasPassage(RunMapCellModel from, RunMapCellModel to)
    {
        if (!residentialDemo) return true;
        if (from == null || to == null) return false;
        int dx = to.x - from.x, dy = to.y - from.y;
        if (System.Math.Abs(dx) + System.Math.Abs(dy) != 1) return false;
        int bit = dy == 1 ? 1 : dx == 1 ? 2 : dy == -1 ? 4 : 8;
        return (from.demoExits & bit) != 0;
    }

    public bool CanEnterCell(RunMapCellModel target)
    {
        if (target == null || !target.isAvailable)
            return false;

        if (residentialDemo)
            return HasPassage(GetCurrentCell(), target) && (!target.isBoss || demoBossUnlocked);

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
            !HasPassage(from, cell) || (residentialDemo && cell.isBoss && !demoBossUnlocked))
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
