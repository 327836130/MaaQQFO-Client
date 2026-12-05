// ============================================================================
// P611OfflineRun.cs —— 与 P6.11 同条件的「离线真机测试」入口
//
// 这一层只负责执行流程，不实现 CT 表逻辑（逻辑全在 P611Cave.cs）。
//
// 正确的运行顺序（脚本先起，客户端后起）：
//   ① 以管理员身份启动本脚本（右键 run_p611_admin.cmd，或直接跑本 exe）
//   ② 脚本在「等待客户端」阶段只做进程枚举，不打开句柄、不写任何内存
//   ③ 你启动离线测试客户端，单开，让角色进入场景
//   ④ 脚本发现进程后自动做只读体检：Attach / assert / Role 现场解析，
//      角色没进场景就一直重试，直到全部通过或超时
//   ⑤ 体检通过后打印就绪信息，等你按 Enter 才真正安装 cave 并投放
//
// 为什么这个顺序更稳：脚本是 High IL（管理员），后启动的客户端通常是 Medium IL，
// 「高 → 低」的 OpenProcess 允许，权限天然匹配；反过来（普通脚本 + 管理员客户端）会被拒。
//
// 安全设计：
//   * 默认等待；--no-wait 才按「客户端已启动」的旧行为立即执行。
//   * 只读体检阶段绝不写目标进程一个字节。
//   * 只有同时带 --p611-run --confirm --dx N --dy N 才会安装并投放。
//   * 增量没有默认值，必须由调用方显式给出 —— 这是「具体增量与我交互」的落点。
//   * 投放前还要在控制台按一次 Enter（--yes 可跳过，但输入被重定向时必须显式给）。
//   * 安装后的任何路径都在内层 finally 里卸载并核对原始字节；Ctrl+C 不会被
//     当成「立刻杀进程」，而是先让卸载跑完，避免留下补丁把游戏搞崩。
//
// 用法（在管理员终端里跑已编译的独立 exe）：
//   MemoryStudy.exe --p611-preflight
//   MemoryStudy.exe --p611-run --dx 120 --dy 0             # 只体检，不写
//   MemoryStudy.exe --p611-run --dx 120 --dy 0 --confirm   # 体检后按 Enter 执行
//
// 可选参数：
//   --no-wait              客户端已经开好，跳过等待阶段
//   --wait-seconds N       等待客户端出现的超时秒数（默认 900，0 = 无限）
//   --ready-seconds N      等待角色进场景 / 体检通过的超时秒数（默认 300，0 = 无限）
//   --yes                  体检通过后不等 Enter（无人值守用；输入重定向时必须给）
//   --skip-layout-check    跳过两处 layout 字节指纹，仍由 assert 兜底
//
// 与 P6.11 一致：离线测试环境、单开、坐标按增量。
// State=3 只代表 CALL 返回，不等于人物真实移动；L4 仍需人工在客户端确认。
// ============================================================================

using System;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;

public static class P611OfflineRun
{
    private static volatile bool s_cancel;
    private static volatile bool s_finished;
    private static int s_ctrlC;

