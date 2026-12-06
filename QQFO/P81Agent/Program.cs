using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MaaFramework.Binding;
using MaaFramework.Binding.Custom;

namespace QQFO.P81;

internal static class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string directory);

    public static int Main(string[] args)
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args is ["--memory-smoke"])
            {
                VerifyMemory();
                return 0;
            }
            if (args is ["--core-smoke"])
            {
                CoreSmoke.Run();
                ActionFixture.Verify();
                return 0;
            }
            if (args is ["--cave-smoke"])
            {
                return P611CaveDemo.Run() ? 0 : 1;
            }
            if (args is ["--navigation-smoke"])
            {
                NavigationSmoke.Run();
                return 0;
            }
            if (args is ["--action-fixture", var parameters])
            {
                var receipt = ActionFixture.Run(parameters, () => false);
                Console.WriteLine(JsonSerializer.Serialize(receipt, Adapter.Json));
                return receipt.Success ? 0 : 1;
            }
            if (args is ["--lease-fixture", var directory, var owner])
            {
                var leases = new CharacterLease(directory);
                var result = leases.Acquire(new LeaseOwner(owner, owner, "smoke", Environment.ProcessId, Guid.NewGuid(),
                    new(1234, 5678, 42, "fixture", null, true), 1, "fixture"));
                using var handle = result.Handle;
                Console.WriteLine(handle is null ? $"OCCUPIED {result.Owner?.InstanceName}" : "ACQUIRED");
                if (handle is not null) Console.ReadLine();
                return 0;
            }
            if (args is ["--test-window"])
            {
                var thread = new Thread(() =>
                {
                    using var window = new Form { Text = "MaaQQFO P8.1 测试窗口", Width = 460, Height = 180 };
                    window.Controls.Add(new Label { Text = "在 MAA 中选择本窗口，运行无游戏客户端场景。", Dock = DockStyle.Fill,
                        TextAlign = ContentAlignment.MiddleCenter });
                    DialogDisplay.Show(window);
                });
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                thread.Join();
                return 0;
            }
            var stdio = args is ["--stdio-lifetime", _, _];
            if (stdio)
                args = args[1..];
            if (args is not [var runtime, var identifier] || !SetDllDirectory(Path.GetFullPath(runtime)))
                return 2;

            using var session = new AbilitySession { TaskerScope = $"{Environment.GetEnvironmentVariable("MFA_INSTANCE_ID")}:{identifier}" };
            var server = MaaAgentServer.Current.WithIdentifier(identifier);
            foreach (var name in new[] { "QQFO_FindClients", "QQFO_FindCharacters", "QQFO_CheckBinding", "QQFO_GameReady", "QQFO_P81Probe", "QQFO_P81Timing", "QQFO_P81Controller" }.Concat(CharacterReader.PerceptionNames))
                server.Register(name, new Recognition(session));
            foreach (var name in new[] { "QQFO_SelectCharacter", "QQFO_BindCharacter", "QQFO_UnbindCharacter", "QQFO_P81ProbeAction", ActionFixture.Name, "QQFO_MoveTo", "QQFO_NavigatePlan" })
                server.Register(name, new AgentAction(session));
            server.StartUp();
            Console.WriteLine("P81_READY");
            if (stdio) Console.Read();
            else server.Join();
            session.Dispose();
            if (!session.WaitForActions(TimeSpan.FromSeconds(5)))
                Console.Error.WriteLine("Action resources are still in use at Agent shutdown.");
            if (stdio) server.ShutDown();
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    private static void VerifyMemory()
    {
        using var process = Process.GetCurrentProcess();
        using var memory = ReadOnlyMemory.Open(process.Id, process.StartTime.ToFileTimeUtc(), Environment.Is64BitProcess);
        var address = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(address, 0x12345678);
            if (BitConverter.ToInt32(memory.Read((ulong)address, 4)) != 0x12345678)
                throw new InvalidOperationException("Memory.dll did not return the fixture value");
            CoreSmoke.Measure("owned_memory_read", () => memory.Read((ulong)address, 4));
            Console.WriteLine("PASS Memory.dll exact read of test-owned process");
        }
        finally { Marshal.FreeHGlobal(address); }
    }
}

