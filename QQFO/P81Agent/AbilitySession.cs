using System.ComponentModel;

namespace QQFO.P81;

internal sealed record AbilityResult(bool Success, string Status, object? Data = null);

internal sealed class AbilitySession(Func<List<ClientIdentity>> discover, Func<ClientIdentity, ICharacterReader> openReader,
    Func<ClientIdentity, bool> sameWindow) : IDisposable
{
    internal AbilitySession() : this(ClientDiscovery.Find, client => new CharacterReader(client), SameWindow) { }

    private readonly object _gate = new();
    private Character? _selected;
    private GameSession? _binding;
    private long _roleGeneration, _sceneGeneration;
    internal string? TaskerScope { get; init; }

    private sealed record GameSession(Guid SessionId, Character Character, long ControllerHwnd,
        ICharacterReader Reader, long RoleGeneration, long SceneGeneration) : IDisposable
    {
        public void Dispose() => Reader.Dispose();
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

    internal AbilityResult Select(Func<List<Character>, Character?> picker)
    {
        var characters = Scan();
        var chosen = picker(characters);
        lock (_gate)
        {
            Release();
            _selected = chosen;
            return chosen is null ? new(false, "cancelled") : new(true, "selected", chosen);
        }
    }

    internal AbilityResult Bind(long? controller)
    {
        lock (_gate)
        {
            Release();
            var chosen = _selected;
            if (chosen is null) return new(false, "selection_required");
            if (controller != chosen.Client.Hwnd) return new(false, "controller_window_mismatch");
            if (!sameWindow(chosen.Client)) return new(false, "client_changed");
            ICharacterReader? reader = null;
            try
            {
                reader = openReader(chosen.Client);
                var fresh = reader.Sample(chosen.Client);
                if (!SameCharacter(chosen, fresh))
                    return new(false, fresh.Status == "readable" ? "character_identity_changed" : fresh.Status, fresh);
                _binding = new(Guid.NewGuid(), fresh, controller.Value, reader, ++_roleGeneration, ++_sceneGeneration);
                reader = null;
                return Describe(_binding, "bound");
            }
            catch (Win32Exception e) { return new(false, $"access_error_{e.NativeErrorCode}"); }
            catch (IOException e) { return new(false, e.Message); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentException) { return new(false, "client_changed"); }
            finally { reader?.Dispose(); }
        }
    }

    internal AbilityResult Check(long? controller, bool requireReady)
    {
        lock (_gate)
        {
            if (_binding is not { } binding) return new(false, "unbound");
            if (controller != binding.ControllerHwnd || !sameWindow(binding.Character.Client))
            {
                Release();
                return new(false, "binding_identity_changed");
            }
            try
            {
                var fresh = binding.Reader.Sample(binding.Character.Client);
                if (!SameCharacter(binding.Character, fresh) || binding.Character.MapResource != fresh.MapResource ||
                    binding.Character.SceneGrid != fresh.SceneGrid)
                {
                    Release();
                    return new(false, fresh.Status == "readable" ? "character_or_scene_changed" : fresh.Status, fresh);
                }
                if (requireReady && (fresh.RawState != 0 || fresh.MapResource is null or 0 || string.IsNullOrEmpty(fresh.Map)))
                    return new(false, "ready_state_unconfirmed", fresh);
                return Describe(binding, requireReady ? "ready" : "binding_valid");
            }
            catch (Exception e) when (e is IOException or Win32Exception or ArgumentException)
            {
                Release();
                return new(false, "bound_read_failed");
            }
        }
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

    private static bool SameWindow(ClientIdentity expected) =>
        ClientDiscovery.TryRead((nint)expected.Hwnd, out var current) && current.Valid &&
        current.Pid == expected.Pid && current.Started == expected.Started;

    private static bool SameCharacter(Character expected, Character fresh) => fresh.Status == "readable" &&
        expected.RuntimeId is not null && expected.RuntimeId == fresh.RuntimeId &&
        expected.RoleAddress == fresh.RoleAddress &&
        string.Equals(expected.Name, fresh.Name, StringComparison.Ordinal);

    private AbilityResult Describe(GameSession session, string status) => new(true, status, new
    {
        session.SessionId, session.Character, session.ControllerHwnd, session.RoleGeneration, session.SceneGeneration,
        session.Reader.Module, TaskerScope
    });

    private void Release()
    {
        _binding?.Dispose();
        _binding = null;
    }

    public void Dispose() => Unbind();
}
