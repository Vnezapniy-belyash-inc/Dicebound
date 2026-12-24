using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>A square-grid route encoded as one direction per five-foot step.</summary>
internal static class TokenCellRoute
{
    internal const int MaxSteps = 384;
    internal const int FeetPerStep = 5;
    private static readonly Vector2Int[] Directions =
    {
        new(1, 0), new(1, 1), new(0, 1), new(-1, 1),
        new(-1, 0), new(-1, -1), new(0, -1), new(1, -1)
    };

    internal static Vector2Int Next(Vector2Int cell, byte step) => cell + Directions[step & 7];
    internal static bool InBounds(GridManager grid, Vector2Int cell) =>
        cell.x >= 0 && cell.y >= 0 && cell.x < grid.Width && cell.y < grid.Height;

    private static Vector2 Center(Vector2Int cell) => new Vector2(cell.x + .5f, cell.y + .5f);

    internal static bool CanEnter(FogVisibility geometry, Vector2Int from, Vector2Int to, Predicate<Vector2Int> known)
    {
        bool toKnown = known == null || known(to);
        if (toKnown && geometry.InsideObstacle(Center(to))) return false;
        if (!toKnown || (known != null && !known(from))) return true;
        // A diagonal touches the shared vertex. Only straight steps cross a wall edge.
        return (from.x != to.x && from.y != to.y) || geometry.HasLineOfSight(Center(from), Center(to));
    }

    internal static bool Append(GridManager grid, FogVisibility geometry,
        Vector2Int start, Vector2Int finish, Predicate<Vector2Int> known, bool singleStep, List<byte> result)
    {
        if (!InBounds(grid, start) || !InBounds(grid, finish)) return false;
        if (start == finish) return true;
        if (singleStep)
        {
            int dir = Array.IndexOf(Directions, finish - start);
            if (dir < 0 || !CanEnter(geometry, start, finish, known)) return false;
            result.Add((byte)dir);
            return true;
        }

        int serial = 0;
        var open = new SortedSet<(int Total, int Remaining, int Deviation, int Order, int X, int Y)>();
        var distances = new Dictionary<Vector2Int, int> { [start] = 0 };
        var incoming = new Dictionary<Vector2Int, byte>();
        int estimate = Estimate(start, finish);
        open.Add((estimate, estimate, 0, serial++, start.x, start.y));

        // Aiming over the board must remain responsive even on a large fully blocked map.
        for (int visited = 0; open.Count > 0 && visited < 4096; visited++)
        {
            var best = open.Min;
            open.Remove(best);
            var cell = new Vector2Int(best.X, best.Y);
            if (best.Total - best.Remaining != distances[cell]) continue;
            if (cell == finish)
            {
                int begin = result.Count;
                while (cell != start && result.Count < MaxSteps)
                {
                    byte step = incoming[cell];
                    result.Add(step);
                    cell -= Directions[step & 7];
                }
                if (cell != start)
                {
                    result.RemoveRange(begin, result.Count - begin);
                    return false;
                }
                result.Reverse(begin, result.Count - begin);
                return true;
            }

            for (int dir = 0; dir < Directions.Length; dir++)
            {
                var next = cell + Directions[dir];
                if (!InBounds(grid, next) || !CanEnter(geometry, cell, next, known)) continue;
                int distance = distances[cell] + 1;
                if (distances.TryGetValue(next, out int old) && old <= distance) continue;
                distances[next] = distance;
                incoming[next] = (byte)dir;
                int remain = Estimate(next, finish);
                // Among equally short continuations stay close to the segment
                // between waypoints, regardless of direction enumeration order.
                int deviation = Mathf.Abs((finish.x - start.x) * (next.y - start.y)
                    - (finish.y - start.y) * (next.x - start.x));
                open.Add((distance + remain, remain, deviation, serial++, next.x, next.y));
            }
        }
        return false;
    }

    private static int Estimate(Vector2Int a, Vector2Int b) => Mathf.Max(Mathf.Abs(a.x - b.x), Mathf.Abs(a.y - b.y));
}
