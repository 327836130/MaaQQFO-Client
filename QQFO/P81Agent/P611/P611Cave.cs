// ============================================================================
// P611Cave.cs —— 按「寻路脚本ct表.CT」逐行复刻 CE Auto Assemble 的完整逻辑
//
// 来源：2026.11.29-操作调查结果/寻路脚本ct表.CT（用户实际用过的表）
// 依赖：artifacts/p81-deps/build/Memory.dll 1.2.28（本机反射签名）
//       Iced 1.21.0
//       Win32 VirtualAllocEx / FlushInstructionCache（Memory.dll 未封装后者）
//
// ── 这份 CT 表最容易看错的三件事 ──────────────────────────────────────────
// 1) hook 点在「函数尾部 epilogue」，不是函数入口。
//    assert 的 7 字节 5F 5E 5B C9 C2 04 00 = pop edi/pop esi/pop ebx/leave/ret 4。
//    所以 cave 末尾不是 jmp 回 hook+N，而是「重放这 7 字节」，让 ret 4 直接
//    返回原调用者。通用框架 CodeCaveBlueprint.cs 里的 ReturnAddress = hook+N
//    是「入口 hook」的模型，与本表不同 —— 这是两套模型，别混用。
//
// 2) mov eax,1 / mov edx,2 / lock cmpxchg [State],edx 不是「把 State 写成 1」。
//    cmpxchg 语义：若 [State] == EAX(1) 则置为 EDX(2) 且 ZF=1；
//    否则 EAX ← [State] 且 ZF=0，jne 跳过。
//    即：外部请求方先把 State 写成 1（PENDING），cave 原子抢到后改成 2（RUNNING），
//    调用完成后写 3（DONE）。0=IDLE / 1=PENDING / 2=RUNNING / 3=DONE。
//
// 3) CT 表用 alloc() 自己写整块 cave，没有用 Memory.dll 的 CreateCodeCave。
//    CreateCodeCave 内置「补原指令 + 跳回 hook+N」，正好和这里的 epilogue 重放
//    冲突。所以本文件用 VirtualAllocEx 自己申请、自己写、自己算相对偏移 ——
//    这也是把 CreateCodeCave 黑盒拆开逐字节核对的那一步。
//
// ── CE 语法 → C# 的对应关系 ────────────────────────────────────────────────
//   qqfo.exe+A0C6B             → GetModuleAddressByName 取基址 + RVA（Attach 解析）
//   assert(addr, bytes)        → CtCaveSession.AssertSite()：安装前逐字节校验
//   alloc(name,4096,near)      → AllocateNear：在 hook 点附近找洞，保证 rel32 可达
//   label(name)                → X86Emitter.Label(name)，两遍链接算偏移
//   registersymbol ×9          → CtSymbolTable.Register
//   CE 地址表条目              → CtCaveData.ReadSymbol / WriteSymbol
//   [ENABLE] 末尾的 jmp        → 5 字节 E9 rel32 + NOP 补齐到 N=7
//   改写只读代码段             → VirtualProtectEx 临时 RWX，写完恢复
//   [DISABLE] 的 db 原字节    → 写回快照 + FlushInstructionCache
//   unregistersymbol ×9        → CtSymbolTable.UnregisterAll
//   保留 alloc 到进程退出      → 默认不 VirtualFreeEx，releaseCave=true 才释放
//   Auto Assemble 汇编行       → X86Emitter 里逐行对应的机器码字节
//
// 本文件只负责「按 CT 表实现」，不含任何自动测试。测试方案由调用方决定。
//
// 本文件不写死任何「游戏里的真实字节内容」以外的猜测：hook RVA、原字节、
// 原生函数 RVA、Role 偏移、数据区初值全部来自 CT 表，集中放在 CtCaveSpec。
// ============================================================================

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Iced.Intel;
using Memory;

// ---------------------------------------------------------------------------
// 1. CT 表规格：所有常量都从表里抄出来，改表只改这里
// ---------------------------------------------------------------------------

/// <summary>状态字语义，对应 CT 表 registersymbol(P611_State)。</summary>
public enum P611State
{
    Idle = 0,
    Pending = 1,   // 外部请求方写入，等待 cave 领取
    Running = 2,   // cave 用 lock cmpxchg 原子抢到
    Done = 3       // 原生调用返回后写入
}

// Maa 默认使用绝对世界坐标；原 P6.11 增量模式仍是规格默认值，保持实验兼容。
public enum CtCoordinateMode { Relative, Absolute }

public sealed class CtCaveSpec
{
    public CtCaveSpec(string moduleName = "qqfo.exe")
    {
        ModuleName = moduleName;
    }

    public string ModuleName { get; }
    public CtCoordinateMode CoordinateMode { get; init; } = CtCoordinateMode.Relative;

    // assert(qqfo.exe+A0C6B, 5F 5E 5B C9 C2 04 00)
    public uint HookRva { get; init; } = 0xA0C6B;

    /// <summary>被覆盖的 7 字节；N 由 Iced 解码后确认，不硬编码 5 或 7。</summary>
    public byte[] OriginalBytes { get; init; } =
    {
        0x5F,             // pop edi
        0x5E,             // pop esi
        0x5B,             // pop ebx
        0xC9,             // leave
        0xC2, 0x04, 0x00 // ret 0004
    };

    // assert(qqfo.exe+A0F4B, 56)：被 thiscall 的原生函数首字节必须是 push esi
    public uint NativeFunctionRva { get; init; } = 0xA0F4B;
    public byte NativeFunctionFirstByte { get; init; } = 0x56;

    // 目标对象结构体内坐标字段：mov eax,[esi+23EC] / mov eax,[esi+23F0]
    public uint RoleOffsetX { get; init; } = 0x23EC;
    public uint RoleOffsetY { get; init; } = 0x23F0;

    // 数据区初值（CT 表 dd 段）
    public int DefaultDeltaX { get; init; } = 0x78;   // 120
    public int DefaultDeltaY { get; init; } = 0;
    public uint DefaultRole { get; init; } = 0x0CF015D0;

    public int CaveSize { get; init; } = 4096;

    // ── Role 现场解析（来自 P81Agent/ClientAccess.cs 的只读路径） ──────────────
    // roots = [base+2C9110] ^ [base+2C9114] → Manager
    // Role  = [Manager+170]（ClientAccess 里是 [Manager+12C] 场景块的 +44）
    // 虚表  = [Role+0] 必须等于 base+1C4220（P6.11 实测 VTable 005C4220）
    public uint ManagerRootsRva { get; init; } = 0x2C9110;
    public uint ManagerRoleOffset { get; init; } = 0x170;
    public uint RoleVTableRva { get; init; } = 0x1C4220;

    /// <summary>
    /// P8.1 用来判定客户端布局的两处字节指纹。与 assert 的 7 字节 / 56 互补：
    /// assert 只验 hook 点，这两处验的是整体 layout 没漂移。
    /// </summary>
    public static byte[] LookupSignature { get; } =
        Convert.FromHexString("568b74240885f674268b41088b510c3bc2741c8b0839b174220000750983b91c24000002750583c004ebe48b00eb0233");
    public static byte[] RoleSignature { get; } =
        Convert.FromHexString("e87459fcff8b8e70010000");
    public uint LookupSignatureRva { get; init; } = 0x1E747;
    public uint RoleSignatureRva { get; init; } = 0x58DCE;

    /// <summary>
    /// Enable 时自动现场解析 Role 并写进 cave 数据区，覆盖 CT 表硬编码的 0CF015D0。
    /// 自有字节自检（不连游戏）要设成 false。
    /// </summary>
    public bool AutoResolveRole { get; init; } = true;

    /// <summary>版本指纹不匹配时是否拒绝安装；关掉可跳过，但 assert 仍会拦 hook 点。</summary>
    public bool RequireLayoutSignature { get; init; } = true;

    /// <summary>CT 表写的是「qqfo.exe+A0C6B」：一律按模块基址 + RVA 解析。</summary>
    public uint HookVa(uint moduleBase) => unchecked(moduleBase + HookRva);
    public uint NativeVa(uint moduleBase) => unchecked(moduleBase + NativeFunctionRva);

