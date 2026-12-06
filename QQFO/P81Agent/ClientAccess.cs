using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Memory;
using Microsoft.Win32.SafeHandles;

namespace QQFO.P81;

internal sealed record ClientIdentity(int Pid, long Started, long Hwnd, string Title, string? Image, bool Valid);
internal sealed record Character(ClientIdentity Client, string Status, string? Name = null, uint? RuntimeId = null,
    uint? Level = null, uint? Profession = null, string? Map = null, uint? MapResource = null, uint? RawState = null)
{
    internal uint RoleAddress { get; init; }
    internal uint SceneGrid { get; init; }
    internal uint SceneFlags { get; init; }
    public bool Occupied { get; init; }
    public string? BindingConfiguration { get; init; }
    public bool CurrentBinding { get; init; }
}

internal static class ClientDiscovery
{
    internal static List<ClientIdentity> Find()
    {
        List<ClientIdentity> clients = [];
        Native.EnumWindows((window, _) =>
        {
            if (Native.IsWindowVisible(window) && Native.GetWindow(window, 4) == 0 &&
                TryRead(window, out var client))
                clients.Add(client);
            return true;
        }, 0);
        return clients.OrderBy(x => x.Pid).ThenBy(x => x.Hwnd).ToList();
    }

    internal static bool TryRead(nint window, out ClientIdentity client) =>
        TryRead(window, out client, path => Path.GetFileName(path).Equals("qqfo.exe", StringComparison.OrdinalIgnoreCase));

    internal static bool TryRead(nint window, out ClientIdentity client, Func<string, bool> acceptsImage)
    {
        client = null!;
        if (window == 0 || Native.GetWindowThreadProcessId(window, out var pid) == 0)
            return false;
        using var metadata = Native.OpenProcess(0x1000 | 0x100000, false, pid);
        if (metadata.IsInvalid || !Native.GetProcessTimes(metadata, out var started, out _, out _, out _))
            return false;
        var image = new StringBuilder(32768);
        var length = image.Capacity;
        if (!Native.QueryFullProcessImageName(metadata, 0, image, ref length) ||
            !acceptsImage(image.ToString()))
            return false;
        var title = new StringBuilder(512);
        Native.GetWindowText(window, title, title.Capacity);
        var valid = Native.WaitForSingleObject(metadata, 0) == 258 &&
            Native.GetWindowThreadProcessId(window, out var current) != 0 && current == pid;
        client = new((int)pid, started, window.ToInt64(), title.ToString(), image.ToString(), valid);
        return true;
    }
}

internal sealed class ReadOnlyMemory : IDisposable
{
    private readonly SafeProcessHandle _handle;
    private readonly Mem _memory;

    private ReadOnlyMemory(SafeProcessHandle handle, bool is64Bit)
    {
        _handle = handle;
        _memory = new Mem();
        _memory.mProc.Handle = handle.DangerousGetHandle();
        _memory.mProc.Is64Bit = is64Bit;
    }

    internal static ReadOnlyMemory Open(int pid, long started, bool is64Bit)
    {
        var handle = Native.OpenProcess(0x1000 | 0x10 | 0x100000, false, (uint)pid);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error);
        }
        if (!Native.GetProcessTimes(handle, out var actual, out _, out _, out _) || actual != started)
        {
            handle.Dispose();
            throw new InvalidOperationException("process_identity_changed");
        }
        return new(handle, is64Bit);
    }

    internal byte[] Read(ulong address, int size)
    {
        if (address < 0x10000 || size is < 1 or > 8192 || address > ulong.MaxValue - (uint)size)
            throw new InvalidDataException("invalid_address");
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        var result = _memory.ReadBytes(address.ToString("x", CultureInfo.InvariantCulture), size);
        return result is not null && result.Length == size ? result : throw new IOException("read_failed");
    }

    public void Dispose() => _handle.Dispose();
}

internal interface ICharacterReader : IDisposable
{
    string Module { get; }
    uint ModuleBase { get; }
    Character Sample(ClientIdentity identity);
}

