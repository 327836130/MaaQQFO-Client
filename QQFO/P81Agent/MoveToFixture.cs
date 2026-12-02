using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace QQFO.P81;

internal static class MoveToFixture
{
    internal const string Name = "QQFO_MoveToFixture";
    private const int XEdit = 101, YEdit = 102, MoveButton = 104, StopButton = 106, SnapshotLabel = 107;
    private const uint SetText = 0x000C, GetText = 0x000D, Command = 0x0111, AbortIfHung = 2;
    private const string WindowClass = "MaaQQFO.MoveToFixture.v1";
    private static readonly string Image = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "MoveToFixture.exe"));
    private static readonly CharacterLease Leases = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaaQQFO", "fixture-leases"));

    private sealed record Point(int X, int Y)
    {
        internal bool Within(Point other, int tolerance) =>
            Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance;
    }

    private sealed record State(Point Position, Point Goal, uint Ticks, uint Requests, uint Completions,
        bool Moving, string Source, string RequestState, uint ExecutionThread);
    private sealed record Receipt(Guid RequestId, int Pid, long Hwnd, Point? Start, Point? Target,
        State? Final, bool ObservedIntermediate, bool StopConfirmed, double ElapsedMs);

    internal static AbilityResult Run(long? controllerWindow, string? parameter, Func<bool> stopping)
    {
        int x, y, timeout, tolerance;
        bool relative;
        try
        {
            using var document = JsonDocument.Parse(parameter ?? "{}");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(false, "invalid_parameter");
            x = Integer(root, "x");
            y = Integer(root, "y");
            timeout = Integer(root, "timeout_ms", 3000);
            tolerance = Integer(root, "tolerance", 0);
            var mode = root.TryGetProperty("mode", out var value) ? value.GetString() : "absolute";
            relative = mode == "relative";
            var space = root.TryGetProperty("coordinate_space", out value) ? value.GetString() : "world";
            if (mode is not ("absolute" or "relative") || space != "world" ||
                x is < -1000 or > 1000 || y is < -1000 or > 1000 ||
                timeout is < 1 or > 4500 || tolerance is < 0 or > 20)
                return new(false, "invalid_parameter");
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            return new(false, "invalid_parameter");
        }

        var window = (nint)(controllerWindow ?? 0);
        var klass = new StringBuilder(64);
        if (GetClassName(window, klass, klass.Capacity) == 0 || klass.ToString() != WindowClass ||
            !ClientDiscovery.TryRead(window, out var client, path => string.Equals(path, Image, StringComparison.OrdinalIgnoreCase)) ||
            !client.Valid || client.Title != "MaaQQFO MoveToFixture x86")
            return new(false, "fixture_window_required");

        var id = Guid.NewGuid();
        var started = Stopwatch.GetTimestamp();
        var instance = Environment.GetEnvironmentVariable("MFA_INSTANCE_ID") ?? "fixture-test";
        using var lease = Leases.Acquire(new(instance, instance, Name, Environment.ProcessId, id, client, null, null)).Handle;
        if (lease is null) return new(false, "fixture_occupied");

        Point? start = null, goal = null;
        State? state = null;
        var intermediate = false;
        var stopConfirmed = false;
        AbilityResult Finish(string status, bool success = false) => new(success, status,
            new Receipt(id, client.Pid, client.Hwnd, start, goal, state, intermediate, stopConfirmed,
                Stopwatch.GetElapsedTime(started).TotalMilliseconds));

        bool SameWindow() => ClientDiscovery.TryRead(window, out var current,
            path => string.Equals(path, Image, StringComparison.OrdinalIgnoreCase)) &&
            current.Valid && current == client;

        nint Child(int id)
        {
            var control = GetDlgItem(window, id);
            return Native.GetWindowThreadProcessId(control, out var pid) != 0 && pid == client.Pid ? control : 0;
        }

        State? Sample()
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
        if (state is null) return Finish("fixture_disconnected");
        if (state.Moving || state.RequestState == "PENDING") return Finish("fixture_busy");
        start = state.Position;
        goal = relative ? new(start.X + x, start.Y + y) : new(x, y);
        if (goal.X is < 0 or > 1000 || goal.Y is < 0 or > 1000) return Finish("fixture_out_of_bounds");
        if (stopping()) return Finish("fixture_cancelled");
        if (start.Within(goal, tolerance)) return Finish("fixture_already_at_target", true);
        var prior = state.Requests;
        var expected = unchecked(prior + 1);
        var completions = unchecked(state.Completions + 1);
        if (!Write(XEdit, goal.X) || !Write(YEdit, goal.Y) || !Click(MoveButton)) return Finish("fixture_request_rejected");

        while (true)
        {
            state = Sample();
            if (state is null) return Finish("fixture_disconnected");
            var owned = state.Requests == expected && state.Goal == goal && state.Source == "maa";
            var pending = state.Requests == prior && state.RequestState == "PENDING";
            if (!owned && !pending) return Finish("fixture_request_changed");
            intermediate |= owned && state.Moving && state.Position != start && state.Position != goal;
            if (owned && state.RequestState == "RETURNED" && !state.Moving &&
                state.Completions == completions && state.Position.Within(goal, tolerance))
                return Finish("fixture_arrived", true);
            var cancelled = stopping();
            if (cancelled || Stopwatch.GetElapsedTime(started).TotalMilliseconds >= timeout)
            {
                if (Click(StopButton))
                {
                    state = Sample();
                    stopConfirmed = state is { Moving: false, Source: "stopped", RequestState: "IDLE" };
                }
                return Finish(cancelled ? "fixture_cancelled" : "fixture_timeout");
            }
            Thread.Sleep(10);
        }
    }

    private static int Integer(JsonElement root, string name, int? fallback = null)
    {
        if (!root.TryGetProperty(name, out var value)) return fallback ?? throw new FormatException(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        throw new FormatException(name);
    }

    private static State? Parse(string text)
    {
        var parts = text.Split(' ');
        if (parts.Length != 13) return null;
        var values = new uint[10];
        for (var i = 0; i < values.Length; i++)
            if (!uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out values[i])) return null;
        if (values.Take(4).Any(value => value > 1000) || values[7] > 1 ||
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
