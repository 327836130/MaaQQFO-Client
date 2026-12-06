namespace QQFO.P81;

// A8 level A/B offline checks: request parsing, coordinate math, arrival,
// bounded retries, stop/cancel and failure reasons. No game process is touched.
internal static class NavigationSmoke
{
    private static int _checks;

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException("NavigationSmoke FAIL: " + name);
        _checks++;
        Console.WriteLine("PASS  " + name);
    }

    private static NavigationObservation Observation(
        int x = 100, int y = 100, bool mapMatched = true, bool reachable = true,
        long elapsed = 0, long stepElapsed = 0, int step = 0, int stalls = 0,
        bool stopping = false, bool sessionValid = true, string? lastMoveStatus = null) =>
        new(x, y, mapMatched, reachable, elapsed, stepElapsed, step, stalls,
            stopping, sessionValid, lastMoveStatus);

    private static NavigationRequest Request(
        int x = 500, int y = 500, string? mapName = null, string? mapKey = null, int? mapResource = null,
        double tolerance = 40, long timeout = 30000, long stepTimeout = 3000,
        int maxSteps = 8, int stalls = 3) =>
        new(x, y, mapName, mapKey, mapResource, tolerance, timeout, stepTimeout, maxSteps, stalls);

    internal static void Run()
    {
        // ---- A. Parameter parsing -------------------------------------------
        const string full = """
            {"x":8500,"y":5500,"tolerance":40,"timeout_ms":30000,"step_timeout_ms":3000,
             "max_steps":6,"stall_limit":2,"map_name":"龙城","map_resource_key":"longcheng","map_resource":7}
            """;
        Check(NavigationRequest.TryParse(full, out var parsed, out var status) && status == "navigation_request_valid", "parse full request");
        Check(parsed!.TargetX == 8500 && parsed.TargetY == 5500, "parse target coordinates");
        Check(parsed.Tolerance == 40 && parsed.TimeoutMs == 30000 && parsed.StepTimeoutMs == 3000, "parse thresholds");
        Check(parsed.MaxSteps == 6 && parsed.StallLimit == 2, "parse bounds");
        Check(parsed.MapName == "龙城" && parsed.MapResourceKey == "longcheng" && parsed.MapResource == 7, "parse map constraints");
        Check(parsed.RequiresMapCheck, "map constraint enables map check");

        Check(NavigationRequest.TryParse("{\"x\":\"120\",\"y\":\"-40\",\"tolerance\":\"25\"}", out var strings, out _)
              && strings!.TargetX == 120 && strings.TargetY == -40 && strings.Tolerance == 25, "parse numeric strings");
        Check(NavigationRequest.TryParse("{\"target_x\":7,\"target_y\":9,\"tolerance\":1}", out var aliased, out _)
              && aliased!.TargetX == 7 && aliased.TargetY == 9, "parse target_x/target_y aliases");
        Check(aliased!.TimeoutMs == 30000 && aliased.StepTimeoutMs == 3000 && aliased.MaxSteps == 8
              && aliased.StallLimit == 3 && !aliased.RequiresMapCheck, "parse defaults and no map constraint");

        Check(!NavigationRequest.TryParse("{\"y\":1,\"tolerance\":1}", out _, out _), "reject missing x");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"tolerance\":1}", out _, out _), "reject missing y");
        Check(!NavigationRequest.TryParse("{}", out _, out _), "reject empty request");
        Check(!NavigationRequest.TryParse("[1,2]", out _, out _), "reject non-object request");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2}", out _, out _), "reject missing tolerance (no fake arrival)");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":0}", out _, out _), "reject zero tolerance");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":-1}", out _, out _), "reject negative tolerance");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":1,\"max_steps\":0}", out _, out _), "reject zero max_steps");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":1,\"max_steps\":65}", out _, out _), "reject unbounded max_steps");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":1,\"timeout_ms\":1000,\"step_timeout_ms\":2000}", out _, out _),
              "reject step timeout longer than total timeout");
        Check(!NavigationRequest.TryParse("{\"x\":1,\"y\":2,\"tolerance\":1,\"map_resource\":-1}", out _, out _), "reject negative map resource");
        Check(!NavigationRequest.TryParse("{\"x\":1.5,\"y\":2,\"tolerance\":1}", out _, out _), "reject fractional coordinate");

        // ---- B. Coordinate math and decisions --------------------------------
        Check(Math.Abs(NavigationPlanner.Distance(0, 0, 3, 4) - 5) < 1e-9, "distance 3-4-5");
        Check(Math.Abs(NavigationPlanner.Distance(8686, 5002, 8500, 5500) - 531.6013544000805) < 1e-6,
              "distance matches live log sample");
        Check(NavigationPlanner.IsStalled(Observation(100, 100), Observation(100, 100)), "detect unchanged position");
        Check(!NavigationPlanner.IsStalled(Observation(100, 100), Observation(101, 100)), "detect one-unit movement");

        var request = Request();

        var arrived = NavigationPlanner.Decide(request, Observation(500, 500));
        Check(arrived.Disposition == NavigationDisposition.Arrived && arrived.Status == "navigation_arrived", "arrival from exact position read");
        Check(NavigationPlanner.Decide(request, Observation(520, 500)).Disposition == NavigationDisposition.Arrived, "arrival within tolerance");
        Check(NavigationPlanner.Decide(request, Observation(560, 500)).Disposition != NavigationDisposition.Arrived, "outside tolerance is not arrival");

        var waiting = NavigationPlanner.Decide(request, Observation(100, 100, stepElapsed: 100));
        Check(waiting.Disposition == NavigationDisposition.Wait && waiting.Status == "navigation_wait", "keep observing before step timeout");
        var submit = NavigationPlanner.Decide(request, Observation(100, 100, stepElapsed: 3000));
        Check(submit.Disposition == NavigationDisposition.Submit && submit.Status == "navigation_submit", "re-submit after step timeout");

        // move_submitted is not arrival evidence.
        var posted = NavigationPlanner.Decide(request, Observation(100, 100, lastMoveStatus: "move_submitted"));
        Check(posted.Disposition == NavigationDisposition.Wait, "move_submitted is not arrival");

        Check(NavigationPlanner.Decide(request, Observation(100, 100, stopping: true)).Status == "navigation_cancelled", "Maa stop cancels");
        Check(NavigationPlanner.Decide(request, Observation(500, 500, stopping: true)).Status == "navigation_cancelled", "stop outranks arrival");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, sessionValid: false)).Status == "navigation_session_invalidated", "session invalidation fails");

        var mapRequest = Request(mapName: "龙城", mapResource: 7);
        Check(NavigationPlanner.Decide(mapRequest, Observation(100, 100, mapMatched: false)).Status == "navigation_map_mismatch",
              "map mismatch forbids movement");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, mapMatched: false)).Disposition == NavigationDisposition.Wait,
              "no map constraint does not invent a mismatch");

        Check(NavigationPlanner.Decide(request, Observation(100, 100, reachable: false)).Status == "navigation_unreachable", "unreachable target fails");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, elapsed: 30000)).Status == "navigation_timeout", "total timeout fails");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, step: 8)).Status == "navigation_step_limit", "bounded step count fails");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, stalls: 3)).Status == "navigation_stalled", "stalled position fails");
        Check(NavigationPlanner.Decide(request, Observation(100, 100, lastMoveStatus: "move_busy")).Status == "navigation_busy", "busy slot is not concurrent");

        var failed = NavigationPlanner.Decide(request, Observation(100, 100, stopping: true));
        Check(failed.Reason is not null && failed.Distance is > 0, "failure carries reason and measured distance");

        Console.WriteLine($"NavigationSmoke PASS {_checks} checks");
        NavigationV3Smoke.Run();
    }
}
