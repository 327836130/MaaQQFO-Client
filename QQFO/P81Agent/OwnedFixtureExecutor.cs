using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace QQFO.P81;

internal sealed class OwnedFixtureExecutor(long? controllerWindow) : IMoveExecutor
{
    private const string ExecutorId = "owned_window";
    private const int XEdit = 101, YEdit = 102, MoveButton = 104, StopButton = 106, SnapshotLabel = 107;
    private const uint SetText = 0x000C, GetText = 0x000D, Command = 0x0111, AbortIfHung = 2;
    private const string WindowClass = "MaaQQFO.MoveToFixture.v1";
    private static readonly string Image = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "MoveToFixture.exe"));
    private static readonly CharacterLease Leases = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaaQQFO", "fixture-leases"));

    public MoveResult Execute(MoveRequest request, Func<bool> stopping)
    {
        var started = Stopwatch.GetTimestamp();
        ClientIdentity? identity = null;
        MovePoint? start = null, goal = null;
        MoveSnapshot? state = null;
        var phase = MovePhase.Validated;
        var intermediate = false;
        var stopConfirmed = false;
        MoveResult Finish(string status, MoveOutcome outcome = MoveOutcome.Rejected) => new(status, outcome,
            new(request.Id, identity?.Pid, identity?.Hwnd, start, goal, state, intermediate, stopConfirmed,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds, ExecutorId, phase.ToString(), outcome.ToString()));

        var window = (nint)(controllerWindow ?? 0);
        var klass = new StringBuilder(64);
        if (GetClassName(window, klass, klass.Capacity) == 0 || klass.ToString() != WindowClass ||
            !ClientDiscovery.TryRead(window, out var client, path => string.Equals(path, Image, StringComparison.OrdinalIgnoreCase)) ||
            !client.Valid || client.Title != "MaaQQFO MoveToFixture x86")
            return Finish("fixture_window_required");

        identity = client;
        var instance = Environment.GetEnvironmentVariable("MFA_INSTANCE_ID") ?? "fixture-test";
        using var lease = Leases.Acquire(new(instance, instance, MoveAction.FixtureName, Environment.ProcessId,
            request.Id, client, null, null)).Handle;
        if (lease is null) return Finish("fixture_occupied");

        bool SameWindow() => ClientDiscovery.TryRead(window, out var current,
            path => string.Equals(path, Image, StringComparison.OrdinalIgnoreCase)) &&
            current.Valid && current == client;

        nint Child(int id)
        {
            var control = GetDlgItem(window, id);
            return Native.GetWindowThreadProcessId(control, out var pid) != 0 && pid == client.Pid ? control : 0;
        }

        MoveSnapshot? Sample()
        {
            if (!SameWindow()) return null;
            var label = Child(SnapshotLabel);
            var buffer = new StringBuilder(256);
            return label != 0 && SendRead(label, GetText, buffer.Capacity, buffer, AbortIfHung, 100, out var length) != 0 &&
                length > 0 ? Parse(buffer.ToString()) : null;
        }

        bool Click(int button)
        {
            if (!SameWindow()) return false;
            var control = Child(button);
            return control != 0 && SendValue(window, Command, button, control, AbortIfHung, 100, out var accepted) != 0 &&
                (button == StopButton || accepted == 1);
        }

        bool Write(int controlId, int value)
        {
            var control = Child(controlId);
            return control != 0 && SendText(control, SetText, 0, value.ToString(CultureInfo.InvariantCulture),
                AbortIfHung, 100, out var result) != 0 && result == 1;
        }

        state = Sample();
        if (state is null) return Finish("fixture_disconnected", MoveOutcome.Failed);
        if (state.Moving || state.RequestState == "PENDING") return Finish("fixture_busy");
        start = state.Position;
        goal = request.Relative ? new(start.X + request.Coordinates.X, start.Y + request.Coordinates.Y) : request.Coordinates;
        if (goal.X is < 0 or > 1000 || goal.Y is < 0 or > 1000) return Finish("fixture_out_of_bounds");
        if (stopping()) return Finish("fixture_cancelled", MoveOutcome.Cancelled);
        if (start.Within(goal, request.Tolerance)) return Finish("fixture_already_at_target", MoveOutcome.Completed);
        var prior = state.Requests;
        var expected = unchecked(prior + 1);
        var completions = unchecked(state.Completions + 1);
        if (!Write(XEdit, goal.X) || !Write(YEdit, goal.Y) || !Click(MoveButton)) return Finish("fixture_request_rejected");

        phase = MovePhase.Submitted;
        while (true)
        {
            state = Sample();
            if (state is null) return Finish("fixture_disconnected", MoveOutcome.Failed);
            var owned = state.Requests == expected && state.Goal == goal && state.Source == "maa";
            var awaitingReturn = state.Requests == prior && state.RequestState is ("PENDING" or "EXECUTING");
            if (!owned && !awaitingReturn) return Finish("fixture_request_changed", MoveOutcome.Failed);
            if (owned && state.RequestState == "RETURNED") phase = MovePhase.Returned;
            else if (awaitingReturn) phase = state.RequestState == "PENDING" ? MovePhase.Pending : MovePhase.Executing;
            intermediate |= owned && state.Moving && state.Position != start && state.Position != goal;
            if (owned && state.RequestState == "RETURNED" && !state.Moving &&
                state.Completions == completions && state.Position.Within(goal, request.Tolerance))
                return Finish("fixture_arrived", MoveOutcome.Completed);
            var cancelled = stopping();
            if (cancelled || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= request.TimeoutMs)
            {
                if (Click(StopButton))
                {
                    state = Sample();
                    stopConfirmed = state is { Moving: false, Source: "stopped", RequestState: "IDLE" };
                }
                return cancelled ? Finish("fixture_cancelled", MoveOutcome.Cancelled) : Finish("fixture_timeout", MoveOutcome.TimedOut);
            }
            Thread.Sleep(10);
        }
    }

    private static MoveSnapshot? Parse(string text)
    {
        var parts = text.Split(' ');
        if (parts.Length != 13) return null;
        var values = new uint[10];
        for (var i = 0; i < values.Length; i++)
            if (!uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return null;
        if (values.Take(4).Any(value => value > 1000) || values[7] > 1 || parts[11] is not ("IDLE" or "PENDING" or "EXECUTING" or "RETURNED") ||
            !uint.TryParse(parts[12], NumberStyles.None, CultureInfo.InvariantCulture, out var thread)) return null;
        return new(new((int)values[0], (int)values[1]), new((int)values[2], (int)values[3]), values[4],
            values[5], values[6], values[7] == 1, parts[10], parts[11], thread);
    }

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder buffer, int capacity);
    [DllImport("user32.dll")]
    private static extern nint GetDlgItem(nint window, int id);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendRead(nint window, uint message, nint wparam, StringBuilder value, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    private static extern nint SendText(nint window, uint message, nint wparam, string value, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendValue(nint window, uint message, nint wparam, nint value, uint flags, uint timeout, out nint result);
}
