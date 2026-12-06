# A04 / QQFO_MoveTo 当前状态说明（2026-12-06）

> 本文件是**状态说明，不是验收结论**。按 `outputs/p83/QQFO_MAA_原子能力开发验收清单_V1.0.xlsx` 的约定，验收状态只能由用户确认，助手不得自行标记通过。A04 的实机功能验收、以及当前「命令即完成」配置的任务级 GUI 行为，均已由项目负责人确认（见 [A04 实机验收记录](A04_MOVETO_LIVE_ACCEPTANCE.md)）；本文据用户确认同步状态，**xlsx 台账原件仍由用户维护、助手未修改**。本文不产生超出用户确认范围的「Windows live QQ幻想 PASS」结论。

## 1. 本轮交付范围

基线 `phase/A0-inventory` @ `54cda35`。本次提交共 18 个文件（17 个源码/资源 + 1 份本状态文档），`+304 / -1023` 行。

- 后端 `QQFO/P81Agent/P611/P611OfflineRun.cs`：657 → 257 行。删独立控制台入口与同步等待版 `MoveTo`；类名改 `QQFO_MoveTo`，授权机制整体删除（默认全放行）；保留 `Install`（绑定即装 cave）/ `Submit`（投放即返回）/ `TryClose`。
- cave `P611Cave.cs`：1477 → 1450 行。数据区 10 → 6 字段 / 24B，删 Tick / ThreadID / Count / Return 四处字节与对应校验；保留 `P611State` 四态、`lock cmpxchg`、fxsave/fxrstor、7 字节 epilogue 重放、Iced 逐条校验。
- 契约层：`ConvertResult` 删四条 case、加 `Submitted => ("move_submitted", MoveOutcome.Completed)`；`MoveParameterLimits` / Tolerance / TimeoutMs / 范围校验全删；`MoveAction.Run` 只读 x/y。
- 接通与多窗口：`Program.cs:298` 接真调用；`AbilitySession` 绑定即安装、每次动作新建 `P611MoveExecutor` 传本次 HWND；drain 完成后 `TryClose` 成功才释放 lease；`{Pid}-{Started}.cave.lock` 跨进程锁；基址由上层解析一次注入 cave（`Attach(pid, uint moduleBase, out reason)`，显式 `Is64Bit=false`）。
- 资源：新增 `pipeline/moveto.json`、删 `p612.json`；fixture 产品删除（`OwnedFixtureExecutor.cs`、`verify_owned_movement.py`、MoveToFixture 两个 json）；`ActionFixture.cs` 与 P8.3.1 节点因回归脚本依赖保留。
- **2026-12-06 17:04 定案变更**：A04「命令即完成」。`moveto.json` 只剩 `Test_A04_MoveTo`（无 `next`），删除 `Test_A04_MoveTo_Check`；`A04_target` 只暴露 x/y，删除 `tolerance` 输入框与对 Check 节点的注入。`QQFO_CheckPosition`（R06）保留为独立原子能力，不再挂在 A04 链路上。

## 2. 命名规则合规

| 项 | 当前值 | 依据 |
|---|---|---|
| 编号 | `A04` | 清单 Action 编号 |
| 注册名 | `QQFO_MoveTo` | `QQFO_` + PascalCase |
| 节点 | `Test_A04_MoveTo` | `Test_<编号>_<注册名去前缀>` |
| 任务 | `A04 前往指定坐标` | `<编号> <中文功能名>`（清单 A04 功能原文） |
| option | `A04_target` | `<编号>_<用途>` |
| status | `move_submitted` 等 | 小写 snake_case |

未合规、待用户决定：`QQFO/P81Resources/interface.json` 的 `name` / `version` 仍是 `MaaQQFO P6.12 自有窗口测试` / `0.3.2`。升阶段号等于宣布新阶段，助手未擅自改。

## 3. 自动验证结果（提交前 17:23 重跑）

