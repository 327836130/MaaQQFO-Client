using System;
using System.ComponentModel;

namespace QQFO.P81;

internal sealed record AbilityResult(bool Success, string Status, object? Data = null);

internal sealed class AbilitySession(Func<List<ClientIdentity>> discover, Func<ClientIdentity, ICharacterReader> openReader,
    Func<ClientIdentity, bool> sameWindow) : IDisposable
{
    internal AbilitySession() : this(ClientDiscovery.Find, client => new CharacterReader(client), SameWindow)
    {
        Leases = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaaQQFO", "character-leases"));
        _watch = new System.Threading.Timer(_ =>
        {
            lock (_gate)
            {
                if (_binding is not { } active) return;
                if (!SameWindow(active.Character.Client)) Release();
                else if (active.Actions.Count != 0) Check(active.ControllerHwnd, false);
            }
        }, null, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
    }

    private readonly object _gate = new();
    private Character? _selected;
    private GameSession? _binding;
    private readonly Dictionary<ActionLifetime, GameSession> _retiring = new();
    private bool _disposed;
    private QQFO_MoveTo? _moveTo;
    private long _roleGeneration, _sceneGeneration;
    private readonly System.Threading.Timer? _watch;
    internal CharacterLease? Leases { get; init; }
    internal string? TaskerScope { get; init; }
    internal string InstanceId { get; init; } = Environment.GetEnvironmentVariable("MFA_INSTANCE_ID") ?? "standalone";
    internal string InstanceName { get; init; } = Environment.GetEnvironmentVariable("MFA_INSTANCE_NAME") ?? "独立 Agent";

    private sealed class ActionLifetime
    {
        internal volatile bool Invalidated;
        internal int Count;
    }

    private sealed record GameSession(Guid SessionId, Character Character, long ControllerHwnd,
        ICharacterReader Reader, long RoleGeneration, long SceneGeneration, FileStream? Lease)
    {
        internal bool ScenePending { get; set; }
        internal ActionLifetime Actions { get; } = new();
    }

    internal AbilityResult FindClients()
    {
        var clients = discover();
        return new(true, clients.Count == 0 ? "no_client" : "discovered", new { count = clients.Count, clients });
    }

    internal List<Character> Scan() => discover().Select(ReadCandidate).ToList();

    private Character ReadCandidate(ClientIdentity client)
    {
        if (!client.Valid)
            return new(client, "window_invalid");
        try
        {
            using var reader = openReader(client);
            return reader.Sample(client);
        }
        catch (Win32Exception e) { return new(client, $"access_error_{e.NativeErrorCode}"); }
        catch (IOException e) { return new(client, e.Message); }
        catch (InvalidOperationException) { return new(client, "client_changed"); }
        catch (ArgumentException) { return new(client, "read_failed"); }
    }

    internal List<Character> Choices(string keyword)
    {
        var characters = Scan();
        if (keyword.Length != 0)
        {
            var exact = characters.Where(c => string.Equals(c.Name, keyword, StringComparison.OrdinalIgnoreCase)).ToList();
            characters = exact.Count != 0 ? exact : characters.Where(c => c.Name?.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true).ToList();
        }
        lock (_gate)
        {
            return characters.Select(c =>
            {
                if (_binding is { } current && SameCharacter(current.Character, c))
                    return c with { CurrentBinding = true, BindingConfiguration = InstanceName };
                if (Leases is null || c.Status != "readable") return c;
                var (occupied, owner) = Leases.Inspect(c.Client);
                return c with { Occupied = occupied, BindingConfiguration = owner?.InstanceName };
            }).ToList();
        }
    }

    internal AbilityResult Select(Func<List<Character>, Character?> picker, string keyword = "")
    {
        keyword = keyword.Trim();
        var characters = Choices(keyword);
        if (keyword.Length != 0 && characters.Count != 0 && characters.All(c => c.Occupied))
        {
            lock (_gate) _selected = null;
            return new(false, "character_occupied", characters);
        }
        var chosen = keyword.Length != 0 && characters.Count == 1 ? characters[0] :
            characters.Count == 0 && keyword.Length != 0 ? null : picker(characters);
        lock (_gate)
        {
            _selected = chosen is { Occupied: false, Status: "readable" } ? chosen : null;
            return chosen switch
            {
                { Occupied: true } => new(false, "character_occupied", chosen),
                { Status: "readable" } => new(true, "selected", chosen),
                _ when keyword.Length != 0 && characters.Count == 0 => new(false, "keyword_no_match", new { keyword }),
                _ => new(false, "cancelled")
            };
        }
    }

    internal AbilityResult Bind(long? controller)
    {
        lock (_gate)
        {
            if (_disposed) return new(false, "unbound");
            var chosen = _selected;
            if (chosen is null) return new(false, "selection_required");
            if (controller != chosen.Client.Hwnd) return new(false, "controller_window_mismatch",
                new { selectedHwnd = chosen.Client.Hwnd, controllerHwnd = controller, hint = "请在 MAA 中连接所选人物的游戏窗口" });
            if (!sameWindow(chosen.Client)) return new(false, "client_changed");
            if (_binding is { } active && SameCharacter(active.Character, chosen))
            {
                var result = Check(controller, false);
                if (result.Success) return result with { Status = "binding_reused" };
                if (_binding is not null) return result;
            }
            ICharacterReader? reader = null;
            FileStream? lease = null;
            try
            {
                reader = openReader(chosen.Client);
                var fresh = reader.Sample(chosen.Client);
                if (!SameCharacter(chosen, fresh))
                    return new(false, fresh.Status == "readable" ? "character_identity_changed" : fresh.Status, fresh);
                var id = Guid.NewGuid();
                // A replacement in the same process must wait for old action resources to drain.
                if (_binding is { } previous && SameClient(previous.Character.Client, fresh.Client)) Release();
                if ((_binding is { } current && current.Actions.Count != 0 && SameProcess(current.Character.Client, fresh.Client)) ||
                    _retiring.Values.Any(retired => SameProcess(retired.Character.Client, fresh.Client)))
                    return new(false, "character_action_draining");
                if (Leases is not null)
                {
                    var acquired = Leases.Acquire(new(InstanceId, InstanceName, TaskerScope, Environment.ProcessId, id,
                        fresh.Client, fresh.RuntimeId, fresh.Name));
                    lease = acquired.Handle;
                    if (lease is null) return new(false, "character_occupied", new { configuration = acquired.Owner?.InstanceName });
                }
                Release();
                uint moduleBase = reader.ModuleBase;
                _binding = new(id, fresh, controller.Value, reader, ++_roleGeneration, ++_sceneGeneration, lease);
                reader = null;
                lease = null;
                // cave 是绑定的附属能力；stub / 无真实客户端时安装会失败，
                // Install 已完整回滚，此时不推翻只读绑定，MoveTo 保持 move_not_ready。
                var moveTo = new QQFO_MoveTo();
                if (!moveTo.Install(new IntPtr(controller.Value), moduleBase, fresh.Client.Started, out string installWhy))
                    Console.Error.WriteLine($"MoveTo install declined: {installWhy}");
                else
                    _moveTo = moveTo;
                return Describe(_binding, "bound");
            }
            catch (Win32Exception e) { return new(false, $"access_error_{e.NativeErrorCode}"); }
            catch (IOException e) { return new(false, e.Message); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return new(false, "client_changed"); }
            finally { reader?.Dispose(); lease?.Dispose(); }
        }
    }

    internal AbilityResult Check(long? controller, bool requireReady)
    {
        lock (_gate)
        {
            if (_binding is not { } binding) return new(false, "unbound");
            if (!sameWindow(binding.Character.Client))
            {
                Release();
                return new(false, "binding_identity_changed");
            }
            if (controller != binding.ControllerHwnd) return new(false, "controller_window_mismatch");
            try
            {
                var fresh = binding.Reader.Sample(binding.Character.Client);
                if (fresh.Status != "readable")
                {
                    binding.ScenePending = true;
                    return new(false, fresh.Status, fresh);
                }
                if (!SameCharacter(binding.Character, fresh))
                {
                    Release();
                    return new(false, "character_identity_changed", fresh);
                }
                var changedScene = binding.ScenePending || binding.Character.MapResource != fresh.MapResource ||
                    binding.Character.SceneGrid != fresh.SceneGrid || binding.Character.SceneFlags != fresh.SceneFlags ||
                    binding.Character.RoleAddress != fresh.RoleAddress || binding.Character.Map != fresh.Map;
                _binding = binding = binding with { Character = fresh, SceneGeneration = changedScene ? ++_sceneGeneration : binding.SceneGeneration,
                    ScenePending = false };
                if (requireReady && (fresh.RawState != 0 || fresh.MapResource is null or 0 || string.IsNullOrEmpty(fresh.Map)))
                    return new(false, "ready_state_unconfirmed", fresh);
                return Describe(binding, requireReady ? "ready" : "binding_valid");
            }
            catch (Exception e) when (e is IOException or Win32Exception or ArgumentException)
            {
                binding.ScenePending = true;
                return new(false, "bound_read_failed");
            }
        }
    }

    internal AbilityResult RunAction(long? controller, bool requireReady, Func<bool> stopping,
        Func<SessionActionContext, AbilityResult> action)
    {
        GameSession binding;
        lock (_gate)
        {
            var validation = Check(controller, requireReady);
            if (!validation.Success || _binding is not { } current) return validation;
            binding = current;
            binding.Actions.Count++;
        }

        var context = new SessionActionContext(binding.SessionId, binding.Character, binding.ControllerHwnd,
            binding.RoleGeneration, binding.SceneGeneration, () => binding.Actions.Invalidated || stopping());
        AbilityResult result;
        bool released, invalidated;
        try
        {
            result = context.IsStopping() ? new(false, "action_cancelled") : action(context);
        }
        finally
        {
            released = context.ReleaseResources();
            lock (_gate)
            {
                invalidated = binding.Actions.Invalidated;
                if (--binding.Actions.Count == 0 && _retiring.Remove(binding.Actions, out var retired))
                {
                    if (CloseMoveTo()) retired.Lease?.Dispose();
                    else _retiring[retired.Actions] = retired;
                    Monitor.PulseAll(_gate);
                }
            }
        }
        if (!released) return new(false, "action_cleanup_failed");
        return invalidated ? new(false, "action_session_invalidated") : result;
    }

    internal AbilityResult Unbind()
    {
        lock (_gate)
        {
            Release();
            _selected = null;
            return new(true, "unbound");
        }
    }

    internal AbilityResult Sense(long? controller, string ability, string? parameter)
    {
        lock (_gate)
        {
            var check = Check(controller, false);
            if (!check.Success || _binding is not { Reader: CharacterReader reader } binding) return check;
            try
            {
                var started = System.Diagnostics.Stopwatch.GetTimestamp();
                var value = reader.Sense(binding.Character, binding.SceneGeneration, ability, parameter);
                var firstElapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMicroseconds;
                if (Adapter.BenchmarkRequested(parameter))
                {
                    var initialStatus = value.Status;
                    var statusChanges = 0;
                    CoreSmoke.MeasureSteady($"live_reader_{ability}", () =>
                    {
                        value = reader.Sense(binding.Character, binding.SceneGeneration, ability, parameter);
                        if (value.Status != initialStatus) statusChanges++;
                    }, firstElapsed);
                    Console.WriteLine($"PERF_STATUS {ability} result_changes={statusChanges}");
                }
                var after = Check(controller, false);
                if (!after.Success) return after;
                if (_binding?.SceneGeneration != binding.SceneGeneration) return new(false, "scene_changed");
                return value with { Data = new { binding.SessionId, binding.RoleGeneration, binding.SceneGeneration, result = value.Data } };
            }
            catch (System.Text.Json.JsonException) { return new(false, "invalid_parameter"); }
            catch (ArgumentException) { return new(false, "invalid_parameter"); }
            catch (OverflowException) { return new(false, "invalid_parameter"); }
            catch (IOException e) { return new(false, e.Message); }
            catch (Win32Exception e) { return new(false, $"access_error_{e.NativeErrorCode}"); }
        }
    }

    private static bool SameWindow(ClientIdentity expected) =>
        ClientDiscovery.TryRead((nint)expected.Hwnd, out var current) && current.Valid &&
        current.Pid == expected.Pid && current.Started == expected.Started;

    private static bool SameProcess(ClientIdentity a, ClientIdentity b) => a.Pid == b.Pid && a.Started == b.Started;

    private static bool SameClient(ClientIdentity a, ClientIdentity b) => SameProcess(a, b) && a.Hwnd == b.Hwnd;

    private static bool SameCharacter(Character expected, Character fresh) => SameClient(expected.Client, fresh.Client) && fresh.Status == "readable" &&
        expected.RuntimeId is not null && expected.RuntimeId == fresh.RuntimeId &&
        string.Equals(expected.Name, fresh.Name, StringComparison.Ordinal);

    private AbilityResult Describe(GameSession session, string status) => new(true, status, new
    {
        session.SessionId, session.Character, session.ControllerHwnd, session.RoleGeneration, session.SceneGeneration,
        session.Reader.Module, TaskerScope
    });

    private void Release()
    {
        if (_binding is not { } binding) return;
        _binding = null;
        binding.Actions.Invalidated = true;
        if (binding.Actions.Count != 0) _retiring[binding.Actions] = binding;
        try { binding.Reader.Dispose(); }
        finally
        {
            if (binding.Actions.Count == 0)
            {
                if (CloseMoveTo()) binding.Lease?.Dispose();
                else _retiring[binding.Actions] = binding;   // 卸载未成功：保留 lease，宁可占着也不许双装
            }
        }
    }

    private bool CloseMoveTo()
    {
        if (_moveTo is null) return true;
        if (_moveTo.TryClose(out string reason)) { _moveTo = null; return true; }
        Console.Error.WriteLine($"MoveTo close deferred: {reason}");
        return false;
    }

    /// <summary>每次动作新建轻量 executor，HWND 取本次 Controller；重量级 QQFO_MoveTo 按绑定会话复用。</summary>
    internal AbilityResult Submit(long? controller, string? parameter, Func<bool> stopping)
    {
        if (_moveTo is null || _binding is null || controller is null or 0)
            return new(false, "move_not_ready");
        var executor = new P611MoveExecutor(controller, (request, stop) =>
        {
            if (stop()) return new global::P611MoveResult
            {
                Status = global::P611MoveStatus.Cancelled, Message = "动作已停止"
            };
            return _moveTo.Submit(new IntPtr(controller.Value), request.Coordinates.X, request.Coordinates.Y);
        });
        return MoveAction.Run(executor, parameter, stopping);
    }

    // Called by the Agent host after disposal, from outside an action callback.
    internal bool WaitForActions(TimeSpan timeout)
    {
        if (timeout < TimeSpan.Zero || timeout.TotalMilliseconds > int.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(timeout));
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        lock (_gate)
        {
            if (!_disposed) throw new InvalidOperationException("Dispose the session before waiting for actions.");
            while (_retiring.Count != 0)
            {
                var remaining = timeout - System.Diagnostics.Stopwatch.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) return false;
                Monitor.Wait(_gate, remaining);
            }
            return true;
        }
    }

    public void Dispose()
    {
        _watch?.Dispose();
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _selected = null;
            Release();
        }
    }
}