    public static int Run(string[] args)
    {
        bool preflight = Array.Exists(args, a => a == "--p611-preflight");
        bool run = Array.Exists(args, a => a == "--p611-run");
        bool confirm = Array.Exists(args, a => a == "--confirm");
        bool skipLayout = Array.Exists(args, a => a == "--skip-layout-check");
        bool noWait = Array.Exists(args, a => a == "--no-wait");
        bool yes = Array.Exists(args, a => a == "--yes");
        int waitSeconds = IntArg(args, "--wait-seconds") ?? 900;
        int readySeconds = IntArg(args, "--ready-seconds") ?? 300;
        int? dx = IntArg(args, "--dx");
        int? dy = IntArg(args, "--dy");

        s_cancel = false;
        s_finished = false;
        s_ctrlC = 0;
        Console.CancelKeyPress += OnCancel;

        try
        {
            Console.WriteLine("===== P6.11 离线真机测试 · 准备与执行 =====");
            Console.WriteLine("  顺序：① 管理员启动脚本 → ② 脚本等待 → ③ 你启动离线客户端并进场景");
            Console.WriteLine("        → ④ 自动只读体检 → ⑤ 按 Enter 投放");
            Console.WriteLine($"  模式：{(run ? "执行" : "只读体检")}   确认参数：{(confirm ? "已给" : "未给")}   " +
                              $"等待：{(noWait ? "跳过" : (waitSeconds == 0 ? "无限" : waitSeconds + "s"))}");

            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
            {
                bool elevated = new WindowsPrincipal(identity)
                    .IsInRole(WindowsBuiltInRole.Administrator);
                Console.WriteLine($"  脚本权限：{identity.Name}  管理员={elevated}  " +
                                  $"PID={Environment.ProcessId}");
                Console.WriteLine(elevated
                    ? "  高完整性：客户端后启动（通常 Medium）时高→低允许，权限天然匹配"
                    : "  警告：当前不是管理员；若客户端以管理员启动，OpenProcess 会被拒");
            }

            if (!preflight && !run)
            {
                Console.WriteLine("  用法：--p611-preflight | --p611-run --dx N --dy N [--confirm]");
                return 1;
            }

            var spec = new CtCaveSpec { RequireLayoutSignature = !skipLayout };
            using var session = new CtCaveSession(spec);

            // ---------- 阶段 A：只枚举进程，不打开句柄、不写内存 ----------
            int pid;
            if (noWait)
            {
                pid = CtCaveSession.FindSingleClient(spec.ModuleName, out string why);
                if (pid == 0)
                {
                    Console.WriteLine($"  FAIL  {why}");
                    return 2;
                }
                Console.WriteLine($"  客户端 pid={pid}（已启动，跳过等待）");
            }
            else
            {
                pid = WaitForClient(spec, waitSeconds);
                if (pid == 0) return s_cancel ? 130 : 2;
            }

            // ---------- 阶段 B：只读体检，角色未进场景就一直重试 ----------
            if (!WaitForReady(session, pid, readySeconds, out string readyWhy))
            {
                Console.WriteLine($"  FAIL  只读体检未就绪：{readyWhy}");
                return s_cancel ? 130 : 2;
            }

            Console.WriteLine();
            Console.WriteLine($"  pid={session.ProcessId}  base=0x{session.ModuleBase:X8}  [{session.BaseSource}]");
            Console.WriteLine($"  hook=0x{spec.HookVa(session.ModuleBase):X8}  " +
                              $"native=0x{spec.NativeVa(session.ModuleBase):X8}");
            Console.WriteLine("  PASS  assert：7 字节 epilogue、原生入口 56、N=7 且无相对分支");
            Console.WriteLine($"  PASS  Manager=0x{session.ResolvedManager:X8}  " +
                              $"Role=0x{session.ResolvedRole:X8}  虚表匹配 base+1C4220");
            Console.WriteLine($"  PASS  layout 指纹：{(skipLayout ? "已跳过" : "两处匹配 P8.1 基线")}");
            Console.WriteLine($"  当前世界坐标：({session.ResolvedX}, {session.ResolvedY})  —— 增量以此为基准");

            // ---------- 阶段 C：未确认时到此为止 ----------
            if (!run || !confirm || dx is null || dy is null)
            {
                Console.WriteLine();
                Console.WriteLine("  准备就绪，未写入任何字节。");
                if (dx is null || dy is null)
                    Console.WriteLine("  还缺坐标增量：请给 --dx N --dy N（正负整数，无默认值）");
                if (!confirm)
                    Console.WriteLine("  还缺确认：确认当前是离线测试环境后追加 --confirm 才会安装");
                Console.WriteLine("  示例：--p611-run --dx 120 --dy 0 --confirm");
                return 0;
            }

            Console.WriteLine();
            Console.WriteLine($"  即将安装 cave 并投放一次请求：dx={dx} dy={dy}");
            Console.WriteLine($"  目标点 = ({session.ResolvedX} + {dx}, {session.ResolvedY} + {dy})（触发瞬间坐标为准）");

            // 最后一道人工闸：脚本是先起来的，客户端是你后开的，
            // 所以「现在确实是离线环境、角色确实进场景了」由你按这一下 Enter 确认。
            if (!yes)
            {
                if (Console.IsInputRedirected)
                {
                    Console.WriteLine("  STOP  标准输入被重定向，无法确认投放；无人值守请显式加 --yes。");
                    Console.WriteLine("        未写入任何字节。");
                    return 0;
                }
                Console.WriteLine();
                Console.Write("  确认是离线测试环境且角色已进场景？按 Enter 开始投放（Ctrl+C 取消）：");
                Console.ReadLine();
                if (s_cancel) return 130;
            }

            // ---------- 阶段 D：安装、投放、观测、卸载 ----------
            try
            {
                CtCaveImage image = session.Enable();
                CtCaveData data = session.Data!;
                Console.WriteLine($"  cave=0x{image.CaveVa:X8}  trampoline={image.Trampoline.Length}B  " +
                                  $"code={image.Code.Length}B");
                Console.WriteLine($"  [P611_Role] 初值 = 0x{data.Role:X8}  " +
                                  $"{(data.Role == session.ResolvedRole ? "(现场解析值 OK)" : "(不匹配！)")}");
                Console.WriteLine("  PASS  [ENABLE] 安装完成（9 个符号已注册）");

                // 不投放，先看 cave 是否自然命中：P6.11 基线约 62 次/秒。
                int tick0 = data.Tick;
                Thread.Sleep(150);
                int tick1 = data.Tick;
                Console.WriteLine($"  空闲观测 Tick: {tick0} -> {tick1} (+{tick1 - tick0})  " +
                                  $"State={data.State}  Count={data.Count}");
                if (tick1 == tick0)
                    Console.WriteLine("  警告  Tick 未增长：hook 点可能不在活跃路径上，后续请求可能不被领取");

                // 投放一次：Post 顺序为 DeltaX / DeltaY / Role / State=1。
                data.Post(dx.Value, dy.Value);
                Console.WriteLine($"  已投放：DeltaX={data.DeltaX} DeltaY={data.DeltaY} State={data.State}");

                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000 && data.State != P611State.Done && !s_cancel)
                    Thread.Sleep(20);
                if (s_cancel)
                    Console.WriteLine("  收到 Ctrl+C：提前结束观测，正在收尾卸载……");

                Console.WriteLine("  ---- 证据读回 ----");
                Console.WriteLine($"  State    = {data.State}     （0 待命 / 1 待领 / 2 执行中 / 3 已返回）");
                Console.WriteLine($"  Tick     = {data.Tick}");
                Console.WriteLine($"  Count    = {data.Count}     （原生 CALL 次数）");
                Console.WriteLine($"  Point    = ({data.PointX}, {data.PointY})");
                Console.WriteLine($"  ThreadID = {data.ThreadId}");
                Console.WriteLine($"  Return   = {data.ReturnValue}");
                Console.WriteLine($"  耗时     = {sw.ElapsedMilliseconds} ms");

                bool hooked = data.Count >= 1;
                Console.WriteLine($"  {(hooked ? "PASS" : "FAIL")}  cave 领取请求并调用了原生入口");
                Console.WriteLine($"  {(data.State == P611State.Done ? "PASS" : "FAIL")}  State 走到 3（CALL 已返回）");
                Console.WriteLine($"  {(data.ThreadId != 0 ? "PASS" : "FAIL")}  fs:[24] 读到执行线程 ID");
                Console.WriteLine("  注意：State=3 不是移动成功码。请在客户端人工确认人物是否移动（P6.11 L4）。");

                if (s_cancel) return 130;
                return hooked && data.State == P611State.Done ? 0 : 3;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  FAIL  执行阶段异常：{ex.GetType().Name}: {ex.Message}");
                return 3;
            }
            finally
            {
                if (session.Installed)
                {
                    bool disabled = session.Disable();
                    Console.WriteLine($"  [DISABLE] {(disabled ? "OK" : "FAIL")}  " +
                                      $"原始字节还原 {(session.VerifyRestored() ? "OK" : "FAIL")}");
                    Console.WriteLine("  cave 按 CT 表注释保留到进程退出；建议继续观察客户端数秒。");
                }
                else
                {
                    Console.WriteLine($"  [DISABLE] 未进入 Installed；hook 点字节还原状态：" +
                                      $"{(session.VerifyRestored() ? "OK" : "需人工检查")}");
                }
                Console.WriteLine("  收尾完成，可以安全关闭窗口。");
            }
        }
        finally
        {
            s_finished = true;
            Console.CancelKeyPress -= OnCancel;
        }
    }

    /// <summary>
    /// 阶段 A：等待唯一一个客户端进程出现。
    /// 只用轻量进程名枚举做「有没有开」的判断，发现后才走完整 FindSingleClient
    /// 做唯一性确认，避免每秒全量扫 MainModule。全程不 OpenProcess、不写内存。
    /// </summary>
    private static int WaitForClient(CtCaveSpec spec, int timeoutSeconds)
    {
        string name = Path.GetFileNameWithoutExtension(spec.ModuleName);
        var sw = Stopwatch.StartNew();
        int lastBeat = -1;

        Console.WriteLine();
        Console.WriteLine("  ---- 等待离线客户端 ----");
        Console.WriteLine("  请现在启动离线测试客户端，并让角色进入场景（保持单开）。");
        Console.WriteLine("  此阶段只枚举进程：不打开句柄、不读内存、不写任何字节。");
        Console.WriteLine("  Ctrl+C 安全退出；" +
                          (timeoutSeconds == 0 ? "无限等待" : $"超时 {timeoutSeconds}s"));
        Console.WriteLine();

        while (true)
        {
            if (s_cancel) return 0;
            if (timeoutSeconds > 0 && sw.Elapsed.TotalSeconds >= timeoutSeconds)
            {
                Console.WriteLine($"  FAIL  等待客户端超时（{timeoutSeconds}s）：未发现 {name}");
                return 0;
            }

            int beat = (int)sw.Elapsed.TotalSeconds / 5;
            bool report = beat != lastBeat;
            if (report) lastBeat = beat;

            Process[] quick = Process.GetProcessesByName(name);
            int quickCount = quick.Length;
            foreach (Process p in quick) p.Dispose();

            if (quickCount > 0)
            {
                int pid = CtCaveSession.FindSingleClient(spec.ModuleName, out string why);
                if (pid != 0)
                {
                    Console.WriteLine($"  发现客户端 pid={pid}（{why}），耗时 {sw.Elapsed.TotalSeconds:F0}s");
                    return pid;
                }
                if (report)
                    Console.WriteLine($"  ... 已等 {sw.Elapsed.TotalSeconds:F0}s：{why}（不擅自挑进程，继续等）");
            }
            else if (report)
            {
                Console.WriteLine($"  ... 已等 {sw.Elapsed.TotalSeconds:F0}s：未发现 {name} 进程");
            }

            Thread.Sleep(1000);
        }
    }

    /// <summary>
    /// 阶段 B：Attach 一次成功后，反复跑 assert + Role 现场解析，
    /// 直到「角色已进场景、对象可用」。全程只读；句柄只开一次，不重开。
    /// 典型等待原因：还在登录界面 → Manager 无效；正在换图 → state_changed。
    /// </summary>
    private static bool WaitForReady(CtCaveSession session, int pid, int timeoutSeconds,
                                     out string lastWhy)
    {
        var sw = Stopwatch.StartNew();
        int lastBeat = -1;
        bool attached = false;
        lastWhy = "";

        Console.WriteLine("  ---- 只读就绪检查（等角色进场景）----");

        while (true)
        {
            if (s_cancel) { lastWhy = "用户取消"; return false; }
            if (timeoutSeconds > 0 && sw.Elapsed.TotalSeconds >= timeoutSeconds)
            {
                lastWhy = $"超时（{timeoutSeconds}s），最后原因：{lastWhy}";
                return false;
            }

            if (!attached)
            {
                attached = session.Attach(pid, out string attachWhy);
                if (!attached) lastWhy = "Attach：" + attachWhy;
            }

            if (attached)
            {
                if (!session.AssertSite(out string assertWhy))
                    lastWhy = "assert：" + assertWhy;
                else if (!session.ResolveRole(out string roleWhy))
                    lastWhy = "Role：" + roleWhy;
                else
                {
                    lastWhy = "ok";
                    Console.WriteLine($"  就绪（耗时 {sw.Elapsed.TotalSeconds:F0}s）：assert / Manager / Role / 虚表 / 坐标全部通过");
                    return true;
                }
            }

            int beat = (int)sw.Elapsed.TotalSeconds / 5;
            if (beat != lastBeat)
            {
                lastBeat = beat;
                Console.WriteLine($"  ... 已等 {sw.Elapsed.TotalSeconds:F0}s：{lastWhy}");
            }
            Thread.Sleep(1000);
        }
    }

    private static void OnCancel(object? sender, ConsoleCancelEventArgs e)
    {
        int n = Interlocked.Increment(ref s_ctrlC);
        if (s_finished) return;          // 收尾已结束，允许正常终止

        e.Cancel = true;                 // 不立刻杀进程：装了 cave 时必须先卸载
        s_cancel = true;
        Console.WriteLine(n == 1
            ? "\n  收到 Ctrl+C：正在安全收尾（若已安装 cave，会先写回原始字节）……"
            : "\n  再次 Ctrl+C：仍以收尾优先，请等窗口打印「收尾完成」后关闭。");
    }

    private static int? IntArg(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name && int.TryParse(args[i + 1], out int value))
                return value;
        return null;
    }
}