    /// <summary>等价 CT 表里的地址表达式，Memory.dll 的 GetCode 可直接吃。</summary>
    public string HookExpression => $"{ModuleName}+{HookRva:X}";
    public string NativeExpression => $"{ModuleName}+{NativeFunctionRva:X}";
}

/// <summary>数据区字段在 cave 内的字节偏移，等价 CE 的 registersymbol 地址表。</summary>
public sealed class CtCaveLayout
{
    public int State { get; init; }
    public int DeltaX { get; init; }
    public int DeltaY { get; init; }
    public int Role { get; init; }
    public int PointX { get; init; }
    public int PointY { get; init; }
    public int ThreadId { get; init; }
    public int Return { get; init; }
    public int Count { get; init; }
    public int Tick { get; init; }

    /// <summary>代码段结束、align 10 之后的数据区起点。</summary>
    public int DataOffset { get; init; }

    public int DataSize => Tick + 4 - DataOffset;

    /// <summary>所有字段偏移，用于 Iced 反汇编时核对 disp32 是否指回数据区。</summary>
    public IEnumerable<int> AllFieldOffsets() => new[]
    {
        State, DeltaX, DeltaY, Role, PointX, PointY,
        ThreadId, Return, Count, Tick
    };
}

// ---------------------------------------------------------------------------
// 2. X86Emitter：把 CE 的 label / 相对跳转 / 符号绝对地址变成可链接的字节流
//    CE 汇编器内部也是两遍：第一遍算 label 偏移，第二遍回填 rel32 / disp32。
// ---------------------------------------------------------------------------

internal enum FixKind
{
    /// <summary>rel32 = target - (baseVa + 指令末尾偏移)，用于 E8/E9/0F 8x。</summary>
    Rel32ToLabel,
    Rel32ToVa,
    /// <summary>disp32 / imm32 = baseVa + label 偏移 + addend，用于 [符号] / push 符号。</summary>
    Abs32Label,
    Abs32Va
}

internal readonly record struct Fixup(
    int Offset, FixKind Kind, string? Label, int Addend, uint Value);

internal sealed class X86Emitter
{
    private readonly List<byte> _bytes = new();
    private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
    private readonly List<Fixup> _fixups = new();

    public int Length => _bytes.Count;

    public void Db(params byte[] bytes) => _bytes.AddRange(bytes);

    public void Label(string name)
    {
        if (!_labels.TryAdd(name, _bytes.Count))
            throw new InvalidOperationException($"label 重复定义：{name}");
    }

    public int OffsetOf(string name) =>
        _labels.TryGetValue(name, out int off)
            ? off
            : throw new InvalidOperationException($"label 未定义：{name}");

    /// <summary>写一个 rel32 占位；指令末尾 = 当前 Offset + 4。</summary>
    public void Rel32(string label)
    {
        int off = _bytes.Count;
        Db(0, 0, 0, 0);
        _fixups.Add(new Fixup(off, FixKind.Rel32ToLabel, label, 0, 0));
    }

    public void Rel32(uint targetVa)
    {
        int off = _bytes.Count;
        Db(0, 0, 0, 0);
        _fixups.Add(new Fixup(off, FixKind.Rel32ToVa, null, 0, targetVa));
    }

    /// <summary>写 32 位绝对地址（disp32 内存操作数或 push imm32）。</summary>
    public void Abs32(string label, int addend = 0)
    {
        int off = _bytes.Count;
        Db(0, 0, 0, 0);
        _fixups.Add(new Fixup(off, FixKind.Abs32Label, label, addend, 0));
    }

    public void Abs32(uint va)
    {
        int off = _bytes.Count;
        Db(0, 0, 0, 0);
        _fixups.Add(new Fixup(off, FixKind.Abs32Va, null, 0, va));
    }

    /// <summary>把一个 uint 按小端写成 4 字节（数据区 dd）。</summary>
    public int Dd(uint value)
    {
        int off = _bytes.Count;
        Db((byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24));
        return off;
    }

    /// <summary>CE 的 align 10 是十六进制，即 16 字节对齐；用 NOP 填充。</summary>
    public void Align(int boundary)
    {
        while (_bytes.Count % boundary != 0) Db(0x90);
    }

    /// <summary>
    /// 第二遍：baseVa 是 cave 在目标进程里的真实起始 VA。
    /// 所有 label / rel32 / 绝对地址都在这里按真实地址定稿。
    /// </summary>
    public byte[] Link(uint baseVa)
    {
        byte[] result = _bytes.ToArray();

        foreach (Fixup f in _fixups)
        {
            long value;
            switch (f.Kind)
            {
                case FixKind.Rel32ToLabel:
                {
                    long target = (long)baseVa + OffsetOf(f.Label!);
                    long nextIp = (long)baseVa + f.Offset + 4;
                    value = target - nextIp;
                    break;
                }
                case FixKind.Rel32ToVa:
                {
                    long nextIp = (long)baseVa + f.Offset + 4;
                    value = (long)f.Value - nextIp;
                    break;
                }
                case FixKind.Abs32Label:
                    value = (long)baseVa + OffsetOf(f.Label!) + f.Addend;
                    break;
                case FixKind.Abs32Va:
                    value = (long)f.Value + f.Addend;
                    break;
                default:
                    throw new InvalidOperationException($"未知 fixup：{f.Kind}");
            }

            if (f.Kind is FixKind.Rel32ToLabel or FixKind.Rel32ToVa &&
                (value > int.MaxValue || value < int.MinValue))
                throw new InvalidOperationException(
                    $"rel32 越界（{value}），cave 与目标相距超过 ±2GB，32 位跳板不可达");

            if (f.Kind is FixKind.Abs32Label or FixKind.Abs32Va &&
                (value > uint.MaxValue || value < 0))
                throw new InvalidOperationException($"绝对地址越出 32 位 VA：0x{value:X}");

            uint bits = unchecked((uint)(value & 0xFFFFFFFFL));
            result[f.Offset + 0] = (byte)bits;
            result[f.Offset + 1] = (byte)(bits >> 8);
            result[f.Offset + 2] = (byte)(bits >> 16);
            result[f.Offset + 3] = (byte)(bits >> 24);
        }

        return result;
    }
}

// ---------------------------------------------------------------------------
// 3. 字节生成：CT 表 [ENABLE] 里 P611_Memory 段逐行对应的机器码
// ---------------------------------------------------------------------------

public sealed class CtCaveImage
{
    public byte[] Code { get; init; } = Array.Empty<byte>();
    public byte[] Trampoline { get; init; } = Array.Empty<byte>();
    public CtCaveLayout Layout { get; init; } = new();
    public uint CaveVa { get; init; }
    public uint HookVa { get; init; }
    public uint NativeVa { get; init; }

    /// <summary>写进 [P611_Role] 的初值：真机上是现场解析出的对象指针。</summary>
    public uint Role { get; init; }
    public int OverwriteLength { get; init; }
    public CtCoordinateMode CoordinateMode { get; init; }

    /// <summary>原始指令（重放段）在 cave 内的偏移，用于 Iced 校验 jne 目标。</summary>
    public int OriginalLabelOffset { get; init; }
}