internal static class Adapter
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static string Keyword(string? parameter)
    {
        using var json = JsonDocument.Parse(string.IsNullOrWhiteSpace(parameter) ? "{}" : parameter);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("character_keyword", out var value) &&
            value.ValueKind == JsonValueKind.String ? value.GetString()?.Trim() ?? "" : "";
    }

    internal static bool BenchmarkRequested(string? parameter)
    {
        if (string.IsNullOrWhiteSpace(parameter)) return false;
        using var json = JsonDocument.Parse(parameter);
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("benchmark", out var flag) &&
            (flag.ValueKind == JsonValueKind.True || flag.ValueKind == JsonValueKind.String &&
             string.Equals(flag.GetString(), "true", StringComparison.OrdinalIgnoreCase));
    }

    internal static long? ControllerWindow(IMaaContext context)
    {
        var info = MaaCallbackAccess.ControllerInfo(context);
        if (string.IsNullOrWhiteSpace(info))
            return null;
        using var json = JsonDocument.Parse(info);
        var root = json.RootElement;
        return root.TryGetProperty("type", out var type) && type.GetString() == "win32" &&
            root.TryGetProperty("hwnd", out var hwnd) && hwnd.TryGetInt64(out var value) && value > 0
                ? value : null;
    }

    internal static AbilityResult Probe(string? parameter)
    {
        using var json = JsonDocument.Parse(parameter ?? "null");
        return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("nonce", out var nonce)
            ? new(true, "echo", nonce.Clone()) : new(false, "nonce_required");
    }

    internal static string Report(string ability, AbilityResult result, string? scope = null)
    {
        var json = JsonSerializer.Serialize(result, Json);
        Console.WriteLine($"{ability} {json}");
        if (!ability.StartsWith("QQFO_P81", StringComparison.Ordinal))
            Console.WriteLine($"info: {scope}{ability.Replace("QQFO_", "", StringComparison.Ordinal)}：{Feedback.Describe(result)}");
        return json;
    }

    internal static AbilityResult Observe(string? parameter, string label, Func<AbilityResult> operation,
        Func<AbilityResult, bool> usable)
    {
        if (string.IsNullOrWhiteSpace(parameter)) return operation();
        using var json = JsonDocument.Parse(parameter);
        if (json.RootElement.ValueKind != JsonValueKind.Object ||
            !json.RootElement.TryGetProperty("benchmark", out var flag) || flag.ValueKind != JsonValueKind.True)
            return operation();
        var started = Stopwatch.GetTimestamp();
        var first = operation();
        var firstElapsed = Stopwatch.GetElapsedTime(started).TotalMicroseconds;
        if (!usable(first)) return first;
        var failures = 0;
        var last = first;
        string sampleName = first.Data is List<Character> characters ? $"{label}_{characters.Count}_candidate" : label;
        CoreSmoke.MeasureSteady(sampleName, () =>
        {
            last = operation();
            if (!usable(last) || (first.Data is List<Character> initial && last.Data is List<Character> next &&
                !initial.Select(x => (x.Client, x.RuntimeId)).SequenceEqual(next.Select(x => (x.Client, x.RuntimeId)))))
                failures++;
        }, firstElapsed);
        Console.WriteLine($"PERF_SAMPLE_STATUS {sampleName} noncomparable={failures}");
        return last;
    }
}

internal static class MaaCallbackAccess
{
    private const string Framework = "MaaFramework.dll";

    // The managed Tasker.Controller getter expects a locally bound managed instance.
    // A remote Agent callback instead supplies borrowed proxies through the native API.
    internal static string? ControllerInfo(IMaaContext context)
    {
        var tasker = ContextTasker(context);
        var controller = tasker == 0 ? 0 : MaaTaskerGetController(tasker);
        if (controller == 0) return null;
        var buffer = MaaStringBufferCreate();
        if (buffer == 0) return null;
        try { return MaaControllerGetInfo(controller, buffer) != 0 ? Marshal.PtrToStringUTF8(MaaStringBufferGet(buffer)) : null; }
        finally { MaaStringBufferDestroy(buffer); }
    }

    internal static bool Stopping(IMaaContext context)
    {
        var tasker = ContextTasker(context);
        return tasker == 0 || MaaTaskerStopping(tasker) != 0;
    }

    private static nint ContextTasker(IMaaContext context) => context is MaaContext callback
        ? MaaContextGetTasker(callback.Handle) : 0;

    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern nint MaaContextGetTasker(nint context);
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern nint MaaTaskerGetController(nint tasker);
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern byte MaaTaskerStopping(nint tasker);
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern byte MaaControllerGetInfo(nint controller, nint buffer);
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern nint MaaStringBufferCreate();
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern nint MaaStringBufferGet(nint buffer);
    [DllImport(Framework, CallingConvention = CallingConvention.Cdecl)] private static extern void MaaStringBufferDestroy(nint buffer);
}

internal sealed class Recognition(AbilitySession session) : IMaaCustomRecognition
{
    public string Name { get; set; } = nameof(Recognition);

