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
        Math.Abs(X - other.X) <= tolerance && Math.Abs(Y - other.Y) <= tolerance;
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

internal static class MoveAction
{
    internal const string FixtureName = "QQFO_MoveToFixture";

    internal static AbilityResult Run(IMoveExecutor executor, string? parameter, Func<bool> stopping)
    {
        MoveRequest request;
        try
        {
            using var document = JsonDocument.Parse(parameter ?? "{}");
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(false, "invalid_parameter");
            var x = Integer(root, "x");
            var y = Integer(root, "y");
            var timeout = Integer(root, "timeout_ms", 3000);
            var tolerance = Integer(root, "tolerance", 0);
            var mode = root.TryGetProperty("mode", out var value) ? value.GetString() : "absolute";
            var space = root.TryGetProperty("coordinate_space", out value) ? value.GetString() : "world";
            if (mode is not ("absolute" or "relative") || space != "world" ||
                x is < -1000 or > 1000 || y is < -1000 or > 1000 ||
                timeout is < 1 or > 4500 || tolerance is < 0 or > 20)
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