public static class CtCaveBuilder
{
    /// <summary>
    /// 按 CT 表生成整块 cave。caveVa / hookVa / nativeVa 必须是目标进程内的真实 32 位 VA。
    /// </summary>
    public static CtCaveImage Build(
        CtCaveSpec spec, uint caveVa, uint hookVa, uint nativeVa, uint? initialRole = null)
    {
        var e = new X86Emitter();
        uint roleValue = initialRole ?? spec.DefaultRole;

        // ---- P611_Memory: 保护现场 -----------------------------------------
        e.Db(0x9C);                                  // pushfd
        e.Db(0x60);                                  // pushad

        // ---- 每次命中都计数（P6.12-C 的「Cave 空闲计数」） -----------------
        e.Db(0xF0, 0xFF, 0x05); e.Abs32("Data", 0x24); // lock inc dword ptr [P611_Tick]

        // ---- cmp esi,[P611_Role] / jne P611_Original -----------------------
        e.Db(0x3B, 0x35); e.Abs32("Data", 0x0C);    // cmp esi,[P611_Role]
        e.Db(0x0F, 0x85); e.Rel32("Original");      // jne P611_Original

        // ---- Claim one pending request：State 1 -> 2 原子领取 ---------------
        e.Db(0xB8, 0x01, 0x00, 0x00, 0x00);         // mov eax,1   （期望值，不是写入值）
        e.Db(0xBA, 0x02, 0x00, 0x00, 0x00);         // mov edx,2   （新值 RUNNING）
        e.Db(0xF0, 0x0F, 0xB1, 0x15); e.Abs32("Data", 0x00); // lock cmpxchg [P611_State],edx
        e.Db(0x0F, 0x85); e.Rel32("Original");      // jne P611_Original

        // ---- Save thread ID：32 位 TEB 的 fs:[24] = ClientId.UniqueThread ---
        e.Db(0x64, 0xA1, 0x24, 0x00, 0x00, 0x00);  // mov eax,fs:[24]
        e.Db(0xA3); e.Abs32("Data", 0x18);          // mov [P611_ThreadID],eax

        // 坐标协议由会话规格决定；原 Relative 分支保持 P6.11 字节不变。
        if (spec.CoordinateMode == CtCoordinateMode.Relative)
        {
            e.Db(0x8B, 0x86); e.Db(BytesOf(spec.RoleOffsetX));
            e.Db(0x03, 0x05); e.Abs32("Data", 0x04);
            e.Db(0xA3); e.Abs32("Data", 0x10);
            e.Db(0x8B, 0x86); e.Db(BytesOf(spec.RoleOffsetY));
            e.Db(0x03, 0x05); e.Abs32("Data", 0x08);
            e.Db(0xA3); e.Abs32("Data", 0x14);
        }
        else if (spec.CoordinateMode == CtCoordinateMode.Absolute)
        {
            // 两个参数字段在 Absolute 模式下直接表示目标世界坐标。
            // 不在外部读取当前位置再换算增量，避免请求领取前位置变化导致偏移。
            e.Db(0xA1); e.Abs32("Data", 0x04);
            e.Db(0xA3); e.Abs32("Data", 0x10);
            e.Db(0xA1); e.Abs32("Data", 0x08);
            e.Db(0xA3); e.Abs32("Data", 0x14);
        }
        else throw new ArgumentOutOfRangeException(nameof(spec.CoordinateMode));

        // ---- Preserve floating-point and SSE state --------------------------
        // fxsave 要求 16 字节对齐、512 字节空间。sub esp,210(528) 再做 16 对齐，
        // 最坏再往下 15 字节，仍剩 513 >= 512。ebp 保存原 esp 便于精确还原。
        e.Db(0x8B, 0xEC);                           // mov ebp,esp
        e.Db(0x81, 0xEC, 0x10, 0x02, 0x00, 0x00);  // sub esp,210
        e.Db(0x83, 0xE4, 0xF0);                     // and esp,FFFFFFF0
        e.Db(0x0F, 0xAE, 0x04, 0x24);               // fxsave [esp]

        // ---- 原生调用次数（P6.12-C 的「原生函数调用次数」） ----------------
        e.Db(0xF0, 0xFF, 0x05); e.Abs32("Data", 0x20); // lock inc dword ptr [P611_Count]

        // ---- Native thiscall：ecx=this，3 个参数，callee 清栈 ---------------
        e.Db(0x8B, 0xCE);                           // mov ecx,esi
        e.Db(0x6A, 0x00);                           // push 0
        e.Db(0x68); e.Abs32("Data", 0x10);          // push P611_Point（立即数 = 数据区 VA）
        e.Db(0x6A, 0x00);                           // push 0
        e.Db(0xE8); e.Rel32(nativeVa);              // call qqfo.exe+A0F4B

        e.Db(0xA3); e.Abs32("Data", 0x1C);          // mov [P611_Return],eax

        e.Db(0x0F, 0xAE, 0x0C, 0x24);               // fxrstor [esp]
        e.Db(0x8B, 0xE5);                           // mov esp,ebp

        // ---- CALL returned ---------------------------------------------------
        e.Db(0xC7, 0x05); e.Abs32("Data", 0x00);
        e.Db(0x03, 0x00, 0x00, 0x00);              // mov dword ptr [P611_State],3

        // ---- P611_Original: 恢复现场 + 重放原 epilogue -----------------------
        int originalOffset = e.Length;
        e.Label("Original");
        e.Db(0x61);                                 // popad
        e.Db(0x9D);                                 // popfd
        e.Db(spec.OriginalBytes);                  // pop edi / pop esi / pop ebx / leave / ret 0004
        // 注意：这里没有 jmp 回 hook+N。ret 0004 直接返回原调用者。

        e.Align(0x10);                              // align 10
        e.Label("Data");
        int dataOffset = e.Length;

        var layout = new CtCaveLayout
        {
            DataOffset = dataOffset,
            State = e.Dd((uint)P611State.Idle),
            DeltaX = e.Dd(unchecked((uint)spec.DefaultDeltaX)),
            DeltaY = e.Dd(unchecked((uint)spec.DefaultDeltaY)),
            Role = e.Dd(roleValue),
            PointX = e.Dd(0),
            PointY = e.Dd(0),
            ThreadId = e.Dd(0),
            Return = e.Dd(0),
            Count = e.Dd(0),
            Tick = e.Dd(0)
        };

        byte[] code = e.Link(caveVa);
        if (code.Length > spec.CaveSize)
            throw new InvalidOperationException("cave 字节超过申请大小");

        // ---- hook 点跳板：E9 rel32 + NOP 补齐到完整指令边界 N ---------------
        int n = spec.OriginalBytes.Length;
        if (n < 5) throw new InvalidOperationException("原字节不足 5 字节，放不下 E9 跳板");

        long rel = (long)caveVa - ((long)hookVa + 5);
        if (rel > int.MaxValue || rel < int.MinValue)
            throw new InvalidOperationException($"cave 与 hook 相距 {rel}，E9 rel32 不可达");

        uint jump = unchecked((uint)rel);
        var trampoline = new List<byte> { 0xE9 };
        trampoline.AddRange(BitConverter.GetBytes(jump));
        for (int i = 5; i < n; i++) trampoline.Add(0x90);

        return new CtCaveImage
        {
            Code = code,
            Trampoline = trampoline.ToArray(),
            Layout = layout,
            CaveVa = caveVa,
            HookVa = hookVa,
            NativeVa = nativeVa,
            Role = roleValue,
            OverwriteLength = n,
            CoordinateMode = spec.CoordinateMode,
            OriginalLabelOffset = originalOffset
        };
    }

    private static byte[] BytesOf(uint value) => new[]
    {
        (byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)
    };
}

// ---------------------------------------------------------------------------
// 4. Iced 验证：把「自己生成」的字节反汇编回来，逐条断言语义
//    这是本文件里 Iced 的主要角色 —— 不是摆设，是字节的正确性裁判。
// ---------------------------------------------------------------------------

public sealed class CtCaveVerification
{
    public bool Passed { get; set; } = true;
    public List<string> Checks { get; } = new();
    public List<string> Disassembly { get; } = new();
    public int InstructionCount { get; set; }

    public void Check(string name, bool ok)
    {
        Checks.Add($"{(ok ? "PASS" : "FAIL")}  {name}");
        Passed &= ok;
    }
}

public static class CtCaveVerifier
{
    /// <summary>用 Iced 解码原 epilogue，确认 N=7 且不含需要重定位的相对分支。</summary>
    public static int AnalyzeEpilogue(CtCaveSpec spec, uint hookVa, out string reason)
    {
        var decoder = Decoder.Create(32, spec.OriginalBytes, hookVa, DecoderOptions.None);
        int total = 0;
        while (total < spec.OriginalBytes.Length)
        {
            decoder.Decode(out var ins);
            if (ins.IsInvalid || ins.Length == 0)
            {
                reason = $"偏移 +0x{total:X} 不是有效指令";
                return 0;
            }

            // epilogue 里的 ret 是「返回方式」本身，不是需要重定位的相对分支。
            // 真正的风险是 E8/E9/0F8x 这类 IP 相对操作数。
            if (ins.IsCallNear || ins.IsJmpShortOrNear || ins.IsJccShortOrNear ||
                ins.IsIPRelativeMemoryOperand)
            {
                reason = $"偏移 +0x{total:X} 的 `{ins}` 含相对寻址，重放会错位";
                return 0;
            }

            total += ins.Length;
        }

        if (total != spec.OriginalBytes.Length)
        {
            reason = "原字节不是完整指令边界";
            return 0;
        }

        reason = "ok";
        return total;
    }