| 项 | 命令 | 结果 |
|---|---|---|
| 编译 | `dotnet build QQFO/P81Agent/P81Agent.csproj -c Release` | 0 错误；仅既有 `NETSDK1206 win7-x64` 警告 |
| 内部回归 | `QQFO.P81Agent.dll --core-smoke` | PASS（139 项 stub / 116 次唯一请求 / drain·lease·全局锁生命周期） |
| cave 字节 | `--cave-smoke` | PASS（19 项 Iced / 33 指令 / 6 字段 24B / 1 条 lock；Enable→Post→Disable→还原、assert 反向验证） |
| 内存读回 | `--memory-smoke` | PASS |
| Maa 端到端 | `python tools/verify_recognition_agent.py --p81 <runtime> <agent.exe>` | 业务断言全过，含 `PASS QQFO_MoveTo dispatch`；26 个 task entry 全部可在 graph 找到 |

端到端回归使用 p83 包内 `runtimes/win-x64/native` 与包内自包含 `p81-agent/QQFO.P81Agent.exe`。

## 4. 未闭环项

1. **teardown 原生异常**：所有业务断言通过后，清理回调固定抛 `OSError WinError 0xe06d7363`（`MaaAgentClientDestroy` / `MaaResourceDestroy`）。p82、p83 两套 runtime 表现一致；**未做干净基线对照**，因此不断言「与本次改动无关」。脚本未完整跑到退出码 0。
2. **真机未覆盖范围**：A04 实机功能与当前配置的任务级 GUI 行为已由用户确认（见 [A04 实机验收记录](A04_MOVETO_LIVE_ACCEPTANCE.md)）；但编译与字节自检通过 ≠ 实测通过，多窗口双装、解绑时 cave 卸载/lease 释放、地图切换后移动、任务中途 Maa 停止、长时间连续投放等仍未覆盖。P611 原始独立实现的实测成果不外推到本适配版。
3. `interface.json` 的 name/version 未升阶段号；`p81-provenance.json` 哈希记录已过时；`tools/build_p81.ps1` 仍引用施工时删除的 `QQFO/MoveToFixture/*.json` 与 `artifacts/p832-native/MoveToFixture.exe`，重打包前需先修依赖。
4. 源码里三处注释/文案仍沿用 17:04 之前的说法（`P611OfflineRun.cs:130,170`、`MoveExecutor.cs:30-31` 提到「由 QQFO_CheckPosition 复核节点负责」），当前 A04 已无复核节点；纯文案，不影响逻辑，待用户决定是否修正。

## 5. 真机验收与待验清单（归用户）

1. 管理员启动 `outputs/p83/MaaQQFO-P8.3-read-only-win-x64/MFAAvalonia.exe`（**改资源后必须重启 MFA**，否则不重读 `interface.json`）。
2. A01 选人 → A02 绑定：确认 cave 是否随绑定成功安装（stderr 若出现 `MoveTo install declined` 即未装成，此时 MoveTo 返回 `move_not_ready`）。
3. **已由用户确认（2026-12-06 18:44）**：勾选「A04 前往指定坐标」、填入 x/y 投放后任务立刻结束，无等待、无识别/复核节点。证据为用户 GUI 观察确认，见 [A04 实机验收记录](A04_MOVETO_LIVE_ACCEPTANCE.md) §5；本次确认仅覆盖任务级结束行为，**不含位移/到达断言**。x/y 仍必须填写（默认空格会被解析为 `invalid_parameter`）。
4. ~~确认 `next` 的 success/fail 走向~~ —— 当前 `moveto.json` 无 `next`，此项不适用。
5. 多窗口：跨进程 cave 锁是否阻止双装、解绑时 `TryClose` 与 lease 释放顺序。

## 6. 本地真机包状态（不属于本次 git 交付物）

p83 包已就地覆盖：`interface.json` + `p81-resource/pipeline/{p81,moveto}.json`；`p81-agent` 用 `dotnet publish -c Release -r win-x64 --self-contained true -o artifacts/moveto-agent-preview` 产物整体替换（修复原 `deps.json` 被换成 framework-dependent 导致 `Could not resolve CoreCLR path`、以及缺 `Iced.dll`），原目录备份 `p81-agent.bak-20261206`。`config/instances/default.json` 已清掉 A04 缓存的旧 `tolerance` 值。`outputs/` 为发布包与历史验收件，未纳入本次提交。
