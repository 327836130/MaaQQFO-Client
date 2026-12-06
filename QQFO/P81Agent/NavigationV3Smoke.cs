using System.Text.Json;

namespace QQFO.P81;

// A8 V3 offline assertions: configuration parsing, BFS, geometric cut points,
// bounded retries, chain integrity (referenced nodes / acyclic / injected params),
// route expansion and A* path reconstruction. No Maa runtime, no game process.
internal static class NavigationV3Smoke
{
    private static int _checks;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("NavigationV3Smoke FAIL: " + name);
        _checks++;
        Console.WriteLine("PASS  " + name);
    }

    private const string Maps = """
        {
          "version": 1,
          "settings": {"step_distance":1000,"tolerance":100,"step_timeout_ms":12000,
                       "map_transition_timeout_ms":15000,"retry_distances":[1000,500,250],
                       "max_waypoints":64,"max_nodes":900,"path_budget":250000},
          "maps": {
            "map_a": {"resource_key":"res_a","flags_hash":"h","name":"A","start_point":{"x":0,"y":0}},
            "map_b": {"flags_hash":"h","name":"B"},
            "map_c": {"resource_key":"res_c","flags_hash":"h","name":"C"}
          },
          "edges": [
            {"from_map":"map_a","to_map":"map_b","flags_hash":"h",
             "exit_point":{"x":1000,"y":0},"transition_timeout_ms":5000},
            {"from_map":"map_b","to_map":"map_c","flags_hash":"h",
             "exit_point":{"x":2000,"y":0},"transition_timeout_ms":5000}
          ]
        }
        """;

    private const string Routes = """
        {
          "version": 1,
          "routes": [
            {"id":"patrol","map":{"map_key":"map_a","resource_key":"res_a","flags_hash":"h"},
             "loop":true,"max_cycles":2,"return_to_start":true,"timeout_ms":900000,
             "cycle_timeout_ms":180000,"step_timeout_ms":12000,"step_distance":1000,"tolerance":100,
             "waypoints":[{"x":1500,"y":0,"hold_ms":0,"tag":"gate"},
                          {"x":1500,"y":500,"hold_ms":0,"tag":"corner"}]}
          ]
        }
        """;

    // First live dataset supplied by the project owner (2026-12-06). Kept here as a
    // pure offline assertion so the shipped maps.json shape can never drift silently.
    private const string LiveMaps = """
        {
          "version": 1,
          "settings": {"step_distance":1000,"tolerance":100,"step_timeout_ms":12000,
                       "map_transition_timeout_ms":15000,"retry_distances":[1000,500,250],
                       "max_waypoints":64,"max_nodes":900,"path_budget":250000},
          "maps": {
            "龙城": {"resource_key":"qw0007","name":"龙城"},
            "龙城南郊": {"name":"龙城南郊"}
          },
          "edges": [
            {"from_map":"龙城","to_map":"龙城南郊",
             "exit_point":{"x":5500,"y":7000},"transition_timeout_ms":15000}
          ]
        }
        """;

    private static NavigationConfig WriteConfig(string directory, string maps = Maps, string routes = Routes)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "maps.json"), maps);
        File.WriteAllText(Path.Combine(directory, "routes.json"), routes);
        if (!NavigationConfig.TryLoad(directory, out var config, out var status))
            throw new InvalidOperationException($"NavigationV3Smoke setup failed: {status}");
        return config!;
    }

    internal static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "qqfo-a8-v3-smoke-" + Guid.NewGuid().ToString("N"));
        try
        {
            var config = WriteConfig(root);
            Check(config.Maps.Count == 3 && config.Edges.Count == 2 && config.Routes.Count == 1, "load maps/edges/routes config");
            Check(config.Settings.RetryDistances.SequenceEqual([1000, 500, 250]), "retry distances come from config");
            Check(!NavigationConfig.TryLoad(root + "-missing", out _, out var missing) &&
                  missing == "navigation_config_missing", "missing config directory is rejected");

            // ---- Request parsing -------------------------------------------------
            Check(NavigationPlanRequest.TryParse("""{"x":1500,"y":500}""", out var target, out _) &&
                  target!.TargetX == 1500 && target.TargetY == 500, "parse single target");
            Check(NavigationPlanRequest.TryParse("""{"route_id":"patrol"}""", out var route, out _) &&
                  route!.RouteId == "patrol" && route.TargetX is null, "parse route id");
            Check(!NavigationPlanRequest.TryParse("""{"route_id":"patrol","x":1,"y":2}""", out _, out _),
                  "reject route id together with coordinates");
            Check(!NavigationPlanRequest.TryParse("""{"x":1}""", out _, out _), "reject incomplete target");
            Check(!NavigationPlanRequest.TryParse("""{"from_x":1}""", out _, out _), "reject unpaired start override");
            Check(NavigationPlanRequest.TryParse("""{"x":"1500","y":"500","map_key":" ","from_x":0,"from_y":0,"from_map":"map_a"}""",
                      out var overridden, out _) && overridden!.MapKey is null && overridden.FromX == 0,
                  "parse numeric strings, blank option defaults and start override");

            // ---- Geometric planning ----------------------------------------------
            var cuts = NavigationPipeline.Split(new(0, 0), new(2500, 0), 1000, 64);
            Check(cuts.Count == 3 && cuts[^1] == new NavigationPoint(2500, 0), "1000-unit cut points include final target");
            Check(cuts[0] == new NavigationPoint(833, 0) && cuts[1] == new NavigationPoint(1667, 0),
                  "cut points are evenly spaced on the segment");
            Check(NavigationPipeline.Split(new(0, 0), new(10, 0), 1000, 64).Count == 1, "short segment is one waypoint");
            Check(Throws(() => NavigationPipeline.Split(new(0, 0), new(1000000, 0), 1000, 64)),
                  "overlong segment rejects unbounded waypoint count");
            var half = NavigationPipeline.RetryTarget(new(0, 0), new(1000, 0), 500, 1000);
            var quarter = NavigationPipeline.RetryTarget(new(0, 0), new(1000, 0), 250, 1000);
            Check(half == new NavigationPoint(500, 0) && quarter == new NavigationPoint(250, 0),
                  "500/250 retry targets stay on the same segment");

            // ---- BFS over configured edges ---------------------------------------
            var hops = NavigationPipeline.FindMapPath(config, "map_a", "map_c");
            Check(hops is { Count: 2 } && hops[0].FromMap == "map_a" && hops[1].ToMap == "map_c",
                  "BFS finds the two configured hops");
            Check(NavigationPipeline.FindMapPath(config, "map_a", "map_a") is { Count: 0 }, "same map needs no hop");
            Check(NavigationPipeline.FindMapPath(config, "map_c", "map_a") is null, "no reverse edge -> no fabricated path");

            // ---- A* path reconstruction ------------------------------------------
            var flags = new byte[25];
            var reachable = CharacterReader.TryFindPath(flags, 5, 5, new(0, 0), new(4, 4), 250000, out var cells);
            Check(reachable == true && cells.Count == 5 && cells[0] == new CharacterReader.WorldPoint(0, 0) &&
                  cells[^1] == new CharacterReader.WorldPoint(4, 4),
                  "A* reconstructs a diagonal cell path");
            flags[4 * 5 + 4] = 0x20;
            Check(CharacterReader.TryFindPath(flags, 5, 5, new(0, 0), new(4, 4), 250000, out _) == false,
                  "blocked goal cell is unreachable");
            Check(CharacterReader.TryFindPath(new byte[25], 5, 5, new(0, 0), new(4, 4), 1, out _) is null,
                  "node budget exhaustion is explicit, not a fake failure");
            Check(CharacterReader.LocallyConnected(new byte[25], 5, 5, new(0, 0), new(2, 2), 4096) == true,
                  "bounded local connectivity check");

            // ---- Chain integrity --------------------------------------------------
            var targetRequest = Parse("""{"x":2800,"y":0,"from_x":0,"from_y":0,"from_map":"map_a"}""");
            var plan = NavigationPipeline.Build(config, targetRequest, new(0, 0), "map_a");
            using var document = JsonDocument.Parse(plan.PipelineJson);
            var nodes = document.RootElement;
            Check(nodes.ValueKind == JsonValueKind.Object && nodes.EnumerateObject().Count() <= config.Settings.MaxNodes,
                  "generated chain is bounded by max_nodes");
            Check(nodes.TryGetProperty(plan.Entry, out _), "entry node exists in generated chain");
            Check(nodes.TryGetProperty("Nav_End", out _), "success terminal exists");
            foreach (var reason in new[] { "stalled", "map_transition_timeout", "entry_mismatch", "map_mismatch", "unreachable" })
                Check(nodes.TryGetProperty("Nav_Fail_" + reason, out _), "failure terminal " + reason);

            var referenced = new HashSet<string>(StringComparer.Ordinal);
            var a04 = 0;
            var r06 = 0;
            var allA04Valid = true;
            var allR06Valid = true;
            var allTargetsExist = true;
            foreach (var node in nodes.EnumerateObject())
            {
                var spec = node.Value;
                if (spec.TryGetProperty("custom_action", out var action) && action.GetString() == "QQFO_MoveTo")
                {
                    a04++;
                    var p = spec.GetProperty("custom_action_param");
                    allA04Valid &= p.TryGetProperty("x", out var x) && p.TryGetProperty("y", out var y) &&
                                   x.GetInt32() != -1000000 && y.GetInt32() != -1000000;
                }
                if (spec.TryGetProperty("custom_recognition", out var reco) && reco.GetString() == "QQFO_CheckPosition" &&
                    !node.Name.StartsWith("Nav_Fail_", StringComparison.Ordinal))
                {
                    r06++;
                    var p = spec.GetProperty("custom_recognition_param");
                    allR06Valid &= p.TryGetProperty("x", out var x) && p.TryGetProperty("y", out var y) &&
                                   p.GetProperty("coordinate_space").GetString() == "world" &&
                                   p.GetProperty("tolerance").GetInt32() == 100 &&
                                   x.GetInt32() != -1000000 && y.GetInt32() != -1000000;
                }
                if (!spec.TryGetProperty("next", out var next)) continue;
                foreach (var candidate in next.EnumerateArray())
                {
                    var name = candidate.GetString()!;
                    referenced.Add(name);
                    allTargetsExist &= nodes.TryGetProperty(name, out _);
                }
            }
            Check(a04 > 0 && r06 > 0, "chain reuses A04 and R06 custom nodes");
            Check(allA04Valid, "every A04 node carries explicit x/y");
            Check(allR06Valid, "every R06 node has explicit world x/y and tolerance 100 (no fake arrival)");
            Check(allTargetsExist, "every next target exists in the generated chain");
            Check(referenced.Contains("Nav_End"), "chain reaches the success terminal");
            Check(Acyclic(nodes, plan.Entry), "generated chain is acyclic");

            // ---- Cross-map (one hop + runtime replan) and loop expansion ----------
            Check(config.Edges.Count == 2 && config.Edges.All(e => e.ExitPoint.X > 0),
                  "edges load with exit_point only, no fixed entry_point");
            var cross = NavigationPipeline.Build(config, Parse("""{"x":300,"y":300,"map_key":"map_b","from_x":0,"from_y":0,"from_map":"map_a"}"""),
                new(0, 0), "map_a");
            using var crossDoc = JsonDocument.Parse(cross.PipelineJson);
            Check(cross.Summary["hops"]?.GetValue<int>() == 1, "cross-map plan records one hop");
            Check(cross.Summary["replan_pending"]?.GetValue<bool>() == true,
                  "cross-map plan defers the final leg to a runtime replan");
            Check(crossDoc.RootElement.EnumerateObject().Any(x => x.Name.EndsWith("_SwitchProbe", StringComparison.Ordinal)),
                  "exit waypoints carry a short map-switch probe");
            Check(crossDoc.RootElement.EnumerateObject().Any(x => x.Name.EndsWith("_WaitMap", StringComparison.Ordinal)),
                  "cross-map chain contains R05 map-transition waits");
            Check(crossDoc.RootElement.EnumerateObject().Any(x => x.Name.EndsWith("_Replan", StringComparison.Ordinal)),
                  "cross-map chain ends at a runtime replan action");
            var replanNode = crossDoc.RootElement.EnumerateObject()
                .First(x => x.Name.EndsWith("_Replan", StringComparison.Ordinal)).Value;
            var replanParam = replanNode.GetProperty("custom_action_param");
            Check(replanNode.GetProperty("custom_action").GetString() == "QQFO_NavigatePlan" &&
                  replanParam.GetProperty("replan").GetBoolean() &&
                  replanParam.GetProperty("map_key").GetString() == "map_b" &&
                  replanParam.GetProperty("x").GetInt32() == 300,
                  "replan node carries goal x/y, map_key and the replan flag");
            Check(crossDoc.RootElement.EnumerateObject().Any(x =>
                      x.Value.TryGetProperty("custom_recognition_param", out var p) &&
                      p.TryGetProperty("map_name", out var name) && name.GetString() == "B"),
                  "maps without resource_key are judged by live map name via R05");
            Check(Acyclic(crossDoc.RootElement, cross.Entry), "cross-map chain is acyclic");
            Check(StatusOf(() => NavigationPipeline.Build(config,
                      Parse("""{"x":300,"y":300,"map_key":"map_c","from_x":0,"from_y":0,"from_map":"map_a"}"""),
                      new(0, 0), "map_a")) == "navigation_multi_hop_unsupported",
                  "multi-hop is refused instead of guessing a landing");

            // Runtime second planning: the start is the sensed landing, not a configured point.
            var replan = NavigationPipeline.Build(config,
                Parse("""{"replan":true,"x":300,"y":300,"map_key":"map_b"}"""), new(1234, 567), "map_b");
            Check(replan.Summary["mode"]?.GetValue<string>() == "replan" &&
                  replan.Summary["from"]?.GetValue<string>() == "1234,567",
                  "replan builds the final leg from the live sensed position");
            using var replanDoc = JsonDocument.Parse(replan.PipelineJson);
            Check(replanDoc.RootElement.EnumerateObject().Any(x =>
                      x.Value.TryGetProperty("custom_action", out var a) && a.GetString() == "QQFO_MoveTo"),
                  "replan chain contains A04 submissions");
            Check(Acyclic(replanDoc.RootElement, replan.Entry), "replan chain is acyclic");
            Check(StatusOf(() => NavigationPipeline.Build(config,
                      Parse("""{"replan":true,"x":1,"y":2,"map_key":"map_b"}"""), new(0, 0), "map_a"))
                  == "navigation_map_mismatch", "replan on the wrong map fails before any submission");

            var loop = NavigationPipeline.Build(config, Parse("""{"route_id":"patrol","from_x":0,"from_y":0,"from_map":"map_a"}"""),
                new(0, 0), "map_a");
            Check(loop.Summary["cycles"]?.GetValue<int>() == 2, "loop route expands max_cycles=2");
            Check((loop.Summary["nodes"]?.GetValue<int>() ?? 0) <= config.Settings.MaxNodes, "loop expansion stays bounded");
            using var loopDoc = JsonDocument.Parse(loop.PipelineJson);
            Check(Acyclic(loopDoc.RootElement, loop.Entry), "loop route expands without a self-referencing next");
            Check(StatusOf(() => NavigationPipeline.Build(config, Parse("""{"route_id":"missing"}"""), new(0, 0), "map_a"))
                  == "navigation_route_not_found", "unknown route id fails before any submission");
            Check(StatusOf(() => NavigationPipeline.Build(config, Parse("""{"route_id":"patrol"}"""), new(0, 0), "map_c"))
                  == "navigation_route_map_mismatch", "route map version mismatch fails before any submission");
            Check(StatusOf(() => NavigationPipeline.Build(config, Parse("""{"x":1,"y":2,"map_key":"missing_map"}"""), new(0, 0), "map_a"))
                  == "navigation_map_not_found", "unknown target map fails before any submission");
            Check(StatusOf(() => NavigationPipeline.Build(config, Parse("""{"x":1,"y":2,"map_key":"map_a"}"""), new(0, 0), "map_c"))
                  == "navigation_route_unreachable", "no configured edge fails before any submission");

            // ---- First live cross-map dataset (龙城 → 龙城南郊) -------------------
            var liveConfig = WriteConfig(Path.Combine(root, "live"), LiveMaps, """{"version":1,"routes":[]}""");
            Check(liveConfig.Maps.Count == 2 && liveConfig.Edges.Count == 1, "live maps load with one edge");
            Check(liveConfig.Maps["龙城"].ResourceKey == "qw0007" &&
                  liveConfig.Maps["龙城南郊"].ResourceKey is null,
                  "verified map uses resource_key, new map falls back to map_name");
            Check(liveConfig.Edges[0].ExitPoint == new NavigationPoint(5500, 7000),
                  "live exit point is (5500,7000) with no fixed entry point");
            var livePlan = NavigationPipeline.Build(liveConfig,
                Parse("""{"x":8884,"y":2712,"map_key":"龙城南郊","from_x":8688,"from_y":5000,"from_map":"龙城"}"""),
                new(8688, 5000), "龙城");
            Check(livePlan.Summary["hops"]?.GetValue<int>() == 1 &&
                  livePlan.Summary["replan_pending"]?.GetValue<bool>() == true,
                  "live request plans the exit segment and defers the goal");
            using var liveDoc = JsonDocument.Parse(livePlan.PipelineJson);
            Check(liveDoc.RootElement.EnumerateObject().Any(x => x.Name.EndsWith("_Replan", StringComparison.Ordinal)) &&
                  liveDoc.RootElement.EnumerateObject().Any(x => x.Name.EndsWith("_SwitchProbe", StringComparison.Ordinal)),
                  "live chain has a map-switch probe and a runtime replan node");
            Check(liveDoc.RootElement.EnumerateObject().Any(x =>
                      x.Value.TryGetProperty("custom_recognition_param", out var p) &&
                      p.TryGetProperty("map_name", out var n) && n.GetString() == "龙城南郊"),
                  "live chain judges the target map by its name");
            Check(Acyclic(liveDoc.RootElement, livePlan.Entry), "live cross-map chain is acyclic");
            var liveReplan = NavigationPipeline.Build(liveConfig,
                Parse("""{"replan":true,"x":8884,"y":2712,"map_key":"龙城南郊"}"""), new(4365, 4865), "龙城南郊");
            Check(liveReplan.Summary["mode"]?.GetValue<string>() == "replan" &&
                  liveReplan.Summary["from"]?.GetValue<string>() == "4365,4865",
                  "live replan starts from the sensed landing, not a configured point");

            // ---- Bad configuration ------------------------------------------------
            Check(Rejected(Maps, Routes.Replace("\"max_cycles\":2", "\"max_cycles\":0")), "reject non-positive max_cycles");
            Check(Rejected(Maps, Routes.Replace("\"waypoints\":[{", "\"waypoints\":[")), "reject malformed waypoints");
            Check(Rejected(Maps, Routes.Replace("\"step_distance\":1000", "\"step_distance\":0")),
                  "reject zero step distance");
            Check(Rejected(Maps.Replace("\"step_distance\":1000", "\"step_distance\":900"), Routes),
                  "reject retry distances whose first tier differs from step_distance");

            Console.WriteLine($"NavigationV3Smoke PASS {_checks} checks");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch (IOException) { }
        }
    }

    private static NavigationPlanRequest Parse(string json)
    {
        if (!NavigationPlanRequest.TryParse(json, out var request, out var status))
            throw new InvalidOperationException("NavigationV3Smoke setup failed: " + status);
        return request!;
    }

    private static bool Throws(Action action)
    {
        try { action(); return false; }
        catch (NavigationPlanException) { return true; }
    }

    private static string? StatusOf(Action action)
    {
        try { action(); return null; }
        catch (NavigationPlanException error) { return error.Status; }
    }

    private static bool Rejected(string maps, string routes)
    {
        var directory = Path.Combine(Path.GetTempPath(), "qqfo-a8-v3-bad-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "maps.json"), maps);
            File.WriteAllText(Path.Combine(directory, "routes.json"), routes);
            return !NavigationConfig.TryLoad(directory, out _, out _);
        }
        finally { try { Directory.Delete(directory, true); } catch (IOException) { } }
    }

    // Three-colour DFS: any back edge means the expanded chain contains a cycle.
    private static bool Acyclic(JsonElement nodes, string entry)
    {
        var state = new Dictionary<string, int>(StringComparer.Ordinal);
        bool Visit(string name)
        {
            if (state.TryGetValue(name, out var colour)) return colour != 1;
            state[name] = 1;
            if (nodes.TryGetProperty(name, out var spec) && spec.TryGetProperty("next", out var next))
                foreach (var candidate in next.EnumerateArray())
                    if (!Visit(candidate.GetString()!)) return false;
            state[name] = 2;
            return true;
        }
        return Visit(entry);
    }
}
