using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace QQFO.P81;

// A8 V3 planning layer. Pure computation: reads navigation/*.json, computes the
// bounded node chain and returns a Pipeline override JSON. It never posts a move,
// never polls a position and never waits. Execution and every judgement stay in
// Maa nodes that reuse the existing custom recognitions/actions.
internal sealed record NavigationPoint(int X, int Y);

internal sealed record NavigationSettings(
    int StepDistance, int Tolerance, long StepTimeoutMs, long MapTransitionTimeoutMs,
    int[] RetryDistances, int MaxWaypoints, int MaxNodes, int PathBudget);

internal sealed record NavigationMapDef(
    string Key, string? ResourceKey, string? FlagsHash, string? Name, NavigationPoint? StartPoint);

// EntryPoint is intentionally absent: the landing spot is not fixed. The second
// planning action senses the bound character after the map switch and uses that
// live position as the geometric start of the final leg.
internal sealed record NavigationMapEdge(
    string FromMap, string ToMap, string? ResourceKey, string? FlagsHash,
    NavigationPoint ExitPoint, long TransitionTimeoutMs);

internal sealed record NavigationWaypoint(int X, int Y, long HoldMs, string? Tag);

internal sealed record NavigationRoute(
    string Id, string MapKey, string ResourceKey, string? FlagsHash,
    bool Loop, int MaxCycles, bool ReturnToStart,
    long TimeoutMs, long CycleTimeoutMs, long StepTimeoutMs,
    int StepDistance, int Tolerance, List<NavigationWaypoint> Waypoints);