    public bool Analyze<T>(T context, in AnalyzeArgs args, in AnalyzeResults results) where T : IMaaContext
    {
        try
        {
            if (args.RecognitionName == "QQFO_P81Timing")
                return results.Box.TrySetValues(0, 0, 1, 1);
            var parameter = args.RecognitionParam;
            var result = args.RecognitionName switch
            {
                "QQFO_FindClients" => session.FindClients(),
                "QQFO_FindCharacters" => Adapter.Observe(parameter, "r02_scan", () => new(true, "scanned", session.Scan()),
                    value => value.Data is List<Character> characters && characters.Any(x => x.Status == "readable")),
                "QQFO_CheckBinding" => Adapter.Observe(parameter, "r03_binding", () => session.Check(Adapter.ControllerWindow(context), false),
                    value => value.Success),
                "QQFO_GameReady" => Adapter.Observe(parameter, "r04_ready", () => session.Check(Adapter.ControllerWindow(context), true),
                    value => value.Success),
                "QQFO_P81Probe" => Adapter.Probe(args.RecognitionParam),
                "QQFO_P81Controller" => new(true, "controller_info", MaaCallbackAccess.ControllerInfo(context)),
                _ => CharacterReader.PerceptionNames.Contains(args.RecognitionName)
                    ? session.Sense(Adapter.ControllerWindow(context), args.RecognitionName, parameter)
                    : new AbilityResult(false, "unknown_ability")
            };
            var detail = Adapter.Report(args.RecognitionName, result);
            var detailWritten = results.Detail.TrySetValue(detail, false);
            var reportOnly = CharacterReader.PerceptionNames.Contains(args.RecognitionName) &&
                (args.NodeName.StartsWith("Test_R", StringComparison.Ordinal) ||
                 args.NodeName is "P82_ObserveMovement" or "P82_CheckMovementAfter");
            return (reportOnly || result.Success) && detailWritten && results.Box.TrySetValues(0, 0, 1, 1);
        }
        catch (Exception e) { Console.Error.WriteLine(e); Console.WriteLine($"info: {args.RecognitionName}：读取失败（{e.GetType().Name}）"); return false; }
    }
}

internal sealed class AgentAction(AbilitySession session) : IMaaCustomAction
{
    public string Name { get; set; } = nameof(AgentAction);

    public bool Run<T>(T context, in RunArgs args, in RunResults results) where T : IMaaContext
    {
        try
        {
            var keyword = args.ActionName == "QQFO_SelectCharacter" ? Adapter.Keyword(args.ActionParam) : "";
            var actionParam = args.ActionParam;
            var result = args.ActionName switch
            {
                "QQFO_SelectCharacter" => session.Select(characters => CharacterPicker.Select(characters, () => session.Choices(keyword),
                    () => MaaCallbackAccess.Stopping(context), Adapter.ControllerWindow(context)), keyword),
                "QQFO_BindCharacter" => session.Bind(Adapter.ControllerWindow(context)),
                "QQFO_UnbindCharacter" => session.Unbind(),
                "QQFO_P81ProbeAction" => Adapter.Probe(args.ActionParam),
                ActionFixture.Name => ActionFixture.Run(args.ActionParam, () => MaaCallbackAccess.Stopping(context)),
                "QQFO_MoveTo" => session.RunAction(Adapter.ControllerWindow(context), false,
                    () => MaaCallbackAccess.Stopping(context),
                    ctx => session.Submit(ctx.ControllerHwnd, actionParam,
                        () => MaaCallbackAccess.Stopping(context))),
                "QQFO_NavigatePlan" => NavigatePlan(context, args.NodeName, actionParam),
                _ => new AbilityResult(false, "unknown_ability")
            };
            string? scope = args.ActionName == "QQFO_MoveTo"
                ? $"[instance={session.InstanceId} hwnd={Adapter.ControllerWindow(context)}] "
                : null;
            Adapter.Report(args.ActionName, result, scope);
            return result.Success;
        }
        catch (Exception e) { Console.Error.WriteLine(e); Console.WriteLine($"info: {args.ActionName}：执行失败（{e.GetType().Name}）"); return false; }
    }