    /// <summary>反汇编整个代码段（到数据区为止），核对跳转目标、lock 前缀、数据区引用。</summary>
    public static CtCaveVerification Verify(CtCaveImage image)
    {
        var v = new CtCaveVerification();
        byte[] code = image.Code;
        int dataOffset = image.Layout.DataOffset;

        var decoder = Decoder.Create(32, code, image.CaveVa, DecoderOptions.None);
        var all = new List<Instruction>();
        while (decoder.IP < (ulong)(image.CaveVa + (uint)dataOffset))
        {
            ulong before = decoder.IP;
            decoder.Decode(out var ins);
            if (ins.IsInvalid || ins.Length == 0) break;
            all.Add(ins);
            v.Disassembly.Add(
                $"  +0x{(uint)(before - image.CaveVa):X3}  {ins,-32} len={ins.Length} flow={ins.FlowControl}");
            if (ins.Length == 0) break;
        }

        v.InstructionCount = all.Count;
        v.Check("Iced 能完整解码 cave 代码段", all.Count > 20);
        v.Check("末条指令落在数据区边界之前",
            all.Count > 0 && all[^1].NextIP == (ulong)(image.CaveVa + (uint)dataOffset));

        // 现场保护 / 恢复
        v.Check("首两条是 pushfd / pushad",
            code.Length >= 2 && code[0] == 0x9C && code[1] == 0x60);
        v.Check("popad / popfd 出现在 P611_Original",
            code.Length > image.OriginalLabelOffset + 1 &&
            code[image.OriginalLabelOffset] == 0x61 &&
            code[image.OriginalLabelOffset + 1] == 0x9D);

        // ret 4 是返回方式，不是 jmp 回 hook+N
        var ret = all.LastOrDefault(i => i.FlowControl == FlowControl.Return);
        v.Check("末尾以 ret 0004 返回（不是 jmp 回 hook+N）",
            !ret.IsInvalid && ret.StackPointerIncrement != 0);
        v.Check("代码段里没有无条件 jmp 回程跳板",
            !all.Any(i => i.FlowControl == FlowControl.UnconditionalBranch));

        // lock 前缀：CT 表有 3 处 lock（Tick / cmpxchg / Count）
        v.Check("存在 3 条带 lock 前缀的指令",
            all.Count(i => i.HasLockPrefix) == 3);

        // 相对跳转目标
        var calls = all.Where(i => i.FlowControl == FlowControl.Call).ToList();
        v.Check("恰好 1 条 call，且 NearBranchTarget 指向原生函数",
            calls.Count == 1 && calls[0].NearBranchTarget == image.NativeVa);

        var branches = all.Where(i => i.FlowControl == FlowControl.ConditionalBranch).ToList();
        ulong originalVa = image.CaveVa + (uint)image.OriginalLabelOffset;
        v.Check("2 条 jne 都指向 P611_Original",
            branches.Count == 2 && branches.All(i => i.NearBranchTarget == originalVa));

        // 绝对地址操作数必须全部指回数据区（等价 registersymbol 的符号解析）。
        // 注意 fs:[24] 也是 disp32（moffs32），但它指向 TEB，不是 CE 符号；
        // 所以只把「落在 cave 地址空间内」的 disp32 当成符号引用来校验。
        ulong caveLo = image.CaveVa;
        ulong caveHi = image.CaveVa + (uint)dataOffset + (uint)image.Layout.DataSize;
        bool InCave(ulong va) => va >= caveLo && va < caveHi;

        var fieldVas = image.Layout.AllFieldOffsets()
            .Select(off => (ulong)(image.CaveVa + (uint)off)).ToHashSet();
        var absRefs = all.Where(i => i.MemoryDisplSize == 4 &&
                                     i.MemoryBase == Register.None &&
                                     i.MemoryIndex == Register.None &&
                                     !i.IsIPRelativeMemoryOperand &&
                                     InCave(i.MemoryDisplacement64))
                         .ToList();
        v.Check("存在指向数据区的 disp32 绝对内存操作数", absRefs.Count >= 5);
        v.Check("所有 cave 内的 disp32 绝对地址都落在已声明的数据区字段上",
            absRefs.All(i => fieldVas.Contains(i.MemoryDisplacement64)));

        // CT 表这行单独验：32 位 TEB 的 ClientId.UniqueThread 在 fs:[24]。
        var tebRead = all.FirstOrDefault(i =>
            i.MemorySegment == Register.FS && i.MemoryDisplacement64 == 0x24);
        v.Check("mov eax,fs:[24] 读取线程 ID（TEB，非 CE 符号）",
            !tebRead.IsInvalid);

        // push imm32 / mov moffs32 这类立即数地址也必须在数据区内
        uint pointVa = image.CaveVa + (uint)image.Layout.PointX;
        var pushImm = all.FirstOrDefault(i => i.IsStackInstruction &&
                                              i.Op0Kind == OpKind.Immediate32);
        v.Check("push P611_Point 编码成 32 位立即数且地址正确",
            !pushImm.IsInvalid && pushImm.Immediate32 == pointVa);

        // 两种坐标协议都要核对，不让绝对坐标误走增量分支。
        var coordinateAdds = all.Where(i => i.Mnemonic == Mnemonic.Add &&
            i.MemoryBase == Register.None && i.MemoryIndex == Register.None &&
            (i.MemoryDisplacement64 == image.CaveVa + (uint)image.Layout.DeltaX ||
             i.MemoryDisplacement64 == image.CaveVa + (uint)image.Layout.DeltaY)).ToList();
        v.Check("坐标模式与加法指令一致", image.CoordinateMode == CtCoordinateMode.Relative
            ? coordinateAdds.Count == 2 : coordinateAdds.Count == 0);

        // FPU/SSE 保存恢复
        v.Check("fxsave / fxrstor 成对出现",
            all.Count(i => i.IsSaveRestoreInstruction) >= 2);

        // 数据区布局
        v.Check("数据区 16 字节对齐", dataOffset % 0x10 == 0);
        v.Check("数据区共 10 个字段 / 40 字节",
            image.Layout.DataSize == 40 &&
            image.Layout.AllFieldOffsets().Distinct().Count() == 10);

        // 跳板
        byte[] t = image.Trampoline;
        v.Check("跳板长度 = 原 epilogue 长度 N", t.Length == image.OverwriteLength);
        v.Check("跳板首字节是 E9，多余字节补 NOP",
            t.Length >= 5 && t[0] == 0xE9 && t.Skip(5).All(b => b == 0x90));
        int rel = BitConverter.ToInt32(t, 1);
        long target = (long)image.HookVa + 5 + rel;
        v.Check("E9 rel32 精确指向 cave 起始地址", target == image.CaveVa);

        return v;
    }
}

// ---------------------------------------------------------------------------
// 5. 数据区读写：等价 CT 表 registersymbol 之后地址表里的那些条目
// ---------------------------------------------------------------------------

public sealed class CtCaveData
{
    private readonly Mem _mem;
    private readonly CtCaveImage _image;
    private readonly CtSymbolTable? _symbols;

    public CtCaveData(Mem mem, CtCaveImage image, CtSymbolTable? symbols = null)
    {
        _mem = mem;
        _image = image;
        _symbols = symbols;
    }

    private string Expr(int offset) => $"0x{_image.CaveVa + (uint)offset:X8}";

    /// <summary>
    /// 按 registersymbol 的名字读写，等价 CT 表下方那三个地址表条目
    /// （触发状态 / X坐标增量 / Y坐标增量）。符号注销后再读会抛异常。
    /// </summary>
    public int ReadSymbol(string name) =>
        _symbols is null
            ? throw new InvalidOperationException("未绑定符号表")
            : _mem.ReadInt($"0x{_symbols.Resolve(name):X8}");

    public void WriteSymbol(string name, int value)
    {
        if (_symbols is null) throw new InvalidOperationException("未绑定符号表");
        _mem.WriteMemory($"0x{_symbols.Resolve(name):X8}", "int", value.ToString());
    }

