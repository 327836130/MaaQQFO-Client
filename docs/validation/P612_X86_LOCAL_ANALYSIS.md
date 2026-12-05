# P6.12 本地 x86、PE32 和移动接口验证

起点为 `0eb053f`。P6.12-C 专项保持 `NOT_VERIFIED`。

| 模块 | 源码与入口 | 实际用途 |
| --- | --- | --- |
| x86 编解码 | `QQFO/X86Analysis/InstructionCodec.cs` 中的 `Decode` 和 `Encode` | 在本地字节数组上返回指令与偏移，检查截断指令和 32 位地址范围。编码返回字节数组 |
| PE32 静态解析 | `QQFO/X86Analysis/Pe32Image.cs` 中的 `Load` 和 `Resolve*` | 读取 I386 PE32，报告文件 SHA-256 和节区。支持 RVA、首选 VA 与文件偏移互查。虚拟尾部无文件偏移，填充与文件尾部附加数据无 RVA |
| 配置与版本校验 | `QQFO/X86Analysis/TargetProfile.cs` 中的 `Describe`、`Load`、`Verify` | 校验模块名、架构、SHA-256 和符号 RVA。VA 均使用文件头声明的首选基址 |
| 进程内 ABI 实验 | `QQFO/MoveToFixture/AbiExperiment.cpp` 中的 `run_abi_experiment` | 比较编译进程序的两个普通函数调用，断言返回值、ESP、EBX、ESI、EDI、调用线程和次数 |
| Maa 移动接口 | `QQFO/P81Agent/MoveExecutor.cs` 中的 `IMoveExecutor.Execute`、`MoveAction.Run` | 解析既有 Maa 参数，调用执行器并返回既有 `AbilityResult` |
| 窗口执行器 | `QQFO/P81Agent/OwnedFixtureExecutor.cs` 中的 `Execute` | 复用窗口绑定、租约和坐标判定。保留状态码与收据字段，补充 `executor`、`phase`、`outcome` |

请求进入执行器后，收据的 `phase` 表示最后观测到的阶段。路径可能经过 `Validated`、`Submitted`、`Pending`、`Executing` 和 `Returned`。采样可能跳过短暂状态。`outcome` 单独表示 `Completed`、`Rejected`、`Cancelled`、`TimedOut` 或 `Failed`。例如目标已到达时可以在 `Validated` 阶段以 `Completed` 结束，不产生新的窗口请求。`Returned` 后仍需坐标和完成次数确认到达。JSON 参数缺项仍返回 `invalid_parameter`。

## 构建与运行

使用 global.json 锁定的 .NET SDK 10.0.404 及 Visual Studio x86 C++ 工具。编解码库锁定 [Iced 1.21.0](https://www.nuget.org/packages/Iced/1.21.0)。在仓库根目录运行以下命令。

```powershell
cmd /c tools\build_move_fixture.cmd
dotnet run --project QQFO/Tests/X86AnalysisSmoke -c Release -p:RestoreLockedMode=true -- test artifacts/p832-native/MoveToFixture.exe
./tools/build_p81.ps1
```

发布包附带静态分析工具及从当前构建生成的完整校验配置。进入包目录后可运行以下命令。

```powershell
.\MoveToFixture.exe --abi-test
dotnet x86-analysis/X86AnalysisSmoke.dll inspect MoveToFixture.exe
dotnet x86-analysis/X86AnalysisSmoke.dll verify MoveToFixture.exe fixture-config/pe32-target.json
```

`profile <PE32文件>` 可生成新配置。配置架构版本为 1，`architecture` 必须为 `pe32-i386`。 `module` 填文件名，`sha256` 填完整文件摘要，`symbols` 为名称到十进制 RVA 的映射。生成的自有配置包含真实入口点。重新构建后重新生成配置。静态解析针对磁盘文件，分析器与 Maa 执行器之间没有依赖。

## 验收范围

ABI 实验中 `cdecl` 返回时 ESP 比调用前低 8 字节，调用方清理后恢复。`stdcall` 返回时 ESP 已恢复。两次返回值均为 42，三个寄存器的观测值均保留，调用线程相同，调用次数分别为 1 和 2。静态回归覆盖正常、截断、无效指令、地址范围、零填充、文件附加数据、节区重叠、非 x86 文件以及 SHA-256 不一致。

本机完整包实测读取 7 个节区，入口点映射为 RVA `0x3300`、首选 VA `0x403300`、文件偏移 `0x2700`。这三个值属于本次实验构建，工具每次从实际文件重新读取。验收用例位于 `QQFO/Tests/X86AnalysisSmoke/Program.cs`。现有 Maa Pipeline 回归核对新增诊断字段及既有坐标、超时、停止和隔离行为，历史 Agent 及 Memory.dll 只读测试亦通过。

本地样本和进程内调用的证据仅计入上述模块。P6.12-C 的跨进程安装、执行和恢复仍缺实际证据。正式 `QQFO_MoveTo` 继续返回 `executor_unavailable`。现有窗口结果见 [P6.12 自有窗口](P612_OWNED_FIXTURE.md)，专项状态见 [P6.12-C](P612_CODECAVE_FIXTURE.md)。
