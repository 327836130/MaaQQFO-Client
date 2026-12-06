using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

// QQFO_MoveTo：Maa 可直接调用的移动后端。
// 不引用 MaaFramework、不读取控制台；一个绑定会话一个实例，任务期间复用，解绑时 TryClose。
// 只作用于当前绑定窗口对应的客户端进程；不自动枚举或切换窗口。

public enum P611MoveStatus
{
    InvalidArgument, NotReady, Busy, Cancelled, Failed, Submitted
}

public sealed class P611MoveResult
{
    public P611MoveStatus Status { get; internal set; }
    public string Message { get; internal set; } = "";
    public int ProcessId { get; internal set; }
    public int InputX { get; internal set; }
    public int InputY { get; internal set; }
    public int? StartX { get; internal set; }
    public int? StartY { get; internal set; }
    public int? TargetX { get; internal set; }
    public int? TargetY { get; internal set; }
    public bool RequestMayHaveBeenPosted { get; internal set; }
    public long ElapsedMs { get; internal set; }
}

public sealed class QQFO_MoveTo : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, QQFO_MoveTo>
        Owners = new();
    private readonly object _gate = new();
    private readonly CtCaveSpec _spec;
    private CtCaveSession? _session;
    private IntPtr _window;
    private int _pid;
    private long _startTicks;
    private bool _disposed;
    private bool _needsReview;
    private FileStream? _caveLock;

    public QQFO_MoveTo(CtCoordinateMode coordinateMode = CtCoordinateMode.Absolute)
    {
        if (coordinateMode != CtCoordinateMode.Absolute && coordinateMode != CtCoordinateMode.Relative)
            throw new ArgumentOutOfRangeException(nameof(coordinateMode));
        _spec = new CtCaveSpec { CoordinateMode = coordinateMode, RequireLayoutSignature = true, AutoResolveRole = true, DefaultDeltaX = 0, DefaultDeltaY = 0, DefaultRole = 0 };
    }

    public CtCoordinateMode CoordinateMode => _spec.CoordinateMode;

    // HWND 来自当前 Maa Controller 的绑定信息，不是屏幕坐标、窗口标题或 PID。
    // 不调用 FindSingleClient；窗口与进程身份在每次动作中重新核对。
    private static int ResolveWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || CtNative.GetWindowThreadProcessId(hwnd, out uint pid) == 0 ||
            pid == 0 || pid > int.MaxValue)
            throw new InvalidOperationException("Maa 未传入有效的已绑定窗口 HWND");
        return (int)pid;
    }

    private long ReadIdentity(int pid)
    {
        using Process p = Process.GetProcessById(pid);
        if (p.HasExited || !p.ProcessName.Equals(Path.GetFileNameWithoutExtension(_spec.ModuleName),
                StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("指定窗口不是预期的离线客户端进程");
        return p.StartTime.ToFileTimeUtc();
    }

    private bool SameBinding(IntPtr hwnd)
    {
        try { return hwnd == _window && ResolveWindow(hwnd) == _pid && ReadIdentity(_pid) == _startTicks; }
        catch { return false; }
    }

    /// <summary>
    /// 角色确定即安装：绑定会话创建时调用一次，后续动作只借用。
    /// 基址由上层绑定会话注入；跨进程 cave 锁先持有，安装失败则完整回滚，绝不半装。
    /// </summary>
    public bool Install(IntPtr hwnd, uint moduleBase, long started, out string reason)
    {
        if (!Monitor.TryEnter(_gate)) { reason = "动作仍在执行"; return false; }
        try
        {
            if (_session is not null) { reason = "本会话已安装"; return SameBinding(hwnd); }
            int pid;
            try { pid = ResolveWindow(hwnd); }
            catch (Exception ex) { reason = ex.Message; return false; }
            if (!CaveLock.TryAcquire(pid, started, out FileStream? handle, out reason)) return false;
            if (!Owners.TryAdd(pid, this))
            {
                handle?.Dispose();
                reason = "此客户端已经存在一个 MoveTo 会话，禁止同进程重复安装";
                return false;
            }
            var session = new CtCaveSession(_spec);
            try
            {
                if (!session.Attach(pid, moduleBase, out string why)) throw new InvalidOperationException(why);
                if (!session.AssertSite(out string assertWhy)) throw new InvalidOperationException(assertWhy);
                if (!session.ResolveRole(out string roleWhy)) throw new InvalidOperationException(roleWhy);
                session.Enable();
                _session = session;
                _window = hwnd;
                _pid = pid;
                _startTicks = started;
                _caveLock = handle;
                reason = "ok";
                return true;
            }
            catch (Exception ex)
            {
                try { if (session.Installed) session.Disable(); } catch { }
                try { session.Dispose(); } catch { }
                handle?.Dispose();
                Owners.TryRemove(new KeyValuePair<int, QQFO_MoveTo>(pid, this));
                reason = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>
    /// 目标 + 执行：一次带新 x/y 的调用事件，写完坐标后由 PostCore 最后置 State=Pending。
    /// 不等待、不观测到达；位置 / 到达 / 阈值 / 超时全部交给 QQFO_CheckPosition 复核节点。
    /// </summary>
    public P611MoveResult Submit(IntPtr hwnd, int x, int y, CancellationToken cancellationToken = default)
    {
        var result = new P611MoveResult { InputX = x, InputY = y };
        var sw = Stopwatch.StartNew();
        P611MoveResult Finish(P611MoveStatus status, string message)
        {
            result.Status = status;
            result.Message = message;
            result.ElapsedMs = sw.ElapsedMilliseconds;
            return result;
        }
        if (hwnd == IntPtr.Zero) return Finish(P611MoveStatus.InvalidArgument, "缺少已绑定窗口 HWND");
        if (cancellationToken.IsCancellationRequested) return Finish(P611MoveStatus.Cancelled, "动作尚未开始");
        if (!Monitor.TryEnter(_gate)) return Finish(P611MoveStatus.Busy, "同一会话正在执行其他动作");
        try
        {
            if (_disposed || _needsReview) return Finish(P611MoveStatus.Failed, "会话已关闭或存在待核查异常");
            if (!SameBinding(hwnd)) return Finish(P611MoveStatus.Failed, "窗口绑定与安装时不一致");
            CtCaveSession session = _session!;
            result.ProcessId = _pid;
            if (!session.Installed || !session.VerifyInstalled())
            {
                _needsReview = true;
                return Finish(P611MoveStatus.NotReady, "cave 未安装或安装现场不一致");
            }
            if (!session.ResolveRole(out string roleReason)) return Finish(P611MoveStatus.NotReady, roleReason);
            uint role = session.ResolvedRole;
            result.StartX = session.ResolvedX;
            result.StartY = session.ResolvedY;
            result.TargetX = x;
            result.TargetY = y;
            result.RequestMayHaveBeenPosted = true;
            try { session.Data!.PostAbsolute(x, y, role); }
            catch (InvalidOperationException)
            {
                result.RequestMayHaveBeenPosted = false;
                return Finish(P611MoveStatus.Busy, "请求槽不可用；未覆盖前次请求");
            }
            return Finish(P611MoveStatus.Submitted, "坐标已投放，未等待到达；由 QQFO_CheckPosition 复核");
        }
        catch (Exception ex)
        {
            if (result.RequestMayHaveBeenPosted) _needsReview = true;
            return Finish(P611MoveStatus.Failed, ex.GetType().Name + ": " + ex.Message);
        }
        finally { Monitor.Exit(_gate); }
    }

    /// <summary>
    /// Maa 解绑/关闭时调用。禁止在 Pending/Running 状态强行卸载或释放远端分配。
    /// 返回 false 时保留会话与进程所有权，可在请求结束后再次调用；不静默吞掉异常。
    /// </summary>
    public bool TryClose(out string reason)
    {
        if (!Monitor.TryEnter(_gate)) { reason = "动作仍在执行"; return false; }
        try
        {
            if (_disposed || _session is null) { _disposed = true; reason = "ok"; return true; }
            CtCaveSession session = _session;
            bool exited;
            try
            {
                using Process p = Process.GetProcessById(_pid);
                exited = p.HasExited || p.StartTime.ToUniversalTime().Ticks != _startTicks;
            }
            catch (ArgumentException) { exited = true; }
            if (!exited && session.Installed)
            {
                P611State state = session.Data!.State;
                if (state != P611State.Idle && state != P611State.Done)
                { reason = "请求尚未结束；不会强行卸载"; return false; }
                if (!session.Disable() || !session.VerifyRestored())
                { reason = "原始字节未确认还原；保留会话供核查"; return false; }
            }
            session.Dispose();
            Owners.TryRemove(new KeyValuePair<int, QQFO_MoveTo>(_pid, this));
            _caveLock?.Dispose();
            _caveLock = null;
            _session = null;
            _disposed = true;
            reason = "ok";
            return true;
        }
        catch (Exception ex) { reason = ex.Message; return false; }
        finally { Monitor.Exit(_gate); }
    }

    public void Dispose()
    {
        if (!TryClose(out string reason)) throw new InvalidOperationException("MoveTo 会话关闭失败：" + reason);
    }
}

internal static class CaveLock
{
    private static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "MaaQQFO", "character-leases");

    /// <summary>同目录、不同名：CharacterLease 的 {Pid}-{Started}.lock 会被长期占用。</summary>
    internal static bool TryAcquire(int pid, long started, out FileStream? handle, out string reason)
    {
        handle = null;
        try
        {
            Directory.CreateDirectory(Dir);
            string path = Path.Combine(Dir, $"{pid}-{started}.cave.lock");
            handle = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            handle.SetLength(0);
            byte[] owner = Encoding.UTF8.GetBytes(
                $"instance={Environment.GetEnvironmentVariable("MFA_INSTANCE_ID") ?? "standalone"} " +
                $"agent={Environment.ProcessId} pid={pid} started={started}\n");
            handle.Write(owner);
            handle.Flush();
            reason = "ok";
            return true;
        }
        catch (IOException)
        {
            handle?.Dispose();
            handle = null;
            reason = "同一游戏进程已有其他 Agent 安装 cave";
            return false;
        }
    }
}