    public int Read(int offset)
    {
        byte[]? bytes = _mem.ReadBytes(Expr(offset), 4);
        if (bytes is null || bytes.Length != 4)
            throw new IOException($"数据字段读取失败：{Expr(offset)}");
        return BinaryPrimitives.ReadInt32LittleEndian(bytes);
    }

    public void Write(int offset, int value) =>
        _mem.WriteMemory(Expr(offset), "int", value.ToString());

    public P611State State => (P611State)Read(_image.Layout.State);
    public int DeltaX => Read(_image.Layout.DeltaX);
    public int DeltaY => Read(_image.Layout.DeltaY);
    public uint Role => unchecked((uint)Read(_image.Layout.Role));
    public int PointX => Read(_image.Layout.PointX);
    public int PointY => Read(_image.Layout.PointY);
    public int ThreadId => Read(_image.Layout.ThreadId);
    public int ReturnValue => Read(_image.Layout.Return);
    public int Count => Read(_image.Layout.Count);
    public int Tick => Read(_image.Layout.Tick);

    /// <summary>
    /// 真机入口：Role 用 Enable 时现场解析出的对象指针（已写进 cave 数据区），
    /// 调用方只需要给坐标增量和执行意图，不必再查 CE。
    /// </summary>
    public void Post(int deltaX, int deltaY) => Post(deltaX, deltaY, _image.Role);

    /// <summary>显式指定 Role 的重载，留给重连 / 换角色 / 自检场景。</summary>
    public void Post(int deltaX, int deltaY, uint role)
    {
        if (_image.CoordinateMode != CtCoordinateMode.Relative)
            throw new InvalidOperationException("当前会话不是增量坐标模式");
        PostCore(deltaX, deltaY, role);
    }

    public void PostAbsolute(int x, int y, uint role)
    {
        if (_image.CoordinateMode != CtCoordinateMode.Absolute)
            throw new InvalidOperationException("当前会话不是绝对坐标模式");
        PostCore(x, y, role);
    }

    private void WriteChecked(int offset, int value)
    {
        Write(offset, value);
        if (Read(offset) != value)
            throw new IOException($"参数写入回读不一致：{Expr(offset)}");
    }

    /// <summary>
    /// 顺序固定：先写三个参数，最后才把 State 置 1。
    /// hook 点每秒命中约 60 次，触发标记提前写会让 cave 读到半成品参数。
    /// </summary>
    private void PostCore(int deltaX, int deltaY, uint role)
    {
        // 单一请求槽：禁止覆盖尚未领取或仍在执行的请求。
        P611State state = State;
        if (state != P611State.Idle && state != P611State.Done)
            throw new InvalidOperationException($"请求槽不可用：{state}");
        WriteChecked(_image.Layout.DeltaX, deltaX);
        WriteChecked(_image.Layout.DeltaY, deltaY);
        WriteChecked(_image.Layout.Role, unchecked((int)role));
        // 发布标志只写一次；不能要求立即回读等于 Pending，因为目标线程可能已领取。
        Write(_image.Layout.State, (int)P611State.Pending);
    }
}

// ---------------------------------------------------------------------------
// 6. 会话：对应 CT 表 [ENABLE] / [DISABLE] 的完整生命周期
// ---------------------------------------------------------------------------

/// <summary>
/// 等价 CE 的 registersymbol / unregistersymbol。
/// CT 表注册 9 个符号（P611_Memory 与 P611_Original 不注册）；
/// [DISABLE] 里 9 行 unregistersymbol 就是这里的 UnregisterAll()。
/// </summary>
public sealed class CtSymbolTable
{
    private readonly Dictionary<string, uint> _symbols = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, uint> Entries => _symbols;
    public int Count => _symbols.Count;

    public void Register(string name, uint va) => _symbols[name] = va;

    public uint Resolve(string name) =>
        _symbols.TryGetValue(name, out uint va)
            ? va
            : throw new KeyNotFoundException($"符号未注册或已注销：{name}");

    public void UnregisterAll() => _symbols.Clear();
}

