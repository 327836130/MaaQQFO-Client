using System.Globalization;
using System.Text.Json;

namespace QQFO.P81;

// A8 navigation decision engine. Pure computation only: no process memory, no Maa IPC,
// no P611 cave access. The caller (Maa Pipeline layer) supplies observations and
// executes the returned disposition. QQFO_MoveTo remains the single move primitive.
internal enum NavigationDisposition
{
    Submit,   // post one QQFO_MoveTo request with the original target
    Wait,     // keep observing the actual position
    Arrived,  // distance <= tolerance, confirmed by a real position read
    Fail      // bounded stop with a specific status
}

internal sealed record NavigationDecision(
    NavigationDisposition Disposition, string Status, double? Distance, string? Reason);

internal sealed record NavigationRequest(
    int TargetX, int TargetY,
    string? MapName, string? MapResourceKey, int? MapResource,
    double Tolerance, long TimeoutMs, long StepTimeoutMs,
    int MaxSteps, int StallLimit)
{
    internal bool RequiresMapCheck => MapName is not null || MapResourceKey is not null || MapResource is not null;

    internal static bool TryParse(string? parameter, out NavigationRequest? request, out string status)
    {
        request = null;
        status = "navigation_invalid_parameter";
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(parameter) ? "{}" : parameter);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;

            int x = Integer(root, "x", "target_x");
            int y = Integer(root, "y", "target_y");
            double tolerance = Number(root, "tolerance") ?? throw new FormatException("tolerance");
            if (tolerance <= 0 || tolerance > 10000 || !double.IsFinite(tolerance)) return false;

            long timeoutMs = Positive(root, "timeout_ms", 30000, 1000, 600000);
            long stepTimeoutMs = Positive(root, "step_timeout_ms", 3000, 100, 60000);
            int maxSteps = (int)Positive(root, "max_steps", 8, 1, 64);
            int stallLimit = (int)Positive(root, "stall_limit", 3, 1, 32);
            if (stepTimeoutMs > timeoutMs) return false;

            string? mapName = Text(root, "map_name");
            string? mapKey = Text(root, "map_resource_key");
            int? mapResource = OptionalInt(root, "map_resource");
            if (mapResource is < 0) return false;

            request = new(x, y, mapName, mapKey, mapResource,
                tolerance, timeoutMs, stepTimeoutMs, maxSteps, stallLimit);
            status = "navigation_request_valid";
            return true;
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or OverflowException)
        {
            return false;
        }
    }

    private static JsonElement Field(JsonElement root, params string[] names)
    {
        foreach (var name in names)
            if (root.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null) return value;
        return default;
    }

    private static int Integer(JsonElement root, params string[] names)
    {
        var field = Field(root, names);
        if (field.ValueKind == JsonValueKind.Number && field.TryGetInt32(out var number)) return number;
        if (field.ValueKind == JsonValueKind.String &&
            int.TryParse(field.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) return number;
        throw new FormatException(names[0]);
    }

    private static int? OptionalInt(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        return Integer(root, name);
    }

    private static double? Number(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind == JsonValueKind.Number && field.TryGetDouble(out var value) && double.IsFinite(value)) return value;
        if (field.ValueKind == JsonValueKind.String &&
            double.TryParse(field.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) &&
            double.IsFinite(value)) return value;
        throw new FormatException(name);
    }

    private static long Positive(JsonElement root, string name, long fallback, long min, long max)
    {
        var raw = Number(root, name) ?? fallback;
        if (raw != Math.Truncate(raw) || raw < min || raw > max) throw new FormatException(name);
        return (long)raw;
    }

    private static string? Text(JsonElement root, string name)
    {
        var field = Field(root, name);
        if (field.ValueKind == JsonValueKind.Undefined) return null;
        if (field.ValueKind != JsonValueKind.String) throw new FormatException(name);
        var text = field.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }
}

internal sealed record NavigationObservation(
    int X, int Y, bool MapMatched, bool Reachable,
    long ElapsedMs, long StepElapsedMs,
    int Step, int ConsecutiveStalls,
    bool Stopping, bool SessionValid,
    string? LastMoveStatus);

internal static class NavigationPlanner
{
    // Same Euclidean metric as Perception.Distance; kept local so the verified
    // read-only perception code is not modified.
    internal static double Distance(int x1, int y1, int x2, int y2)
    {
        double dx = (double)x1 - x2, dy = (double)y1 - y2;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    // Integer world coordinates: a stall means no coordinate change at all.
    internal static bool IsStalled(NavigationObservation previous, NavigationObservation current) =>
        previous.X == current.X && previous.Y == current.Y;

    internal static NavigationDecision Decide(NavigationRequest request, NavigationObservation observation)
    {
        var distance = Distance(observation.X, observation.Y, request.TargetX, request.TargetY);

        // Stopping and session invalidation outrank every other outcome.
        if (observation.Stopping) return Fail("navigation_cancelled", distance, "Maa stop requested");
        if (!observation.SessionValid) return Fail("navigation_session_invalidated", distance, "binding invalidated");
        if (request.RequiresMapCheck && !observation.MapMatched)
            return Fail("navigation_map_mismatch", distance, "current map does not match the navigation target");

        // Arrival must come from an actual position observation, never from move_submitted.
        if (distance <= request.Tolerance)
            return new(NavigationDisposition.Arrived, "navigation_arrived", distance, null);

        if (observation.LastMoveStatus == "move_busy")
            return Fail("navigation_busy", distance, "request slot busy; do not post concurrently");
        if (!observation.Reachable) return Fail("navigation_unreachable", distance, "target grid cell unreachable");
        if (observation.ElapsedMs >= request.TimeoutMs)
            return Fail("navigation_timeout", distance, "total navigation timeout reached");
        if (observation.Step >= request.MaxSteps)
            return Fail("navigation_step_limit", distance, "bounded step count exhausted");
        if (observation.ConsecutiveStalls >= request.StallLimit)
            return Fail("navigation_stalled", distance, "position unchanged after repeated submissions");

        // A single step elapsed: re-read the position and post the same explicit target again.
        if (observation.StepElapsedMs >= request.StepTimeoutMs)
            return new(NavigationDisposition.Submit, "navigation_submit", distance, null);
        return new(NavigationDisposition.Wait, "navigation_wait", distance, null);

        static NavigationDecision Fail(string status, double distance, string reason) =>
            new(NavigationDisposition.Fail, status, distance, reason);
    }
}