internal sealed record NavigationConfig(
    int Version, Dictionary<string, NavigationMapDef> Maps,
    List<NavigationMapEdge> Edges, List<NavigationRoute> Routes, NavigationSettings Settings)
{
    internal static bool TryLoad(string? directory, out NavigationConfig? config, out string status)
    {
        config = null;
        status = "navigation_invalid_parameter";
        var root = ResolveDirectory(directory);
        if (root is null) { status = "navigation_config_missing"; return false; }
        try
        {
            using var maps = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "maps.json")));
            using var routes = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "routes.json")));
            var m = maps.RootElement;
            var r = routes.RootElement;
            if (m.ValueKind != JsonValueKind.Object || r.ValueKind != JsonValueKind.Object) return false;
            var version = Int(m, "version");
            if (version < 1) return false;

            var settingsElement = m.GetProperty("settings");
            var settings = new NavigationSettings(
                Int(settingsElement, "step_distance", 1000),
                Int(settingsElement, "tolerance", 100),
                Long(settingsElement, "step_timeout_ms", 12000),
                Long(settingsElement, "map_transition_timeout_ms", 15000),
                Ints(settingsElement, "retry_distances", [1000, 500, 250]),
                Int(settingsElement, "max_waypoints", 64),
                Int(settingsElement, "max_nodes", 900),
                Int(settingsElement, "path_budget", 250000));
            if (settings.StepDistance <= 0 || settings.Tolerance <= 0 || settings.StepTimeoutMs <= 0 ||
                settings.MapTransitionTimeoutMs <= 0 || settings.RetryDistances.Length == 0 ||
                settings.RetryDistances.Any(x => x <= 0) || settings.RetryDistances[0] != settings.StepDistance ||
                settings.MaxWaypoints <= 0 || settings.MaxNodes <= 0 || settings.PathBudget <= 0) return false;

            var mapDefs = new Dictionary<string, NavigationMapDef>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in m.GetProperty("maps").EnumerateObject())
            {
                var value = item.Value;
                var key = item.Name;
                if (string.IsNullOrWhiteSpace(key) || value.ValueKind != JsonValueKind.Object) return false;
                NavigationPoint? start = null;
                if (value.TryGetProperty("start_point", out var sp) && sp.ValueKind == JsonValueKind.Object)
                    start = Point(sp);
                mapDefs[key] = new(key, Str(value, "resource_key"), Str(value, "flags_hash"),
                    Str(value, "name"), start);
            }
            if (mapDefs.Count == 0) return false;

            var edges = new List<NavigationMapEdge>();
            foreach (var value in m.GetProperty("edges").EnumerateArray())
            {
                var edge = new NavigationMapEdge(
                    Str(value, "from_map") ?? throw new FormatException("from_map"),
                    Str(value, "to_map") ?? throw new FormatException("to_map"),
                    Str(value, "resource_key"), Str(value, "flags_hash"),
                    Point(value.GetProperty("exit_point")),
                    Long(value, "transition_timeout_ms", settings.MapTransitionTimeoutMs));
                if (!mapDefs.ContainsKey(edge.FromMap) || !mapDefs.ContainsKey(edge.ToMap) ||
                    edge.TransitionTimeoutMs <= 0) return false;
                edges.Add(edge);
            }

            var routeDefs = new List<NavigationRoute>();
            foreach (var value in r.GetProperty("routes").EnumerateArray())
            {
                var map = value.GetProperty("map");
                var waypoints = new List<NavigationWaypoint>();
                foreach (var wp in value.GetProperty("waypoints").EnumerateArray())
                    waypoints.Add(new(Int(wp, "x"), Int(wp, "y"), Long(wp, "hold_ms", 0), Str(wp, "tag")));
                var route = new NavigationRoute(
                    Str(value, "id") ?? throw new FormatException("id"),
                    Str(map, "map_key") ?? throw new FormatException("map_key"),
                    Str(map, "resource_key") ?? throw new FormatException("resource_key"),
                    Str(map, "flags_hash"), Bool(value, "loop"), Int(value, "max_cycles", 1),
                    Bool(value, "return_to_start"), Long(value, "timeout_ms", 900000),
                    Long(value, "cycle_timeout_ms", 180000), Long(value, "step_timeout_ms", settings.StepTimeoutMs),
                    Int(value, "step_distance", settings.StepDistance), Int(value, "tolerance", settings.Tolerance),
                    waypoints);
                if (string.IsNullOrWhiteSpace(route.Id) || waypoints.Count == 0 || route.MaxCycles < 1 ||
                    !route.Loop && route.MaxCycles != 1 || route.MaxCycles > 64 ||
                    route.TimeoutMs <= 0 || route.CycleTimeoutMs <= 0 || route.StepTimeoutMs <= 0 ||
                    route.StepDistance <= 0 || route.Tolerance <= 0 ||
                    !mapDefs.ContainsKey(route.MapKey)) return false;
                routeDefs.Add(route);
            }
            if (routeDefs.Select(x => x.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != routeDefs.Count)
                return false;

            config = new(version, mapDefs, edges, routeDefs, settings);
            status = "navigation_config_valid";
            return true;
        }
        catch (Exception error) when (error is IOException or JsonException or FormatException or
            InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            return false;
        }
    }

    internal static string? ResolveDirectory(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(Path.Combine(configured, "maps.json")) &&
                   File.Exists(Path.Combine(configured, "routes.json")) ? configured : null;
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "..", "p81-resource", "navigation"),
            Path.Combine(AppContext.BaseDirectory, "navigation"),
            Path.Combine(Environment.CurrentDirectory, "p81-resource", "navigation"),
            Path.Combine(Environment.CurrentDirectory, "navigation"),
        ];
        return candidates.FirstOrDefault(d => File.Exists(Path.Combine(d, "maps.json")) &&
                                              File.Exists(Path.Combine(d, "routes.json")));
    }

    private static JsonElement Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value : default;

    private static int Int(JsonElement root, string name, int fallback = int.MinValue)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined && fallback != int.MinValue) return fallback;
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var number)) return number;
        if (field.ValueKind == JsonValueKind.String &&
            int.TryParse(field.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        throw new FormatException(name);
    }

    private static long Long(JsonElement root, string name, long fallback)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return fallback;
        // hold_ms may legitimately be 0; callers enforce > 0 on timeouts and distances.
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var number) && number >= 0) return number;
        if (field.ValueKind == JsonValueKind.String &&
            long.TryParse(field.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) && number >= 0)
            return number;
        throw new FormatException(name);
    }

    private static int[] Ints(JsonElement root, string name, int[] fallback)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return fallback;
        if (field.ValueKind != JsonValueKind.Array) throw new FormatException(name);
        var values = field.EnumerateArray().Select(x =>
            x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var v) ? v : throw new FormatException(name)).ToArray();
        return values.Length == 0 ? throw new FormatException(name) : values;
    }

    private static string? Str(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind != JsonValueKind.String) throw new FormatException(name);
        var text = field.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static bool Bool(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind is JsonValueKind.True or JsonValueKind.False) return field.GetBoolean();
        if (field.ValueKind == JsonValueKind.String && bool.TryParse(field.GetString(), out var value)) return value;
        if (field.ValueKind == JsonValueKind.Undefined) return false;
        throw new FormatException(name);
    }

    private static NavigationPoint Point(JsonElement value) =>
        new(Int(value, "x"), Int(value, "y"));
}