// ============================================================================
// Maa 适配入口（与旧 P611OfflineRun 独立）。不引用 MaaFramework，不读取控制台。
// 每个已绑定的 Maa Controller 建立一个对象，任务执行期间重复使用，解绑时 TryClose。
// 仅用于调用方明确授权的自有离线测试客户端；不自动枚举或切换窗口。
// ============================================================================

public enum P611MoveStatus
{
    InvalidArgument, NotReady, Busy, Cancelled, Timeout, Failed,
    NativeReturned, Arrived, AlreadyAtTarget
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
    public int? LastX { get; internal set; }
    public int? LastY { get; internal set; }
    public P611State? LastState { get; internal set; }
    public int? CallCountDelta { get; internal set; }
    public int? ThreadId { get; internal set; }
    public int? NativeReturnValue { get; internal set; }
    public bool RequestMayHaveBeenPosted { get; internal set; }
    public bool NativeReturned { get; internal set; }
    public bool Arrived => Status == P611MoveStatus.Arrived || Status == P611MoveStatus.AlreadyAtTarget;
    public long ElapsedMs { get; internal set; }
    // NativeReturned 模式只验证原生调用返回；到达模式才验证坐标。
    public bool Success => Arrived || Status == P611MoveStatus.NativeReturned;
}

public sealed class P611MaaMoveTo : IDisposable
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, P611MaaMoveTo>
        Owners = new();
    private readonly object _gate = new();
    private readonly CtCaveSpec _spec;
    private CtCaveSession? _session;
    private IntPtr _window;
    private int _pid;
    private long _startTicks;
    private bool _disposed;
    private bool _needsReview;

    public P611MaaMoveTo(bool offlineAuthorized, CtCoordinateMode coordinateMode = CtCoordinateMode.Absolute)
    {
        if (!offlineAuthorized) throw new ArgumentException("必须由调用方明确确认自有离线测试环境", nameof(offlineAuthorized));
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
        return p.StartTime.ToUniversalTime().Ticks;
    }

    private bool SameBinding(IntPtr hwnd)
    {
        try { return hwnd == _window && ResolveWindow(hwnd) == _pid && ReadIdentity(_pid) == _startTicks; }
        catch { return false; }
    }

    private void Bind(IntPtr hwnd)
    {
        int pid = ResolveWindow(hwnd);
        long startTicks = ReadIdentity(pid);
        if (_session is not null)
        {
            if (!SameBinding(hwnd)) throw new InvalidOperationException("窗口绑定已变化；请先关闭原 MoveTo 会话再创建新会话");
            return;
        }
        if (!Owners.TryAdd(pid, this))
            throw new InvalidOperationException("此客户端已经存在一个 MoveTo 会话，禁止同进程重复安装");
        var session = new CtCaveSession(_spec);
        try
        {
            if (!session.Attach(pid, out string why)) throw new InvalidOperationException(why);
            if (ResolveWindow(hwnd) != pid || ReadIdentity(pid) != startTicks)
                throw new InvalidOperationException("Attach 期间窗口或进程身份变化");
            _session = session;
            _window = hwnd;
            _pid = pid;
            _startTicks = startTicks;
        }
        catch
        {
            try { session.Dispose(); }
            finally { Owners.TryRemove(pid, out _); }
            throw;
        }
    }

    /// <summary>
    /// Maa 可直接调用的同步业务方法。x/y 在 Absolute 模式下为目标世界坐标，
    /// Relative 模式下为触发时坐标增量。timeoutMs 为整个动作的等待预算。
    /// waitForArrival=true：按世界坐标观测到达；false：仅核实原生调用返回。
    /// </summary>
    public P611MoveResult MoveTo(IntPtr hwnd, int x, int y, int timeoutMs = 10000,
        int tolerance = 0, bool waitForArrival = true, CancellationToken cancellationToken = default)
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
        bool Within(int a, int b, int c, int d) =>
            Math.Abs((long)a - c) <= tolerance && Math.Abs((long)b - d) <= tolerance;

        if (hwnd == IntPtr.Zero || timeoutMs <= 0 || tolerance < 0)
            return Finish(P611MoveStatus.InvalidArgument, "HWND、超时或坐标容差参数无效");
        if (cancellationToken.IsCancellationRequested) return Finish(P611MoveStatus.Cancelled, "动作尚未开始");
        if (!Monitor.TryEnter(_gate)) return Finish(P611MoveStatus.Busy, "同一会话正在执行其他动作");
        try
        {
            if (_disposed || _needsReview) return Finish(P611MoveStatus.Failed, "会话已关闭或存在待核查的安装/执行异常");
            Bind(hwnd);
            CtCaveSession session = _session!;
            result.ProcessId = _pid;
            if (session.Installed)
            {
                if (!session.VerifyInstalled())
                {
                    _needsReview = true;
                    return Finish(P611MoveStatus.Failed, "安装现场与当前会话不一致");
                }
                P611State state = session.Data!.State;
                if (state != P611State.Idle && state != P611State.Done)
                    return Finish(P611MoveStatus.Busy, "前次请求尚未结束，不覆盖请求槽");
            }
            else if (!session.AssertSite(out string assertReason))
                return Finish(P611MoveStatus.NotReady, assertReason);
            if (!session.ResolveRole(out string roleReason))
                return Finish(P611MoveStatus.NotReady, roleReason);
            result.StartX = result.LastX = session.ResolvedX;
            result.StartY = result.LastY = session.ResolvedY;
            if (_spec.CoordinateMode == CtCoordinateMode.Absolute)
            {
                result.TargetX = x;
                result.TargetY = y;
                if (waitForArrival && Within(session.ResolvedX, session.ResolvedY, x, y))
                    return Finish(P611MoveStatus.AlreadyAtTarget, "角色已在目标点容差内，未投放请求");
            }
            if (cancellationToken.IsCancellationRequested) return Finish(P611MoveStatus.Cancelled, "投放前取消");
            if (sw.ElapsedMilliseconds >= timeoutMs) return Finish(P611MoveStatus.Timeout, "准备阶段超时，未投放请求");
            if (!session.Installed)
            {
                try { session.Enable(); }
                catch { _needsReview = session.Installed; throw; }
            }
            if (!SameBinding(hwnd) || !session.VerifyInstalled())
                return Finish(P611MoveStatus.Failed, "投放前窗口身份或安装现场发生变化");
            if (!session.ResolveRole(out roleReason)) return Finish(P611MoveStatus.NotReady, roleReason);
            uint role = session.ResolvedRole;
            result.StartX = result.LastX = session.ResolvedX;
            result.StartY = result.LastY = session.ResolvedY;
            CtCaveData data = session.Data!;
            int count0 = data.Count;
            if (cancellationToken.IsCancellationRequested) return Finish(P611MoveStatus.Cancelled, "投放前取消");
            if (sw.ElapsedMilliseconds >= timeoutMs) return Finish(P611MoveStatus.Timeout, "投放前超时");
            result.RequestMayHaveBeenPosted = true; // 写入失败也可能产生部分副作用，不能报告未投放
            if (_spec.CoordinateMode == CtCoordinateMode.Absolute) data.PostAbsolute(x, y, role);
            else data.Post(x, y, role);

            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (cancellationToken.IsCancellationRequested)
                    return Finish(P611MoveStatus.Cancelled, "已停止等待；已投放的请求可能继续执行，不代表角色已停止移动");
                if (!SameBinding(hwnd)) return Finish(P611MoveStatus.Failed, "执行期间窗口或进程身份变化");
                result.LastState = data.State;
                result.CallCountDelta = unchecked(data.Count - count0);
                if (result.CallCountDelta > 1)
                {
                    _needsReview = true;
                    return Finish(P611MoveStatus.Failed, "请求对应的调用次数异常");
                }
                if (result.LastState == P611State.Done && result.CallCountDelta == 1)
                {
                    result.NativeReturned = true;
                    result.ThreadId = data.ThreadId;
                    result.NativeReturnValue = data.ReturnValue;
                    result.TargetX = data.PointX;
                    result.TargetY = data.PointY;
                    if (_spec.CoordinateMode == CtCoordinateMode.Absolute && (result.TargetX != x || result.TargetY != y))
                    {
                        _needsReview = true;
                        return Finish(P611MoveStatus.Failed, "实际提交目标与 Maa 目标坐标不一致");
                    }
                    if (!waitForArrival)
                        return Finish(P611MoveStatus.NativeReturned, "原生调用已返回，未验证实际到达");
                    if (session.ResolveRole(out _))
                    {
                        if (session.ResolvedRole != role)
                            return Finish(P611MoveStatus.Failed, "执行期间角色对象变化，不将新角色坐标视为到达证据");
                        result.LastX = session.ResolvedX;
                        result.LastY = session.ResolvedY;
                        if (Within(result.LastX.Value, result.LastY.Value, result.TargetX.Value, result.TargetY.Value))
                            return Finish(P611MoveStatus.Arrived, "已观测到目标世界坐标（容差内）");
                    }
                }
                int delay = (int)Math.Min(25L, Math.Max(0L, timeoutMs - sw.ElapsedMilliseconds));
                if (delay > 0) cancellationToken.WaitHandle.WaitOne(delay);
            }
            return Finish(P611MoveStatus.Timeout, result.NativeReturned ? "原生调用已返回，但未观测到达" : "等待请求完成超时；请求仍可能执行");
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
            Owners.TryRemove(_pid, out _);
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
