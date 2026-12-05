using System.Globalization;
using System.Text.Json;

namespace QQFO.P81;

internal interface IMoveExecutor
{
    MoveResult Execute(MoveRequest request, Func<bool> stopping);
}

internal sealed record MovePoint(int X, int Y)
{
    internal bool Within(MovePoint other, int tolerance) =>
        Math.Abs((long)X - other.X) <= tolerance && Math.Abs((long)Y - other.Y) <= tolerance;
}

internal sealed record MoveRequest(Guid Id, MovePoint Coordinates, bool Relative, int Tolerance, int TimeoutMs);
internal enum MovePhase { Validated, Submitted, Pending, Executing, Returned }
internal enum MoveOutcome { Rejected, Completed, Cancelled, TimedOut, Failed }

internal sealed record MoveSnapshot(MovePoint Position, MovePoint Goal, uint Ticks, uint Requests, uint Completions,
    bool Moving, string Source, string RequestState, uint ExecutionThread);
internal sealed record MoveReceipt(Guid RequestId, int? Pid, long? Hwnd, MovePoint? Start, MovePoint? Target,
    MoveSnapshot? Final, bool ObservedIntermediate, bool StopConfirmed, double ElapsedMs, string Executor,
    string Phase, string Outcome);

internal sealed record MoveResult(string Status, MoveOutcome Outcome, MoveReceipt Receipt)
{
    internal AbilityResult ToAbilityResult() => new(Outcome == MoveOutcome.Completed, Status, Receipt);
}

// Bounds belong to the supported backend, not to the JSON parser.
// The legacy overload continues to use the exact existing Fixture limits.
internal sealed record MoveParameterLimits(
    int MinX, int MaxX, int MinY, int MaxY,
    int MaxTimeoutMs, int MaxTolerance,
    int DefaultTimeoutMs = 3000)
{
    internal static MoveParameterLimits Fixture { get; } = new(-1000, 1000, -1000, 1000, 4500, 20);

    internal bool IsValid => MinX <= MaxX && MinY <= MaxY &&
        MaxTimeoutMs >= 1 && MaxTolerance >= 0 &&
        DefaultTimeoutMs >= 1 && DefaultTimeoutMs <= MaxTimeoutMs;

    internal bool Allows(int x, int y, int timeout, int tolerance) =>
        x >= MinX && x <= MaxX && y >= MinY && y <= MaxY &&
        timeout >= 1 && timeout <= MaxTimeoutMs &&
        tolerance >= 0 && tolerance <= MaxTolerance;
}

internal static class MoveAction
{
    internal const string FixtureName = "QQFO_MoveToFixture";

    internal static AbilityResult Run(IMoveExecutor executor, string? parameter, Func<bool> stopping) =>
        Run(executor, parameter, stopping, MoveParameterLimits.Fixture);

    internal static AbilityResult Run(IMoveExecutor executor, string? parameter,
        Func<bool> stopping, MoveParameterLimits limits)
    {
        if (!limits.IsValid)
            throw new ArgumentException("Invalid move parameter limits.", nameof(limits));

        MoveRequest request;
        try
        {
            using var document = JsonDocument.Parse(parameter ?? "{}");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(false, "invalid_parameter");
            var x = Integer(root, "x");
            var y = Integer(root, "y");
            var timeout = Integer(root, "timeout_ms", limits.DefaultTimeoutMs);
            var tolerance = Integer(root, "tolerance", 0);
            var mode = root.TryGetProperty("mode", out var value) ? value.GetString() : "absolute";
            var space = root.TryGetProperty("coordinate_space", out value) ? value.GetString() : "world";
            if (mode is not ("absolute" or "relative") || space != "world" ||
                !limits.Allows(x, y, timeout, tolerance))
                return new(false, "invalid_parameter");
            request = new(Guid.NewGuid(), new(x, y), mode == "relative", tolerance, timeout);
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException)
        {
            return new(false, "invalid_parameter");
        }
        return executor.Execute(request, stopping).ToAbilityResult();
    }

    private static int Integer(JsonElement root, string name, int? fallback = null)
    {
        if (!root.TryGetProperty(name, out var value)) return fallback ?? throw new FormatException(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        throw new FormatException(name);
    }
}