/// <summary>Memory.dll 的 Imps 没封装 VirtualProtectEx，改写代码段必须自己来。</summary>
internal static class CtNative
{
    [DllImport("user32.dll", SetLastError = true)]
    internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool FlushInstructionCache(IntPtr process, UIntPtr address, UIntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern IntPtr VirtualAlloc(IntPtr address, UIntPtr size, uint allocationType, uint protect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool VirtualFree(IntPtr address, UIntPtr size, uint freeType);

    [DllImport("kernel32.dll", SetLastError = true)]
    internal static extern bool VirtualProtectEx(
        IntPtr hProcess, UIntPtr lpAddress, UIntPtr dwSize,
        uint flNewProtect, out uint lpflOldProtect);
}

public sealed class CtCaveSession : IDisposable
{
    private readonly CtCaveSpec _spec;
    private readonly Mem _mem = new();
    private bool _opened;
    private byte[]? _originalSnapshot;
    private bool _ownsCave;

    public CtCaveSession(CtCaveSpec spec) => _spec = spec;

    public Mem Raw => _mem;
    public CtCaveImage? Image { get; private set; }
    public CtCaveData? Data { get; private set; }
    public CtSymbolTable Symbols { get; } = new();
    public bool Installed { get; private set; }
    public uint ModuleBase { get; private set; }
    public int ProcessId { get; private set; }
    public string BaseSource { get; private set; } = "";

    /// <summary>现场解析出的 Manager / Role / 触发前坐标，全部只读取得。</summary>
    public uint ResolvedManager { get; private set; }
    public uint ResolvedRole { get; private set; }
    public int ResolvedX { get; private set; }
    public int ResolvedY { get; private set; }

    /// <summary>
    /// 单开假设：找到唯一一个 qqfo.exe。0 个或多个都明确报错，绝不随便挑一个。
    /// 多开时由调用方显式给 pid 走 Attach(pid, ...)。
    /// </summary>
    public static int FindSingleClient(string moduleName, out string reason)
    {
        string name = Path.GetFileNameWithoutExtension(moduleName);
        Process[] found = Process.GetProcessesByName(name);
        try
        {
            if (found.Length == 0)
            {
                // 进程名与 exe 名不一致时，再按可执行文件名扫一遍（P8.1 也是按文件名认客户端）。
                var byImage = new List<int>();
                foreach (Process p in Process.GetProcesses())
                {
                    try
                    {
                        string? file = p.MainModule?.FileName;
                        if (file is not null &&
                            Path.GetFileName(file).Equals(moduleName, StringComparison.OrdinalIgnoreCase))
                            byImage.Add(p.Id);
                    }
                    catch { /* 受保护进程读不到 MainModule，跳过 */ }
                    finally { p.Dispose(); }
                }

                if (byImage.Count == 1)
                {
                    reason = "ok（按可执行文件名匹配）";
                    return byImage[0];
                }
                if (byImage.Count > 1)
                {
                    reason = $"按 exe 文件名找到 {byImage.Count} 个 {moduleName}（pid: " +
                             string.Join(", ", byImage) + "），单开假设不成立，请显式指定 pid";
                    return 0;
                }

                reason = $"未发现 {name} 进程：请先启动离线测试客户端";
                return 0;
            }
            if (found.Length > 1)
            {
                reason = $"检测到 {found.Length} 个 {name}（pid: " +
                         string.Join(", ", found.Select(p => p.Id)) +
                         "），单开假设不成立，请显式指定 pid";
                return 0;
            }
            reason = "ok";
            return found[0].Id;
        }
        finally
        {
            foreach (Process p in found) p.Dispose();
        }
    }

    /// <summary>无参 Attach：单开自动发现 + 自动取基址，真机测试的默认入口。</summary>
    public bool Attach(out string reason)
    {
        int pid = FindSingleClient(_spec.ModuleName, out reason);
        return pid != 0 && Attach(pid, out reason);
    }

    /// <summary>
    /// CT 表地址写成「qqfo.exe+A0C6B」：按模块名取真实基址，再叠加 RVA。
    /// WOW64 下 GetModuleAddressByName 可能枚举不到 32 位主模块，
    /// 因此回退到 P8.1 用过的 Process.MainModule.BaseAddress；两者都失败才报错，
    /// 不擅自回退到硬编码 0x00400000 —— assert 才是基址的最终判据。
    /// </summary>
    public bool Attach(int pid, out string reason)
    {
        if (_opened) { reason = "当前会话已 Attach"; return false; }
        ProcessId = pid;
        _opened = _mem.OpenProcess(pid, out reason);
        if (!_opened)
        {
            reason = $"OpenProcess 失败（{reason}）。检查：两边是否同一用户、" +
                     "完整性级别是否匹配（Agent 普通权限而游戏以管理员启动会被拒）、" +
                     "目标是否有保护驱动";
            return false;
        }

        long raw = 0;
        try
        {
            IntPtr baseAddr = _mem.GetModuleAddressByName(_spec.ModuleName);
            if (baseAddr != IntPtr.Zero)
            {
                raw = baseAddr.ToInt64();
                BaseSource = "Memory.dll GetModuleAddressByName";
            }
        }
        catch { /* 枚举失败走下一层 */ }

        if (raw <= 0 || raw > uint.MaxValue)
        {
            try
            {
                using Process proc = Process.GetProcessById(pid);
                ProcessModule? main = proc.MainModule;
                if (main is not null)
                {
                    raw = main.BaseAddress.ToInt64();
                    BaseSource = "Process.MainModule.BaseAddress";
                }
            }
            catch { /* 仍然失败则明确报错 */ }
        }

        if (raw <= 0 || raw > uint.MaxValue)
        {
            reason = "取不到 32 位模块基址";
            _mem.CloseProcess();
            _opened = false;
            return false;
        }

        ModuleBase = unchecked((uint)raw);
        reason = "ok";
        return true;
    }

    /// <summary>已知模块基址时直接指定（例如外部已经算好 / 重连后复用同一基址）。</summary>
    public bool Attach(int pid, uint moduleBase, out string reason)
    {
        _opened = _mem.OpenProcess(pid, out reason);
        ProcessId = pid;
        ModuleBase = moduleBase;
        BaseSource = "调用方显式指定";
        return _opened;
    }

    private static uint U32(byte[] data, int off) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(off, 4));
    private static int I32(byte[] data, int off) => unchecked((int)U32(data, off));

    /// <summary>
    /// 现场解析 Role，取代 CT 表硬编码的 dd 0CF015D0。
    /// 路径与 P81Agent/ClientAccess.cs 一致：
    ///   roots   = [base+2C9110] 8 字节
    ///   manager = roots[0..4] XOR roots[4..8]
    ///   role    = [manager+170]         （ClientAccess 里是场景块 +12C 的 +44）
    /// 校验：manager / role 非空、Role 虚表 == base+1C4220、两处 layout 指纹、
    ///       以及重读一次防对象换代或快照撕裂。
    /// 全程只读，不改目标进程一个字节。
    /// </summary>
    public bool ResolveRole(out string reason)
    {
        if (!_opened) { reason = "尚未 Attach 目标进程"; return false; }

        uint b = ModuleBase;
        byte[]? roots = Read(unchecked(b + _spec.ManagerRootsRva), 8);
        if (roots is null || roots.Length != 8)
        {
            reason = $"读 base+{_spec.ManagerRootsRva:X} 的 8 字节编码根失败";
            return false;
        }

        uint manager = U32(roots, 0) ^ U32(roots, 4);
        if (manager < 0x10000)
        {
            reason = $"Manager=0x{manager:X8} 无效（场景未初始化 / 还在登录界面？）";
            return false;
        }

        byte[]? roleWord = Read(unchecked(manager + _spec.ManagerRoleOffset), 4);
        if (roleWord is null || roleWord.Length != 4)
        {
            reason = $"读 Manager+{_spec.ManagerRoleOffset:X} 失败";
            return false;
        }
        uint role = U32(roleWord, 0);
        if (role < 0x10000)
        {
            reason = "Role 指针为空（角色未载入 / 正在换图）";
            return false;
        }

        byte[]? vtable = Read(role, 4);
        uint expectedVTable = unchecked(b + _spec.RoleVTableRva);
        if (vtable is null || vtable.Length != 4 || U32(vtable, 0) != expectedVTable)
        {
            uint actual = vtable is { Length: >= 4 } ? U32(vtable, 0) : 0;
            reason = $"Role 虚表 0x{actual:X8} != 期望 0x{expectedVTable:X8}（版本漂移或对象换代）";
            return false;
        }

        if (_spec.RequireLayoutSignature)
        {
            byte[]? sig1 = Read(unchecked(b + _spec.LookupSignatureRva), CtCaveSpec.LookupSignature.Length);
            byte[]? sig2 = Read(unchecked(b + _spec.RoleSignatureRva), CtCaveSpec.RoleSignature.Length);
            if (sig1 is null || !sig1.AsSpan().SequenceEqual(CtCaveSpec.LookupSignature) ||
                sig2 is null || !sig2.AsSpan().SequenceEqual(CtCaveSpec.RoleSignature))
            {
                reason = "unsupported_layout：两处字节指纹与 P8.1 基线不一致；" +
                         "确认客户端版本，或把 RequireLayoutSignature 设为 false 后仍由 assert 兜底";
                return false;
            }
        }

        byte[]? coords = Read(unchecked(role + _spec.RoleOffsetX), 8);
        if (coords is null || coords.Length != 8)
        {
            reason = $"读 Role+{_spec.RoleOffsetX:X} 的世界坐标失败";
            return false;
        }

        // 防撕裂：解析完成后重读锚点，期间换图 / 换角色一律要求重试。
        byte[]? roots2 = Read(unchecked(b + _spec.ManagerRootsRva), 8);
        byte[]? roleWord2 = Read(unchecked(manager + _spec.ManagerRoleOffset), 4);
        if (roots2 is null || !roots2.AsSpan().SequenceEqual(roots) ||
            roleWord2 is null || !roleWord2.AsSpan().SequenceEqual(roleWord))
        {
            reason = "state_changed：解析期间对象换代或快照撕裂，请重试";
            return false;
        }

        ResolvedManager = manager;
        ResolvedRole = role;
        ResolvedX = I32(coords, 0);
        ResolvedY = I32(coords, 4);
        reason = "ok";
        return true;
    }

    private byte[]? Read(uint va, int length) =>
        _mem.ReadBytes($"0x{va:X8}", length);

    private bool Write(uint va, byte[] bytes)
    {
        _mem.WriteBytes(new UIntPtr(va), bytes);
        byte[]? back = Read(va, bytes.Length);
        return back is not null && back.AsSpan().SequenceEqual(bytes);
    }

    /// <summary>
    /// 目标代码段通常是 PAGE_EXECUTE_READ，WriteProcessMemory 会被拒。
    /// 临时改成 RWX 写字节，再恢复原保护 —— CE 的 Auto Assemble 内部也是这么做的。
    /// </summary>
    private bool WriteCode(uint va, byte[] bytes)
    {
        IntPtr h = _mem.mProc.Handle;
        bool changed = CtNative.VirtualProtectEx(
            h, new UIntPtr(va), new UIntPtr((uint)bytes.Length),
            0x40 /* PAGE_EXECUTE_READWRITE */, out uint oldProtect);
        if (!changed) return false;
        try
        {
            return Write(va, bytes);
        }
        finally
        {
            if (!CtNative.VirtualProtectEx(h, new UIntPtr(va),
                    new UIntPtr((uint)bytes.Length), oldProtect, out _))
                throw new IOException("代码页保护属性恢复失败");
        }
    }

    /// <summary>
    /// 等价 alloc(P611_Memory,4096,qqfo.exe+A0C6B) 的第三个参数：
    /// 在 hook 点附近找空闲区，保证 5 字节 E9 rel32 与 cave 内 E8 rel32 都可达。
    /// 不直接传 UIntPtr.Zero 让系统随便挑，是 CT 表 near 语义的要求。
    /// </summary>
    private uint AllocateNear(uint near, int size)
    {
        const uint step = 0x10000;
        const long maxDistance = 0x70000000L;   // 留余量，远小于 int.MaxValue
        IntPtr h = _mem.mProc.Handle;

        for (int i = 1; i <= 2048; i++)
        {
            foreach (long candidate in new[]
                     {
                         (long)near + (long)i * step,
                         (long)near - (long)i * step
                     })
            {
                if (candidate <= 0 || candidate > uint.MaxValue) continue;
                if (Math.Abs(candidate - near) > maxDistance) continue;

                UIntPtr p = Imps.VirtualAllocEx(
                    h, new UIntPtr((uint)candidate), (uint)size,
                    0x3000 /* MEM_COMMIT|MEM_RESERVE */,
                    0x40 /* PAGE_EXECUTE_READWRITE */);
                if (p == UIntPtr.Zero) continue;

                ulong raw = p.ToUInt64();
                if (raw > uint.MaxValue || Math.Abs((long)raw - near) > maxDistance)
                {
                    Imps.VirtualFreeEx(h, p, UIntPtr.Zero, 0x8000);
                    continue;
                }
                return unchecked((uint)raw);
            }
        }

        throw new IOException(
            $"在 0x{near:X8} 附近找不到可放 cave 的空闲区（±0x{maxDistance:X}）");
    }

    /// <summary>[ENABLE] 里 9 行 registersymbol。</summary>
    private void RegisterSymbols(CtCaveImage image)
    {
        CtCaveLayout l = image.Layout;
        void Reg(string name, int off) =>
            Symbols.Register(name, unchecked(image.CaveVa + (uint)off));

        Reg("P611_State", l.State);
        Reg("P611_DeltaX", l.DeltaX);
        Reg("P611_DeltaY", l.DeltaY);
        Reg("P611_Role", l.Role);
        Reg("P611_Point", l.PointX);
        Reg("P611_ThreadID", l.ThreadId);
        Reg("P611_Return", l.Return);
        Reg("P611_Count", l.Count);
        Reg("P611_Tick", l.Tick);
    }

    private void Flush(uint va, int length)
    {
        if (!CtNative.FlushInstructionCache(_mem.mProc.Handle, new UIntPtr(va), new UIntPtr((uint)length)))
            throw new IOException("FlushInstructionCache 失败");
    }

    /// <summary>等价 CT 表两行 assert：hook 点 7 字节 + 原生函数首字节 56。</summary>
    public bool AssertSite(out string reason)
    {
        if (!_opened || ModuleBase == 0) { reason = "尚未 Attach"; return false; }
        uint hookVa = _spec.HookVa(ModuleBase);
        uint nativeVa = _spec.NativeVa(ModuleBase);

        byte[]? atHook = Read(hookVa, _spec.OriginalBytes.Length);
        if (atHook is null || !atHook.AsSpan().SequenceEqual(_spec.OriginalBytes))
        {
            reason = $"assert(0x{hookVa:X8}, 原字节) 失败：版本漂移或已安装";
            return false;
        }

        byte[]? atNative = Read(nativeVa, 1);
        if (atNative is null || atNative[0] != _spec.NativeFunctionFirstByte)
        {
            reason = $"assert(0x{nativeVa:X8}, 56) 失败：原生函数首字节不是 push esi";
            return false;
        }

        int n = CtCaveVerifier.AnalyzeEpilogue(_spec, hookVa, out string why);
        if (n != _spec.OriginalBytes.Length)
        {
            reason = $"Iced 分析 epilogue 失败：{why}";
            return false;
        }

        reason = "ok";
        return true;
    }

    /// <summary>
    /// 等价 [ENABLE]：申请 cave → 写自定义逻辑 → 改写 hook 点 → 清指令缓存。
    /// forcedCaveVa：调用方已在目标进程备好可执行的 32 位内存时直接复用；
    /// 留空则按 CT 表 alloc(..., near) 的语义自己在 hook 点附近申请。
    /// </summary>
    public CtCaveImage Enable(uint? forcedCaveVa = null)
    {
        if (Installed) throw new InvalidOperationException("已安装，不能重复 Enable");
        if (!AssertSite(out string reason))
            throw new InvalidOperationException(reason);

        // 现场解析 Role，覆盖 CT 表硬编码的 0CF015D0。只读，失败就不安装。
        uint role = _spec.DefaultRole;
        if (_spec.AutoResolveRole)
        {
            if (!ResolveRole(out string roleReason))
                throw new InvalidOperationException("Role 现场解析失败：" + roleReason);
            role = ResolvedRole;
        }

        uint hookVa = _spec.HookVa(ModuleBase);
        uint nativeVa = _spec.NativeVa(ModuleBase);

        _originalSnapshot = Read(hookVa, _spec.OriginalBytes.Length)
            ?? throw new IOException("无法快照 hook 点原始字节");

        uint caveVa;
        if (forcedCaveVa is uint forced)
        {
            // 调用方已在目标进程里备好一块可执行的 32 位内存时直接复用。
            caveVa = forced;
            _ownsCave = false;
        }
        else
        {
            // CT 表 alloc(..., near=qqfo.exe+A0C6B)：必须在 hook 点附近找洞。
            caveVa = AllocateNear(hookVa, _spec.CaveSize);
            _ownsCave = true;
        }

        CtCaveImage image;
        try
        {
            image = CtCaveBuilder.Build(_spec, caveVa, hookVa, nativeVa, role);
            CtCaveVerification verification = CtCaveVerifier.Verify(image);
            if (!verification.Passed)
                throw new InvalidOperationException("Cave 字节验证失败：" + string.Join("; ", verification.Checks));
            if (!Write(caveVa, image.Code))
                throw new IOException("写 cave 字节失败");
            Flush(caveVa, image.Code.Length);
            if (!AssertSite(out string finalReason))
                throw new InvalidOperationException("安装前再次校验失败：" + finalReason);
        }
        catch
        {
            // 尚未触碰 hook，无目标线程可经本会话进入此分配。仅释放自己申请的空间。
            if (_ownsCave)
                Imps.VirtualFreeEx(_mem.mProc.Handle, new UIntPtr(caveVa), UIntPtr.Zero, 0x8000);
            throw;
        }

        // 在尝试改写之前记录现场；写入失败不能被当作“从未修改”。
        RegisterSymbols(image);
        Image = image;
        Data = new CtCaveData(_mem, image, Symbols);
        Installed = true;
        if (!WriteCode(hookVa, image.Trampoline))
            throw new IOException("写 hook 点跳板失败，需核对现场后收尾");
        Flush(hookVa, image.Trampoline.Length);
        return image;
    }

    /// <summary>
    /// 等价 [DISABLE]：写回 7 字节原指令 + 清缓存。
    /// CT 表注释「Intentionally retain allocation until process exit」，
    /// 所以默认不释放 cave；releaseCave=true 才 VirtualFreeEx。
    /// </summary>
    public bool Disable(bool releaseCave = false)
    {
        if (!Installed) throw new InvalidOperationException("未安装，不能 Disable");
        if (_originalSnapshot is null || Image is null)
            throw new InvalidOperationException("缺少原始字节快照");

        uint hookVa = _spec.HookVa(ModuleBase);
        byte[]? current = Read(hookVa, _originalSnapshot.Length);
        if (current is null) return false;
        if (!current.AsSpan().SequenceEqual(_originalSnapshot))
        {
            // 不覆盖无法识别的第三方改动或不完整跳板。
            if (!current.AsSpan().SequenceEqual(Image.Trampoline)) return false;
            if (!WriteCode(hookVa, _originalSnapshot)) return false;
        }
        Flush(hookVa, _originalSnapshot.Length);
        if (!VerifyRestored()) return false;

        // [DISABLE] 里那 9 行 unregistersymbol。符号失效后再谈释放。
        Symbols.UnregisterAll();

        if (releaseCave && _ownsCave)
            Imps.VirtualFreeEx(_mem.mProc.Handle, new UIntPtr(Image.CaveVa),
                UIntPtr.Zero, 0x8000 /* MEM_RELEASE */);

        Installed = false;
        return true;
    }

    public bool VerifyInstalled()
    {
        if (!Installed || Image is null) return false;
        byte[]? now = Read(Image.HookVa, Image.Trampoline.Length);
        return now is not null && now.AsSpan().SequenceEqual(Image.Trampoline);
    }

    /// <summary>逐字节核对 [DISABLE] 是否真的把现场还原了。</summary>
    public bool VerifyRestored()
    {
        uint hookVa = _spec.HookVa(ModuleBase);
        byte[]? now = Read(hookVa, _spec.OriginalBytes.Length);
        return now is not null && now.AsSpan().SequenceEqual(_spec.OriginalBytes);
    }

    public void Dispose()
    {
        if (_opened) _mem.CloseProcess();
        _opened = false;
    }
}

// ---------------------------------------------------------------------------
// 7. 可选自检（默认不运行）
//    测试方案由调用方决定，这一节只是把「字节 / 流程」自检代码留在旁边，
//    Program.cs 不调用它。需要时在入口加一行 P611CaveDemo.Run() 即可。
//    它只读写自身进程的低 32 位缓冲区，不碰 qqfo.exe，不执行 32 位代码。
// ---------------------------------------------------------------------------

public static class P611CaveDemo
{
    public static bool Run()
    {
        Console.WriteLine("\n===== CT 表逻辑复刻 Demo（Memory.dll + Iced） =====");
        bool passed = true;

        void Check(string name, bool ok)
        {
            Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}");
            passed &= ok;
        }