    // A8 V3 C04: a thin planning action. Pure configuration/geometry computation plus one
    // Pipeline override; it never posts a move, never polls a position and never waits.
    // Every judgement and every submission stays in Maa nodes (R03/R04/R05/R06/R08/R15/A04).
    private AbilityResult NavigatePlan<T>(T context, string nodeName, string? parameter) where T : IMaaContext
    {
        if (MaaCallbackAccess.Stopping(context)) return new(false, "navigation_cancelled");
        if (!NavigationPlanRequest.TryParse(parameter, out var request, out var parseStatus))
            return new(false, parseStatus);
        if (!NavigationConfig.TryLoad(request!.NavigationDir, out var config, out var configStatus))
            return new(false, configStatus);
        var start = ResolveStart(request, config!, Adapter.ControllerWindow(context),
            out var startStatus, out var currentMapKey);
        if (start is null || currentMapKey is null) return new(false, startStatus);

        try
        {
            var plan = NavigationPipeline.Build(config!, request, start, currentMapKey);
            // C-level verification (tools/verify_a8_navigate_agent.py): the injected
            // nodes ARE executed by Maa and the chain's failure propagates to the task.
            // Note: MaaTaskerGetLatestNode does not record recognition-failed nodes, so
            // an unbound offline run must be checked through Agent callback logs.
            if (!context.OverridePipeline(plan.PipelineJson)) return new(false, "navigation_pipeline_rejected");
            if (!context.OverrideNext(nodeName, [plan.Entry])) return new(false, "navigation_next_rejected");
            return new(true, "navigation_plan_ready", new
            {
                plan.Entry, plan.Summary, nodeCount = plan.Summary["nodes"]?.GetValue<int>() ?? 0,
                pipeline = plan.PipelineJson
            });
        }
        catch (NavigationPlanException error) { return new(false, error.Status); }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            return new(false, "navigation_plan_invalid");
        }
    }

    private NavigationPoint? ResolveStart(NavigationPlanRequest request, NavigationConfig config, long? controller,
        out string status, out string? currentMapKey)
    {
        status = "navigation_invalid_parameter";
        currentMapKey = request.FromMap;
        if (request.FromX is { } x && request.FromY is { } y)
        {
            currentMapKey ??= DefaultMapKey(config);
            if (currentMapKey is null || !config.Maps.ContainsKey(currentMapKey))
            {
                status = "navigation_map_not_found";
                return null;
            }
            status = "navigation_start_explicit";
            return new(x, y);
        }

        // No explicit start: one read-only snapshot of the bound character. This is a
        // planning input only; chain execution and all judgements remain Maa nodes.
        var position = session.Sense(controller, "QQFO_CheckPosition", "{}");
        if (!position.Success) { status = position.Status; return null; }
        var map = session.Sense(controller, "QQFO_CheckMap", "{}");
        if (!map.Success) { status = map.Status; return null; }
        try
        {
            using var positionJson = JsonDocument.Parse(JsonSerializer.Serialize(position.Data, Adapter.Json));
            var payload = positionJson.RootElement.TryGetProperty("result", out var inner) ? inner : positionJson.RootElement;
            var world = payload.GetProperty("world");
            var origin = new NavigationPoint(world.GetProperty("x").GetInt32(), world.GetProperty("y").GetInt32());
            using var mapJson = JsonDocument.Parse(JsonSerializer.Serialize(map.Data, Adapter.Json));
            var mapPayload = mapJson.RootElement.TryGetProperty("result", out var mapInner) ? mapInner : mapJson.RootElement;
            // QQFO_CheckMap reports both `resourceKey` and the live map `Name`. Maps
            // configured with a verified resource key match on it; otherwise the chain
            // judges by name, which is the only identity available for new maps.
            var resourceKey = mapPayload.TryGetProperty("resourceKey", out var rk) ? rk.GetString() : null;
            var mapName = mapPayload.TryGetProperty("name", out var nm) ? nm.GetString()
                : mapPayload.TryGetProperty("Name", out var nm2) ? nm2.GetString() : null;
            var matched = config.Maps.FirstOrDefault(entry =>
                (resourceKey is { } liveKey && entry.Value.ResourceKey is { } configured &&
                 configured.Equals(liveKey, StringComparison.OrdinalIgnoreCase)) ||
                (mapName is { } liveName && (entry.Value.Name ?? entry.Key)
                    .Equals(liveName, StringComparison.OrdinalIgnoreCase)));
            if (matched.Value is null)
            {
                status = "navigation_map_not_found";
                return null;
            }
            currentMapKey = matched.Key;
            status = "navigation_start_sensed";
            return origin;
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            status = "navigation_start_unavailable";
            return null;
        }
    }

    private static string? DefaultMapKey(NavigationConfig config)
    {
        var withStart = config.Maps.FirstOrDefault(entry => entry.Value.StartPoint is not null);
        return withStart.Value is not null ? withStart.Key : config.Maps.Keys.FirstOrDefault();
    }
}