internal sealed record NavigationPlanRequest(
    string? RouteId, int? TargetX, int? TargetY, string? MapKey,
    int? FromX, int? FromY, string? FromMap, string? NavigationDir, bool Replan)
{
    internal static bool TryParse(string? parameter, out NavigationPlanRequest? request, out string status)
    {
        request = null;
        status = "navigation_invalid_parameter";
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(parameter) ? "{}" : parameter);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var routeId = Text(root, "route_id");
            var x = OptionalInt(root, "x");
            var y = OptionalInt(root, "y");
            if (routeId is not null && (x is not null || y is not null)) return false;
            if (routeId is null && (x is null || y is null)) return false;
            var replan = root.TryGetProperty("replan", out var flag) && flag.ValueKind == JsonValueKind.True;
            if (replan && (routeId is not null || x is null || y is null)) return false;
            var fromX = OptionalInt(root, "from_x");
            var fromY = OptionalInt(root, "from_y");
            if ((fromX is null) != (fromY is null)) return false;
            request = new(routeId, x, y, Text(root, "map_key"), fromX, fromY,
                Text(root, "from_map"), Text(root, "navigation_dir"), replan);
            status = "navigation_request_valid";
            return true;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    private static int? OptionalInt(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var number)) return number;
        if (field.ValueKind == JsonValueKind.String)
        {
            var text = field.GetString();
            if (string.IsNullOrWhiteSpace(text)) return null;   // GUI option defaults to a single space
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        }
        throw new FormatException(name);
    }

    private static string? Text(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind != JsonValueKind.String) throw new FormatException(name);
        var text = field.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static JsonElement Field(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out var value) &&
        value.ValueKind != JsonValueKind.Null ? value : default;
}

internal sealed record NavigationPlan(string Entry, string PipelineJson, JsonObject Summary);

internal sealed class NavigationPlanException(string status) : Exception(status)
{
    internal string Status { get; } = status;
}

internal static class NavigationPipeline
{
    private const string EndNode = "Nav_End";

    // Geometric cut points: never an unbounded loop, always includes the final target.
    internal static List<NavigationPoint> Split(NavigationPoint from, NavigationPoint to, int stepDistance, int maxWaypoints)
    {
        if (stepDistance <= 0 || maxWaypoints <= 0) throw new NavigationPlanException("navigation_invalid_parameter");
        double dx = to.X - from.X, dy = to.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        var steps = (int)Math.Ceiling(length / stepDistance);
        if (steps < 1) steps = 1;
        if (steps > maxWaypoints) throw new NavigationPlanException("navigation_plan_too_large");
        var points = new List<NavigationPoint>(steps);
        for (var i = 1; i <= steps; i++)
        {
            var ratio = (double)i / steps;
            points.Add(new NavigationPoint((int)Math.Round(from.X + dx * ratio), (int)Math.Round(from.Y + dy * ratio)));
        }
        points[^1] = to;
        return points;
    }

    // Smaller retry targets stay on the same segment, closer to the segment start.
    internal static NavigationPoint RetryTarget(NavigationPoint from, NavigationPoint cut, int distance, int stepDistance)
    {
        double dx = cut.X - from.X, dy = cut.Y - from.Y;
        var length = Math.Sqrt(dx * dx + dy * dy);
        var ratio = length <= 0 ? 1 : Math.Clamp((double)distance / Math.Max(length, 1), 0.05, 1);
        return new((int)Math.Round(from.X + dx * ratio), (int)Math.Round(from.Y + dy * ratio));
    }

