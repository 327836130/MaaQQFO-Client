using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace QQFO.P81;

internal static class CoreSmoke
{
    internal static void Run()
    {
        ClientIdentity a = new(1, 100, 10, "A", "qqfo.exe", true), b = new(2, 200, 20, "B", "qqfo.exe", true);
        List<ClientIdentity> clients = [];
        Dictionary<int, Character> roles = new() { [1] = Role(a, 1001), [2] = new(b, "role_missing") };
        var handles = 0;
        using var session = new AbilitySession(() => clients, client =>
        {
            handles++;
            return new Reader(roles, () => handles--);
        }, clients.Contains);
        Require(session.FindClients().Status == "no_client", "no client");
        clients.Add(a);
        Measure("fixture_single_scan", () => session.Scan());
        clients.Add(b);
        Require(session.Scan().Select(role => role.Status).SequenceEqual(new[] { "readable", "role_missing" }), "mixed login");
        Require(session.Select(_ => null).Status == "cancelled" && session.Bind(a.Hwnd).Status == "selection_required", "cancel");
        roles[2] = Role(b, 2002);
        Measure("fixture_dual_scan", () => session.Scan());
        Require(session.Select(choices => choices.Single(role => role.Client == a)).Success, "select A");
        Require(session.Bind(b.Hwnd).Status == "controller_window_mismatch", "reject A with B controller");
        Require(session.Bind(a.Hwnd).Success && handles == 1, "bind A");
        Require(session.Check(a.Hwnd, true).Status == "ready", "ready A");
        Require(session.Select(_ => null).Status == "cancelled" && session.Check(a.Hwnd, true).Success, "cancel preserves A");
        Require(session.Select(_ => throw new InvalidOperationException("unexpected picker"), "A").Success &&
            session.Bind(a.Hwnd).Status == "binding_reused", "unique exact match reuses A");
        Require(session.Select(_ => throw new InvalidOperationException("unexpected picker"), "missing").Status == "keyword_no_match", "missing keyword");
        Require(session.Select(_ => throw new InvalidOperationException("unexpected picker"), "B").Success &&
            session.Bind(a.Hwnd).Status == "controller_window_mismatch" && session.Check(a.Hwnd, true).Success, "failed bind keeps A");
        roles[1] = new(a, "map_loading");
        Require(session.Check(a.Hwnd, true).Status == "map_loading" && handles == 1, "loading preserves lease");
        roles[1] = Role(a, 1001) with { MapResource = 44, SceneGrid = 44 };
        Require(session.Check(a.Hwnd, true).Success && handles == 1, "map changes preserve binding");
        Measure("fixture_r03", () => session.Check(a.Hwnd, false));
        Measure("fixture_r04", () => session.Check(a.Hwnd, true));
        Require(handles == 1, "reuse bound reader");
        Require(session.Unbind().Success && handles == 0 && !session.Check(a.Hwnd, true).Success, "unbind A");
        Require(session.Select(choices => choices.Single(role => role.Client == b)).Success && session.Bind(b.Hwnd).Success, "bind B");
        roles[2] = roles[2] with { RawState = 9 };
        Require(session.Check(b.Hwnd, true).Status == "ready_state_unconfirmed", "unknown readiness");
        roles[2] = Role(b, 2003);
        Require(session.Check(b.Hwnd, false).Status == "character_identity_changed" && handles == 0, "relogin invalidates B");
        Require(session.Select(choices => choices.Single(role => role.Client == b)).Success && session.Bind(b.Hwnd).Success, "rebind B");
        clients.Remove(b);
        Require(session.Check(b.Hwnd, false).Status == "binding_identity_changed" && handles == 0, "exit releases B");
        Require(session.Check(b.Hwnd, false).Status == "unbound", "old session invalid");
        clients.Add(b);
        roles[1] = Role(a, 1001) with { Name = "Alpha" };
        roles[2] = Role(b, 2003) with { Name = "AlphaBeta" };
        Require(session.Select(_ => throw new InvalidOperationException("unexpected picker"), "Alpha").Success &&
            session.Bind(a.Hwnd).Success, "exact keyword wins over contains");
        Require(session.Select(matches => matches.Count == 2 ? matches[1] : throw new InvalidOperationException("missing choices"), "Alph").Success &&
            session.Bind(b.Hwnd).Success, "multiple matches require explicit selection");
        var value = 0;
        Measure("direct_function", () => value = Increment(value));
        Require(value == 116, "function benchmark");
        Require(CharacterReader.Floor(-1, 40) == -1 && CharacterReader.Floor(80, 40) == 2, "signed display coordinates");
        Require(CharacterReader.Search([0, 0, 0, 0], 2, 2, new(0, 0), new(1, 1)) == true, "open navigation");
        Require(CharacterReader.Search([0, 0x20, 0x80, 0], 2, 2, new(0, 0), new(1, 1)) == false, "blocked corner");
        ReaderSmoke.Run();
        Console.WriteLine("PASS synthetic multi-client sessions, controller guard, cancellation, reload, exit and resource lifetime");
    }

    internal static void Measure(string name, Action action)
    {
        var cold = Elapsed(action);
        MeasureSteady(name, action, cold);
    }

    internal static void MeasureSteady(string name, Action action, double cold)
    {
        const int count = 100;
        for (var i = 0; i < 15; i++) action();
        var stable = new double[count];
        for (var i = 0; i < count; i++) stable[i] = Elapsed(action);
        Array.Sort(stable);
        Console.WriteLine(FormattableString.Invariant(
            $"PERF {name} us cold={cold:F3} n={count} p50={stable[49]:F3} p95={stable[94]:F3} p99={stable[98]:F3} max={stable[99]:F3}"));
    }

    private static double Elapsed(Action action)
    {
        var start = Stopwatch.GetTimestamp();
        action();
        return Stopwatch.GetElapsedTime(start).TotalMicroseconds;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Increment(int value) => value + 1;

    private static Character Role(ClientIdentity client, uint id) => new(client, "readable", client.Title, id, 101, 3,
        "fixture", 37, 0) { RoleAddress = id, SceneGrid = 37 };

    private static void Require(bool condition, string scenario)
    {
        if (!condition) throw new InvalidOperationException(scenario);
    }

    private sealed class Reader(Dictionary<int, Character> roles, Action close) : ICharacterReader
    {
        public string Module => "fixture";
        public Character Sample(ClientIdentity identity) => roles[identity.Pid];
        public void Dispose() => close();
    }
}