internal sealed partial class CharacterReader : ICharacterReader
{
    private static readonly byte[] LookupSignature = Convert.FromHexString("568b74240885f674268b41088b510c3bc2741c8b0839b174220000750983b91c24000002750583c004ebe48b00eb0233");
    private static readonly byte[] RoleSignature = Convert.FromHexString("e87459fcff8b8e70010000");
    private static readonly Encoding Gbk = Encoding.GetEncoding(936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    private readonly ReadOnlyMemory _memory;
    private readonly ulong _base;
    public string Module { get; }
    public uint ModuleBase => unchecked((uint)_base);

    internal CharacterReader(ReadOnlyMemory memory, ulong moduleBase)
    {
        _memory = memory;
        _base = moduleBase;
        Module = "owned_reader_fixture";
    }

    internal CharacterReader(ClientIdentity target)
    {
        _memory = ReadOnlyMemory.Open(target.Pid, target.Started, false);
        try
        {
            using var process = Process.GetProcessById(target.Pid);
            var module = process.MainModule ?? throw new IOException("module_unavailable");
            _base = checked((ulong)module.BaseAddress.ToInt64());
            Module = module.FileName;
            if (module.ModuleMemorySize != 7335936 || _base > uint.MaxValue ||
                !_memory.Read(_base + 0x1e747, LookupSignature.Length).AsSpan().SequenceEqual(LookupSignature) ||
                !_memory.Read(_base + 0x58dce, RoleSignature.Length).AsSpan().SequenceEqual(RoleSignature))
                throw new InvalidDataException("unsupported_layout");
        }
        catch { _memory.Dispose(); throw; }
    }

    public Character Sample(ClientIdentity identity)
    {
        var roots = _memory.Read(_base + 0x2c9110, 8);
        var manager = U32(roots, 0) ^ U32(roots, 4);
        if (manager == 0)
            return new(identity, "scene_not_initialized");
        var scene = _memory.Read(manager + 0x12cul, 0xa8);
        var role = U32(scene, 0x44);
        var grid = U32(scene, 0);
        if (role == 0)
            return new(identity, "role_missing");
        if (grid == 0)
            return new(identity, "map_loading");
        var header = _memory.Read(grid, 28);
        if (U32(header, 0) == 0 || U32(header, 4) == 0 || U32(header, 8) == 0 || U32(header, 12) == 0)
            return new(identity, "map_loading");
        if (U32(_memory.Read(role, 4), 0) != _base + 0x1c4220)
            return new(identity, "unsupported_role_layout");
        var roleData = _memory.Read(role + 0x2274ul, 0x53c);
        var id = U32(roleData, 0);
        var name = Decode(roleData.AsSpan(0x10, 32));
        var map = Decode(scene.AsSpan(0x68, 64));
        var level = U32(_memory.Read(role + 0xd8ul, 4), 0);
        if (!_memory.Read(_base + 0x2c9110, 8).AsSpan().SequenceEqual(roots) ||
            !_memory.Read(manager + 0x12cul, 0xa8).AsSpan().SequenceEqual(scene) ||
            !_memory.Read(grid, 28).AsSpan().SequenceEqual(header) ||
            !_memory.Read(role + 0x2274ul, 0x30).AsSpan().SequenceEqual(roleData.AsSpan(0, 0x30)))
            return new(identity, "state_changed");
        if (id == 0 || name.Length == 0 || level == 0)
            return new(identity, "role_incomplete");
        if (map.Length == 0)
            return new(identity, "map_loading");
        return new Character(identity, "readable", name, id, level, U32(roleData, 0x290), map,
            U32(scene, 0x54), U32(roleData, 0x538)) { RoleAddress = role, SceneGrid = grid, SceneFlags = U32(header, 24) };
    }

    internal static uint U32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
    internal static string Decode(ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        return end < 0 ? "" : Gbk.GetString(data[..end]);
    }

    public void Dispose() => _memory.Dispose();
}

internal static class Native
{
    internal delegate bool WindowCallback(nint window, nint argument);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowCallback callback, nint argument);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] internal static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(nint window, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(nint window, StringBuilder title, int count);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] internal static extern bool GetProcessTimes(SafeProcessHandle process, out long started, out long exited, out long kernel, out long user);
    [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder name, ref int size);
}
