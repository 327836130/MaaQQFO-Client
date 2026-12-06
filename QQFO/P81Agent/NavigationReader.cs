using System.Text.Json;

namespace QQFO.P81;

internal sealed partial class CharacterReader
{
    private sealed record NavigationGrid(long Scene, SceneMap Map, long CheckedAt, byte[] Flags,
        Dictionary<(WorldPoint Start, WorldPoint End), bool?> Paths);
    private NavigationGrid? _navigation;

    private AbilityResult CheckReachable(Character role, long scene, JsonElement query)
    {
        var map = ReadMap(role);
        var source = Position(role.RoleAddress);
        var start = ToCell(source, map);
        var point = Point(query);
        if (point is null) return new(true, "queried", new { world = source, cell = start, resource = map.Resource,
            resourceKey = map.Key, map.Width, map.Height, map.CellWidth, map.CellHeight });
        var space = Text(query, "coordinate_space") ?? "world";
        if (space is not ("world" or "display")) return new(false, "invalid_coordinate_space");
        var target = space == "display" ? new WorldPoint(checked(point.X * 40 + 20), checked(point.Y * 40 + 20)) : point;
        var end = ToCell(target, map);
        var now = Environment.TickCount64;
        var cacheHit = _navigation is { } cached && cached.Scene == scene && cached.Map == map && now - cached.CheckedAt <= 1000;
        if (!cacheHit)
        {
            var flags = ReadRange(map.Flags, checked((int)(map.Width * map.Height)));
            if (ReadMap(role) != map) return new(false, "scene_changed");
            var previous = _navigation;
            var paths = previous is not null && previous.Scene == scene && previous.Map == map &&
                flags.AsSpan().SequenceEqual(previous.Flags) ? previous.Paths : [];
            _navigation = new(scene, map, now, flags, paths);
        }
        var grid = _navigation!;
        var pathCacheHit = grid.Paths.TryGetValue((start, end), out var reached);
        if (!pathCacheHit)
        {
            reached = Search(grid.Flags, (int)map.Width, (int)map.Height, start, end);
            if (grid.Paths.Count >= 128) grid.Paths.Clear();
            grid.Paths[(start, end)] = reached;
        }
        return new(reached == true, reached is null ? "navigation_budget_exhausted" : reached.Value ? "grid_reachable" : "grid_unreachable",
            new { start, end, resource = map.Resource, resourceKey = map.Key, model = "client_grid_a0", cacheHit, pathCacheHit });
    }

    private static WorldPoint ToCell(WorldPoint point, SceneMap map) => new(Floor(point.X, map.CellWidth), Floor(point.Y, map.CellHeight));

    internal static bool? Search(byte[] flags, int width, int height, WorldPoint from, WorldPoint to)
    {
        bool Open(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && (flags[y * width + x] & 0xa0) == 0;
        if (!Open(from.X, from.Y) || !Open(to.X, to.Y)) return false;
        int Estimate(int x, int y)
        {
            var dx = Math.Abs(x - to.X); var dy = Math.Abs(y - to.Y);
            return 10 * Math.Max(dx, dy) + 4 * Math.Min(dx, dy);
        }
        var start = from.Y * width + from.X;
        var goal = to.Y * width + to.X;
        var queue = new PriorityQueue<(int Cell, int Cost), int>();
        var costs = new Dictionary<int, int> { [start] = 0 };
        queue.Enqueue((start, 0), Estimate(from.X, from.Y));
        while (queue.TryDequeue(out var here, out _))
        {
            if (here.Cell == goal) return true;
            if (here.Cost != costs[here.Cell]) continue;
            if (costs.Count > 250000) return null;
            var x = here.Cell % width; var y = here.Cell / width;
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = x + dx; var ny = y + dy;
                    var diagonal = dx != 0 && dy != 0;
                    if ((dx == 0 && dy == 0) || !Open(nx, ny) || (diagonal && (!Open(nx, y) || !Open(x, ny)))) continue;
                    var next = ny * width + nx;
                    var cost = here.Cost + (diagonal ? 14 : 10);
                    if (costs.TryGetValue(next, out var old) && old <= cost) continue;
                    costs[next] = cost;
                    queue.Enqueue((next, cost), cost + Estimate(nx, ny));
                }
        }
        return false;
    }

    // A8 V3: same A* model as Search, but returns the reconstructed cell path.
    // Pure computation over a caller-supplied flags snapshot; no memory reads here.
    // null = node budget exhausted, false = unreachable, true = path found.
    internal static bool? TryFindPath(byte[] flags, int width, int height, WorldPoint from, WorldPoint to,
        int budget, out List<WorldPoint> path)
    {
        path = [];
        bool Open(int x, int y) => x >= 0 && y >= 0 && x < width && y < height && (flags[y * width + x] & 0xa0) == 0;
        if (!Open(from.X, from.Y) || !Open(to.X, to.Y)) return false;
        int Estimate(int x, int y)
        {
            var dx = Math.Abs(x - to.X); var dy = Math.Abs(y - to.Y);
            return 10 * Math.Max(dx, dy) + 4 * Math.Min(dx, dy);
        }
        var start = from.Y * width + from.X;
        var goal = to.Y * width + to.X;
        var queue = new PriorityQueue<(int Cell, int Cost), int>();
        var costs = new Dictionary<int, int> { [start] = 0 };
        var parents = new Dictionary<int, int> { [start] = start };
        queue.Enqueue((start, 0), Estimate(from.X, from.Y));
        while (queue.TryDequeue(out var here, out _))
        {
            if (here.Cell == goal)
            {
                for (var cell = goal; ; cell = parents[cell])
                {
                    path.Add(new WorldPoint(cell % width, cell / width));
                    if (cell == start) break;
                }
                path.Reverse();
                return true;
            }
            if (here.Cost != costs[here.Cell]) continue;
            if (costs.Count > budget) return null;
            var x = here.Cell % width; var y = here.Cell / width;
            for (var dy = -1; dy <= 1; dy++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    var nx = x + dx; var ny = y + dy;
                    var diagonal = dx != 0 && dy != 0;
                    if ((dx == 0 && dy == 0) || !Open(nx, ny) || (diagonal && (!Open(nx, y) || !Open(x, ny)))) continue;
                    var next = ny * width + nx;
                    var cost = here.Cost + (diagonal ? 14 : 10);
                    if (costs.TryGetValue(next, out var old) && old <= cost) continue;
                    costs[next] = cost;
                    parents[next] = here.Cell;
                    queue.Enqueue((next, cost), cost + Estimate(nx, ny));
                }
        }
        return false;
    }

    // Local, bounded connectivity check between two cut points (V2 §4 lightweight check).
    internal static bool? LocallyConnected(byte[] flags, int width, int height, WorldPoint from, WorldPoint to, int budget = 4096) =>
        TryFindPath(flags, width, height, from, to, budget, out _);
}