        // 自身进程里申请两块低 32 位地址：一块模拟 hook 点，一块模拟 alloc 出的 cave。
        IntPtr hookBuf = IntPtr.Zero, caveBuf = IntPtr.Zero;
        for (uint start = 0x20000000; start < 0x60000000 && hookBuf == IntPtr.Zero; start += 0x10000000)
        {
            hookBuf = CtNative.VirtualAlloc(new IntPtr(start), new UIntPtr(64), 0x3000, 0x04);
            caveBuf = CtNative.VirtualAlloc(new IntPtr(start + 0x01000000), new UIntPtr(4096), 0x3000, 0x04);
            if (hookBuf == IntPtr.Zero || caveBuf == IntPtr.Zero)
            {
                if (hookBuf != IntPtr.Zero) CtNative.VirtualFree(hookBuf, UIntPtr.Zero, 0x8000);
                if (caveBuf != IntPtr.Zero) CtNative.VirtualFree(caveBuf, UIntPtr.Zero, 0x8000);
                hookBuf = caveBuf = IntPtr.Zero;
            }
        }

        if (hookBuf == IntPtr.Zero)
        {
            Console.WriteLine("  SKIP  无法申请 32 位可寻址缓冲区");
            return false;
        }

        // 把 CT 表里的 RVA 换算成这块模拟内存里的 VA，规格本身保持不变。
        uint fakeBase = unchecked((uint)hookBuf.ToInt64()) - 0xA0C6B;
        uint hookVa = unchecked((uint)hookBuf.ToInt64());
        uint nativeVa = fakeBase + 0xA0F4B;
        uint caveVa = unchecked((uint)caveBuf.ToInt64());