    // BFS over explicitly configured directed edges. No automatic exit discovery.
    internal static List<NavigationMapEdge>? FindMapPath(NavigationConfig config, string from, string to)
    {
        if (from.Equals(to, StringComparison.OrdinalIgnoreCase)) return [];
        var queue = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { from };
        var parents = new Dictionary<string, (string Previous, NavigationMapEdge Edge)>(StringComparer.OrdinalIgnoreCase);
        queue.Enqueue(from);
        while (queue.Count > 0)
        {
            var here = queue.Dequeue();
            foreach (var edge in config.Edges.Where(e => e.FromMap.Equals(here, StringComparison.OrdinalIgnoreCase)))
            {
                if (!visited.Add(edge.ToMap)) continue;
                parents[edge.ToMap] = (here, edge);
                if (edge.ToMap.Equals(to, StringComparison.OrdinalIgnoreCase))
                {
                    var path = new List<NavigationMapEdge>();
                    for (var cursor = to; !cursor.Equals(from, StringComparison.OrdinalIgnoreCase);)
                    {
                        var (previous, step) = parents[cursor];
                        path.Add(step);
                        cursor = previous;
                    }
                    path.Reverse();
                    return path;
                }
                queue.Enqueue(edge.ToMap);
            }
        }
        return null;
    }

    internal static NavigationPlan Build(NavigationConfig config, NavigationPlanRequest request,
        NavigationPoint start, string currentMapKey)
    {
        var nodes = new JsonObject();
        var builder = new Builder(nodes, config.Settings, config.Maps, request);
        var legs = new List<Leg>();
        var summary = new JsonObject { ["route_id"] = request.RouteId, ["from"] = $"{start.X},{start.Y}" };

        if (request.RouteId is { } routeId)
        {
            var route = config.Routes.FirstOrDefault(x => x.Id.Equals(routeId, StringComparison.OrdinalIgnoreCase))
                ?? throw new NavigationPlanException("navigation_route_not_found");
            if (!route.MapKey.Equals(currentMapKey, StringComparison.OrdinalIgnoreCase))
                throw new NavigationPlanException("navigation_route_map_mismatch");
            if (request.MapKey is { } requestedMap && !requestedMap.Equals(currentMapKey, StringComparison.OrdinalIgnoreCase))
                throw new NavigationPlanException("navigation_route_map_mismatch");
            var cursor = start;
            var cycles = route.Loop ? route.MaxCycles : 1;
            for (var cycle = 1; cycle <= cycles; cycle++)
                foreach (var wp in route.Waypoints)
                {
                    AddSegment(legs, config, cursor, new(wp.X, wp.Y), route.MapKey,
                        route.StepDistance, route.Tolerance, route.StepTimeoutMs, config.Settings.RetryDistances, cycle, wp.Tag);
                    cursor = new(wp.X, wp.Y);
                }
            if (route.Loop && route.ReturnToStart && route.Waypoints.Count > 0)
            {
                var first = route.Waypoints[0];
                AddSegment(legs, config, cursor, new(first.X, first.Y), route.MapKey,
                    route.StepDistance, route.Tolerance, route.StepTimeoutMs, config.Settings.RetryDistances, cycles, "return_to_start");
            }
            summary["mode"] = "route";
            summary["cycles"] = cycles;
            summary["waypoints"] = route.Waypoints.Count;
        }
        else
        {
            var targetMap = request.MapKey ?? currentMapKey;
            if (!config.Maps.ContainsKey(targetMap)) throw new NavigationPlanException("navigation_map_not_found");
            if (request.Replan)
            {
                // Runtime second planning: already on the target map, `start` is the
                // live sensed position. The final leg is split from the real landing,
                // never from a configured (and non-existent) fixed entry point.
                if (!targetMap.Equals(currentMapKey, StringComparison.OrdinalIgnoreCase))
                    throw new NavigationPlanException("navigation_map_mismatch");
                AddSegment(legs, config, start, new(request.TargetX!.Value, request.TargetY!.Value), targetMap,
                    config.Settings.StepDistance, config.Settings.Tolerance, config.Settings.StepTimeoutMs,
                    config.Settings.RetryDistances, 1, "goal");
                summary["mode"] = "replan";
                summary["target_map"] = targetMap;
            }
            else
            {
                var hops = FindMapPath(config, currentMapKey, targetMap)
                    ?? throw new NavigationPlanException("navigation_route_unreachable");
                if (hops.Count == 0)
                {
                    // Same-map target: the whole leg can be planned statically.
                    AddSegment(legs, config, start, new(request.TargetX!.Value, request.TargetY!.Value), targetMap,
                        config.Settings.StepDistance, config.Settings.Tolerance, config.Settings.StepTimeoutMs,
                        config.Settings.RetryDistances, 1, "goal");
                    summary["mode"] = "target_same_map";
                    summary["target_map"] = targetMap;
                }
                else
                {
                    // Every hop needs a runtime replan because the landing is not fixed.
                    // This build supports exactly one hop; multi-hop requires per-hop
                    // replan payloads and is refused instead of guessing a landing.
                    if (hops.Count > 1) throw new NavigationPlanException("navigation_multi_hop_unsupported");
                    var hopIndex = 0;
                    foreach (var hop in hops)
                    {
                        hopIndex++;
                        AddSegment(legs, config, start, hop.ExitPoint, hop.FromMap,
                            config.Settings.StepDistance, config.Settings.Tolerance, config.Settings.StepTimeoutMs,
                            config.Settings.RetryDistances, hopIndex, "exit");
                        legs.Add(Leg.Transition(hop, hopIndex));
                    }
                    summary["mode"] = "target";
                    summary["hops"] = hops.Count;
                    summary["target_map"] = targetMap;
                    summary["replan_pending"] = true;
                }
            }
        }

        if (legs.Count == 0) throw new NavigationPlanException("navigation_invalid_parameter");
        var entry = builder.Emit(legs, summary);
        return new(entry, nodes.ToJsonString(), summary);
    }

