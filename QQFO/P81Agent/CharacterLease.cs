using System.Text.Json;

namespace QQFO.P81;

internal sealed record LeaseOwner(string InstanceId, string InstanceName, string? TaskerScope, int AgentPid,
    Guid SessionId, ClientIdentity Client, uint? RuntimeId, string? Name);

internal sealed class CharacterLease(string directory)
{
    private string LockPath(ClientIdentity client) => Path.Combine(directory, $"{client.Pid}-{client.Started}.lock");

    internal (FileStream? Handle, LeaseOwner? Owner) Acquire(LeaseOwner owner)
    {
        var path = LockPath(owner.Client);
        var handle = TryOpen(path, FileMode.Create);
        if (handle is null) return (null, ReadOwner(path));
        try
        {
            JsonSerializer.Serialize(handle, owner);
            handle.Flush();
            return (handle, null);
        }
        catch { handle.Dispose(); throw; }
    }

    internal (bool Occupied, LeaseOwner? Owner) Inspect(ClientIdentity client)
    {
        var path = LockPath(client);
        using var handle = TryOpen(path);
        return handle is null ? (true, ReadOwner(path)) : (false, null);
    }

    private FileStream? TryOpen(string path, FileMode mode = FileMode.OpenOrCreate)
    {
        Directory.CreateDirectory(directory);
        try { return new(path, mode, FileAccess.ReadWrite, FileShare.Read); }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33) { return null; }
    }

    private static LeaseOwner? ReadOwner(string path)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                return JsonSerializer.Deserialize<LeaseOwner>(input);
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                if (attempt < 5) Thread.Sleep(10);
            }
        }
        return null;
    }
}
