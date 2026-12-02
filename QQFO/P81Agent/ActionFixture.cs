using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace QQFO.P81;

internal static class ActionFixture
{
    internal const string Name = "QQFO_P831VerifyActionFixture";
    private sealed record Receipt(Guid RequestId, int AgentPid, int Left, int Right, int? VerifiedResult, double ElapsedUs);

    internal static AbilityResult Run(string? parameter, Func<bool> stopping)
    {
        int left, right, delay, timeout;
        try
        {
            using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(parameter) ? "{}" : parameter);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Null) root = default;
            if (root.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined)) return new(false, "invalid_parameter");
            left = Read(root, "left", 19);
            right = Read(root, "right", 23);
            delay = Read(root, "delay_ms", 0);
            timeout = Read(root, "timeout_ms", 1000);
            if (left is < -100000 or > 100000 || right is < -100000 or > 100000 ||
                delay is < 0 or > 5000 || timeout is < 1 or > 5000) return new(false, "invalid_parameter");
        }
        catch (JsonException) { return new(false, "invalid_parameter"); }
        catch (FormatException) { return new(false, "invalid_parameter"); }

        var id = Guid.NewGuid();
        var start = Stopwatch.GetTimestamp();
        AbilityResult Finish(string status, int? value = null) => new(status == "fixture_completed", status,
            new Receipt(id, Environment.ProcessId, left, right, value, Stopwatch.GetElapsedTime(start).TotalMicroseconds));
        while (true)
        {
            if (stopping()) return Finish("fixture_cancelled");
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (elapsed >= timeout) return Finish("fixture_timeout");
            if (elapsed >= delay) break;
            Thread.Sleep(Math.Max(1, (int)Math.Min(10, Math.Min(delay, timeout) - elapsed)));
        }

        using var process = Process.GetCurrentProcess();
        using var memory = ReadOnlyMemory.Open(process.Id, process.StartTime.ToFileTimeUtc(), Environment.Is64BitProcess);
        var buffer = Marshal.AllocHGlobal(3 * sizeof(int));
        try
        {
            Marshal.WriteInt32(buffer, 0, left);
            Marshal.WriteInt32(buffer, 4, right);
            var input = memory.Read((ulong)buffer, 2 * sizeof(int));
            Marshal.WriteInt32(buffer, 8, checked(BitConverter.ToInt32(input, 0) + BitConverter.ToInt32(input, 4)));
            var result = BitConverter.ToInt32(memory.Read((ulong)buffer + 8, sizeof(int)));
            if (stopping()) return Finish("fixture_cancelled");
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= timeout) return Finish("fixture_timeout");
            return result == left + right ? Finish("fixture_completed", result) : Finish("fixture_readback_mismatch");
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    private static int Read(JsonElement root, string name, int fallback)
    {
        if (root.ValueKind == JsonValueKind.Undefined || !root.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : throw new FormatException(name);
    }

    internal static void Verify()
    {
        var warmup = Run("{\"left\":7,\"right\":-2}", () => false);
        if (warmup.Data is not Receipt { VerifiedResult: 5 } || !warmup.Success) throw new InvalidOperationException("Fixture arithmetic");
        if (Run("{\"delay_ms\":100,\"timeout_ms\":5}", () => false).Status != "fixture_timeout" ||
            Run("{\"delay_ms\":100}", () => true).Status != "fixture_cancelled") throw new InvalidOperationException("Fixture interruption");
        var ids = new HashSet<Guid>();
        CoreSmoke.Measure("p831_fixture_action_local", () =>
        {
            if (Run("{}", () => false).Data is not Receipt { VerifiedResult: 42 } receipt || !ids.Add(receipt.RequestId))
                throw new InvalidOperationException("Fixture repetition");
        });
        Console.WriteLine($"PASS: fixture arithmetic, timeout, cancellation and {ids.Count} unique requests");
    }
}