    private static void AddSegment(List<Leg> legs, NavigationConfig config, NavigationPoint from, NavigationPoint to,
        string mapKey, int stepDistance, int tolerance, long timeout, int[] retries, int group, string? tag)
    {
        var cuts = Split(from, to, stepDistance, config.Settings.MaxWaypoints);
        var cursor = from;
        foreach (var cut in cuts)
        {
            legs.Add(Leg.Waypoint(cursor, cut, mapKey, tolerance, timeout, retries, group, tag));
            cursor = cut;
        }
    }

    private sealed class Builder(JsonObject nodes, NavigationSettings settings,
        Dictionary<string, NavigationMapDef> maps, NavigationPlanRequest request)
    {
        private int _count;
        private readonly HashSet<string> _names = new(StringComparer.Ordinal);

        private void Add(string name, JsonObject node)
        {
            if (!_names.Add(name) || _count >= settings.MaxNodes)
                throw new NavigationPlanException("navigation_plan_too_large");
            _count++;
            nodes[name] = node;
        }

        private static JsonObject Params(params (string Key, object? Value)[] pairs)
        {
            var result = new JsonObject();
            foreach (var (key, value) in pairs)
                result[key] = value switch
                {
                    null => null,
                    int number => JsonValue.Create(number),
                    long number => JsonValue.Create(number),
                    bool flag => JsonValue.Create(flag),
                    string text => JsonValue.Create(text),
                    _ => JsonValue.Create(value.ToString())
                };
            return result;
        }

        private static JsonObject Node(string? recognition, string? customRecognition, JsonObject? recognitionParam,
            string? action, string? customAction, JsonObject? actionParam, JsonArray? next, long? timeout = null,
            int? postDelay = null, int rateLimit = 1)
        {
            var node = new JsonObject { ["pre_delay"] = 0, ["post_delay"] = postDelay ?? 0, ["rate_limit"] = rateLimit };
            if (recognition is not null) node["recognition"] = recognition;
            if (customRecognition is not null) node["custom_recognition"] = customRecognition;
            if (recognitionParam is not null) node["custom_recognition_param"] = recognitionParam;
            if (action is not null) node["action"] = action;
            if (customAction is not null) node["custom_action"] = customAction;
            if (actionParam is not null) node["custom_action_param"] = actionParam;
            if (next is not null) node["next"] = next;
            if (timeout is not null) node["timeout"] = timeout;
            return node;
        }

        private static JsonObject R06(NavigationPoint point, int tolerance, long timeout) =>
            Node("Custom", "QQFO_CheckPosition",
                Params(("coordinate_space", "world"), ("x", point.X), ("y", point.Y), ("tolerance", tolerance)),
                null, null, null, null, timeout, null, 100);

        // QQFO_CheckMap accepts both `resource_key` and `map_name`. A map with a
        // verified resource key uses it; unconfigured maps are judged by their name,
        // which CheckMap reports from the live client (P7.8: qw0007 / 龙城).
        private JsonObject R05(string mapKey, long timeout)
        {
            var def = maps.TryGetValue(mapKey, out var found) ? found : null;
            var query = def?.ResourceKey is { } key && key.Length > 0
                ? Params(("resource_key", key))
                : Params(("map_name", def?.Name ?? mapKey));
            return Node("Custom", "QQFO_CheckMap", query, null, null, null, null, timeout, null, 100);
        }

        // Runtime second planning. Its action senses the live landing position, builds
        // the final leg and calls OverridePipeline + OverrideNext on this very node.
        private JsonObject Replan()
        {
            var next = new JsonArray();
            next.Add(JsonValue.Create("Nav_Fail_map_mismatch"));
            return Node(null, null, null, "Custom", "QQFO_NavigatePlan",
                Params(("replan", true), ("x", request.TargetX), ("y", request.TargetY),
                    ("map_key", request.MapKey), ("from_x", request.FromX), ("from_y", request.FromY),
                    ("from_map", request.FromMap), ("navigation_dir", request.NavigationDir)), next);
        }

        private static JsonObject R15(NavigationPoint target) =>
            Node("Custom", "QQFO_CheckReachable",
                Params(("coordinate_space", "world"), ("x", target.X), ("y", target.Y)), null, null, null, null, 1000, null, 100);

        private static JsonObject A04(NavigationPoint target) =>
            Node(null, null, null, "Custom", "QQFO_MoveTo",
                Params(("x", target.X), ("y", target.Y)), null);

        private JsonObject FailTerminal(string reason)
        {
            // A recognition that can never match: reuses QQFO_CheckPosition, keeps the
            // task failed without inventing a new custom ability. Node name carries the reason.
            var name = "Nav_Fail_" + reason;
            if (!_names.Contains(name))
                Add(name, Node("Custom", "QQFO_CheckPosition",
                    Params(("coordinate_space", "world"), ("x", -1000000), ("y", -1000000), ("tolerance", 0)),
                    null, null, null, null, 1, null, 100));
            return nodes[name]!.AsObject();
        }

        internal string Emit(List<Leg> legs, JsonObject summary)
        {
            Add(EndNode, Node(null, null, null, "DoNothing", null, null, null));
            // Failure terminals are referenced by name; materialise the ones used below.
            foreach (var reason in new[] { "stalled", "map_transition_timeout", "entry_mismatch", "map_mismatch", "unreachable" })
                FailTerminal(reason);

            // Names are predictable, so `next` can point forward without a second pass.
            // R15 is attached once per map group / cycle, at that group's first leg (V2 §4, V3 §4.1).
            var groupFirst = new bool[legs.Count];
            for (var i = 0; i < legs.Count; i++)
                groupFirst[i] = i == 0 || legs[i].Group != legs[i - 1].Group || legs[i].Kind != legs[i - 1].Kind;
            string FirstName(int index) => legs[index].Kind == LegKind.Transition
                ? $"Nav_L{index:000}_WaitMap"
                : groupFirst[index] ? $"Nav_L{index:000}_Reach" : $"Nav_L{index:000}_Map";
            var firstLegNames = new string[legs.Count];
            for (var i = 0; i < legs.Count; i++) firstLegNames[i] = FirstName(i);
            string NextLeg(int index) => index + 1 < legs.Count ? firstLegNames[index + 1] : EndNode;

            // A waypoint group belongs to one hop; its map-switch probe must point at
            // that hop's replan node. Groups are hop indices (see Build).
            var probeByGroup = new Dictionary<int, string>();
            for (var i = 0; i < legs.Count; i++)
                if (legs[i].Kind == LegKind.Transition)
                    probeByGroup[legs[i].Group] = $"Nav_L{i:000}_SwitchProbe";

            for (var i = 0; i < legs.Count; i++)
            {
                var leg = legs[i];
                var prefix = $"Nav_L{i:000}";
                if (leg.Kind == LegKind.Transition)
                {
                    // The map switch IS the success criterion for the exit segment. No
                    // fixed landing point is configured: the replan action senses the
                    // live character position after the switch and builds the final leg.
                    var hop = leg.Edge!;
                    Add($"{prefix}_SwitchProbe", R05(hop.ToMap, 600));
                    Add($"{prefix}_WaitMap", R05(hop.ToMap, hop.TransitionTimeoutMs));
                    Add($"{prefix}_Replan", Replan());
                    Chain($"{prefix}_SwitchProbe", [$"{prefix}_Replan"]);
                    Chain($"{prefix}_WaitMap", [$"{prefix}_Replan", "Nav_Fail_map_transition_timeout"]);
                    continue;
                }

                if (groupFirst[i])
                {
                    Add($"{prefix}_Reach", R15(leg.Cut));
                    Chain($"{prefix}_Reach", [$"{prefix}_Map", "Nav_Fail_unreachable"]);
                }
                Add($"{prefix}_Map", R05(leg.MapKey, settings.StepTimeoutMs));
                Chain($"{prefix}_Map", [$"{prefix}_S{settings.RetryDistances[0]}", "Nav_Fail_map_mismatch"]);

                var distances = settings.RetryDistances;
                for (var d = 0; d < distances.Length; d++)
                {
                    var distance = distances[d];
                    var target = RetryTarget(leg.From, leg.Cut, distance, settings.StepDistance);
                    var submit = $"{prefix}_S{distance}";
                    var wait = $"{prefix}_W{distance}";
                    var fallback = d + 1 < distances.Length ? $"{prefix}_S{distances[d + 1]}" : "Nav_Fail_stalled";
                    Add(submit, A04(target));
                    Add(wait, R06(target, leg.Tolerance, leg.Timeout));
                    if (d == 0)
                    {
                        // R08 two-sample motion observation, reused from p81.json:21-23.
                        Add($"{prefix}_M1", Node("Custom", "QQFO_CheckMoving", new JsonObject(),
                            null, null, null, null, null, 90, 100));
                        Add($"{prefix}_M2", Node("Custom", "QQFO_CheckMoving", Params(("moving", true)),
                            null, null, null, null, 1500, null, 100));
                        Chain(submit, [$"{prefix}_M1", fallback]);
                        Chain($"{prefix}_M1", [$"{prefix}_M2", fallback]);
                        Chain($"{prefix}_M2", [wait, fallback]);
                    }
                    else
                    {
                        Chain(submit, [wait, fallback]);
                    }
                    // If the client switched maps on the way (before R06 reached the
                    // exact cut point), the short R05 probe wins and hands control to
                    // the replan node instead of retrying a stale exit coordinate.
                    var candidates = probeByGroup.TryGetValue(leg.Group, out var probe)
                        ? new[] { probe, NextLeg(i), fallback }
                        : new[] { NextLeg(i), fallback };
                    Chain(wait, candidates);
                }
            }
            summary["nodes"] = _count;
            summary["legs"] = legs.Count;
            summary["entry"] = FirstName(0);
            return FirstName(0);
        }

        private void Chain(string name, string[] candidates)
        {
            var node = nodes[name]?.AsObject() ?? throw new NavigationPlanException("navigation_plan_invalid");
            var array = new JsonArray();
            foreach (var candidate in candidates) array.Add(candidate);
            node["next"] = array;
        }
    }
}

internal enum LegKind { Waypoint, Transition }

internal sealed record Leg(
    LegKind Kind, NavigationPoint From, NavigationPoint Cut, string MapKey,
    int Tolerance, long Timeout, int[] Retries, int Group, string? Tag, NavigationMapEdge? Edge)
{
    internal static Leg Waypoint(NavigationPoint from, NavigationPoint cut, string mapKey,
        int tolerance, long timeout, int[] retries, int group, string? tag) =>
        new(LegKind.Waypoint, from, cut, mapKey, tolerance, timeout, retries, group, tag, null);

    internal static Leg Transition(NavigationMapEdge edge, int group) =>
        new(LegKind.Transition, edge.ExitPoint, edge.ExitPoint, edge.FromMap, 0, 0, [], group, "transition", edge);
}