        // 字节自检不连游戏：不做 Role 现场解析，也不验客户端 layout 指纹。
        var spec = new CtCaveSpec("owned_fixture")
        {
            AutoResolveRole = false,
            RequireLayoutSignature = false
        };

        using var session = new CtCaveSession(spec);
        try
        {
            Check("Mem.OpenProcess(自身 PID)",
                session.Attach(Process.GetCurrentProcess().Id, fakeBase, out string reason) ||
                PrintReason(reason));

            // 铺好 assert 需要的两处字节：7 字节 epilogue + 原生函数首字节 56
            Check("写入模拟 epilogue 字节",
                WriteRaw(session, hookVa, spec.OriginalBytes));
            Check("写入模拟原生函数首字节 56",
                WriteRaw(session, nativeVa, new byte[] { spec.NativeFunctionFirstByte }));

            // [ENABLE] 之前的 assert
            bool asserted = session.AssertSite(out string why);
            Check("assert 两处字节通过", asserted);
            if (!asserted) Console.WriteLine($"        {why}");

            int n = CtCaveVerifier.AnalyzeEpilogue(spec, hookVa, out string whyN);
            Check("Iced 解码 epilogue 得 N=7（5 条完整指令）", n == 7);
            if (n != 7) Console.WriteLine($"        {whyN}");

            // 生成 + Iced 逐条验证
            CtCaveImage image = CtCaveBuilder.Build(spec, caveVa, hookVa, nativeVa);
            Console.WriteLine($"  cave={image.CaveVa:X8}  hook={image.HookVa:X8}  native={image.NativeVa:X8}");
            Console.WriteLine($"  code={image.Code.Length}B  data@{image.Layout.DataOffset:X3}  trampoline={image.Trampoline.Length}B");

            CtCaveVerification v = CtCaveVerifier.Verify(image);
            foreach (string line in v.Checks) Console.WriteLine("  " + line);
            Check($"Iced 逐条验证全部通过（{v.Checks.Count} 项 / {v.InstructionCount} 条指令）", v.Passed);

            Console.WriteLine("  ---- 生成字节的反汇编（前 12 条）----");
            foreach (string line in v.Disassembly.Take(12)) Console.WriteLine(line);
            Console.WriteLine("  ...");
            foreach (string line in v.Disassembly.TakeLast(8)) Console.WriteLine(line);

            // [ENABLE]：真实写内存
            CtCaveImage installed = session.Enable(forcedCaveVa: caveVa);
            Check("Enable 写入 cave 后回读一致",
                ReadRaw(session, caveVa, installed.Code.Length)
                    ?.AsSpan().SequenceEqual(installed.Code) == true);
            Check("Enable 写入跳板后回读一致",
                ReadRaw(session, hookVa, installed.Trampoline.Length)
                    ?.AsSpan().SequenceEqual(installed.Trampoline) == true);
            Check("会话进入 Installed", session.Installed);

            // registersymbol 等价物：用 Memory.dll 真实读写数据区
            CtCaveData data = session.Data!;
            Check("数据区初值 State=Idle / DeltaX=120 / Role=0CF015D0",
                data.State == P611State.Idle &&
                data.DeltaX == spec.DefaultDeltaX &&
                data.Role == spec.DefaultRole);

            data.Post(30, -20, 0x0CF015D0);
            Check("Post(30,-20) 经 Memory.dll WriteMemory 可回读",
                data.DeltaX == 30 && data.DeltaY == -20 &&
                data.State == P611State.Pending);

            // 模拟 cave 执行后的收尾（本机 x64 不执行 32 位代码，只验数据通路）
            WriteRaw(session, caveVa + (uint)installed.Layout.ThreadId,
                BitConverter.GetBytes(Environment.CurrentManagedThreadId));
            WriteRaw(session, caveVa + (uint)installed.Layout.State,
                BitConverter.GetBytes((int)P611State.Done));
            Check("线程 ID / Done 状态可经 Memory.dll 读回",
                data.ThreadId == Environment.CurrentManagedThreadId &&
                data.State == P611State.Done);

            // [DISABLE]
            Check("Disable 成功", session.Disable());
            Check("[DISABLE] 后 hook 点逐字节还原", session.VerifyRestored());
            Check("会话退出 Installed", !session.Installed);

            // assert 的反向验证：改坏一个字节必须被拒绝
            WriteRaw(session, hookVa, new byte[] { 0x90 });
            Check("字节漂移后 assert 正确拒绝", !session.AssertSite(out _));
            WriteRaw(session, hookVa, spec.OriginalBytes);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  FAIL  异常：{ex.GetType().Name}: {ex.Message}");
            passed = false;
        }
        finally
        {
            CtNative.VirtualFree(hookBuf, UIntPtr.Zero, 0x8000);
            CtNative.VirtualFree(caveBuf, UIntPtr.Zero, 0x8000);
        }

        Console.WriteLine(passed ? "CT Demo PASS" : "CT Demo FAIL");
        return passed;
    }

    private static bool PrintReason(string reason)
    {
        Console.WriteLine($"        OpenProcess reason={reason}");
        return false;
    }

    private static bool WriteRaw(CtCaveSession s, uint va, byte[] bytes)
    {
        s.Raw.WriteBytes(new UIntPtr(va), bytes);
        return ReadRaw(s, va, bytes.Length)?.AsSpan().SequenceEqual(bytes) == true;
    }

    private static byte[]? ReadRaw(CtCaveSession s, uint va, int length) =>
        s.Raw.ReadBytes($"0x{va:X8}", length);
}

