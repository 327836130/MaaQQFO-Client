# Workbuddy 工程接续审计报告

- 日期：2026-12-06 17:58 GMT+8
- 依据：《MaaQQFO 项目 Workbuddy 接续开发总任务书 V1.0》第一阶段
- 核查方式：以当前工作区文件、实际日志、实际 git 对象为准；不引用 GitHub 历史文档作为当前状态。

## 0. 受保护核心文件指纹

| 文件 | SHA-256（本轮开始） |
|---|---|
| `QQFO/P81Agent/P611/P611Cave.cs` | `8b8a571399352ceaa84f2e3378a691d44e7e65ef071e3c365e2199e9102529ec` |
| `QQFO/P81Agent/P611/P611OfflineRun.cs` | `7fa040b1b33df7b161daf552a235133ac3a7eb6fc0a72bfb9b807ae7f91e9ba3` |

本轮对这两个文件**只读**。结束指纹见阶段汇报，必须与开始一致。

## 1. 当前代码架构

- 宿主：MFAAvalonia v2.16.4（upstream tag `edfb87ac7a049a50b7921658cc206265c8b9e4e5`），MaaFramework 5.10.0 Binding / native runtime 5.14.3。
- Agent：**C# / net10.0-windows x64**（`QQFO/P81Agent/P81Agent.csproj`），不是 C++。历史 A7 的六个 `QQFO.*` recognition 属于另一套 x64 C++ Agent（`STAGE_A7_REVIEW.md`），**不在当前 C# Agent 中注册**，不可假定其已接真实数据。
- 编排：MaaFramework 是唯一顶层 Pipeline 编排器。`QQFO/P81Resources/interface.json` 声明 26 个任务；`pipeline/p81.json` 34 个节点；`pipeline/moveto.json` 1 个节点（A04）。
- 感知：`CharacterReader`（partial，分 `Perception.cs` / `ClientAccess.cs` / `WorldReader.cs` / `NavigationReader.cs` / `CommandReader.cs` / `DialogueReader.cs`）通过 `ReadOnlyMemory` 读目标进程；注册 14 个 `QQFO_*` recognition。
- 会话：`AbilitySession` 持有 `GameSession`（角色绑定、Controller HWND、roleGeneration/sceneGeneration、CharacterLease）；`SessionActionContext` 是 per-action 上下文；`ActionLifetime` 负责 drain/retiring。
- 移动：`QQFO_MoveTo`（全局命名空间类，`P611OfflineRun.cs`）按绑定会话长期持有；`CtCaveSession`（`P611Cave.cs`）在绑定时安装 code cave；`P611MoveExecutor` 每次动作新建、作为契约适配层。

### 4.2 要求逐项确认

| # | 核查项 | 实际结论 |
|---|---|---|
| 1 | Agent 语言 | C# / net10.0-windows x64；`Program.Main` 注册 `MaaAgentServer.Current.WithIdentifier(...).Register(...)` |
| 2 | `QQFO_MoveTo` 分发 | `Program.cs:277-280` → `AbilitySession.RunAction` → `session.Submit(ctx.ControllerHwnd, actionParam, stopping)` → `MoveAction.Run` → `P611MoveExecutor.Execute` → `QQFO_MoveTo.Submit` |
| 3 | P611 初始化/安装/执行/释放 | `AbilitySession.Bind:157-167` 用 `reader.ModuleBase` + `Client.Started` 调 `Install` → `CtCaveSession.Attach / AssertSite / ResolveRole / Enable`；执行 = `Submit` → `PostAbsolute` → `PostCore` 最后写 `State=Pending`；释放 = drain 后 `TryClose` → `Disable / VerifyRestored`，成功才 Dispose lease |
| 4 | HWND 来源 | `Adapter.ControllerWindow(context)`（`Program.cs:132`，走 `MaaCallbackAccess.ControllerInfo` 原生回调）→ `SessionActionContext.ControllerHwnd`（`:11`）；不是屏幕坐标、窗口标题或枚举 |
| 5 | 角色与进程身份 | `ClientIdentity(Pid, Started, Hwnd, Title, Image, Valid)`；`ReadOnlyMemory.Open(pid, started, false)` 显式 x86；`CharacterLease` 跨进程租约；`SameBinding(hwnd)` 每次动作复核 HWND/PID/FILETIME；`ResolveRole` 现场解析 Role 指针 |
| 6 | 停止与会话失效 | `MaaCallbackAccess.Stopping(context)` + `ActionLifetime.Invalidated` 组成 `context.IsStopping()`；`RunAction` 进入前检查、`finally` 里 drain；会话失效经 `Check/SameWindow` 触发 `Release` |
| 7 | 结果反馈 | `P611MoveStatus` → `P611MoveExecutor.ConvertResult` → `MoveResult.ToAbilityResult()`（`Outcome == Completed` → bool）→ `IMaaCustomAction.Run` 返回 bool 决定 `next` |
| 8 | 坐标/到达归属 | **不是 MoveTo**。`QQFO_CheckPosition`（R06，`Perception.cs:83-94`）读 `Role+0x23EC/0x23F0` 算 `distance <= tolerance`；当前 A04 节点无 `next`、不挂复核节点；到达判断由上层另行配置 |

**注意**：`moveto.json` 于 2026-12-06 17:04 改为「命令即完成」。`interface.json:5` 的描述仍写「到达复核由 QQFO_CheckPosition 节点配置」，属于过时文案（外围文件，本轮已修订）。

## 2. 当前实际 Git 状态

- 分支 `phase/A0-inventory`；本地 HEAD `de129776`；`origin/phase/A0-inventory` = `de129776edd13c363b5822fbe9c6f8dbf409cfe7`。**本地与远端一致，无差异**。
- 工作区无已跟踪文件的未提交修改。未跟踪（均未纳入提交）：`.workbuddy/`、`2026.11.29-操作调查结果/`、`MFAAvalonia.Core.Tests/TestResults/`、`QQFO/MemoryStudy/`（学习实验台）、`outputs/`（发布包与历史验收件）、`tools/__pycache__/`、根目录三份 bootstrap 文档与验收 xlsx。
- 最近提交：`de129776` A04 fire-and-forget；`54cda356` action resource 生命周期；`ff388a51` p612c limits 拆分；`2dd91d86` 文档澄清；`617e0a1d` P611 基线。
- 远端默认分支是 `master`；PR #1 为 Draft，目标 `qqfo/stable-v2.16.4`，独立复核仍 pending。
- SDK 10.0.404；`dotnet build -c Release` 0 错误（仅 `NETSDK1206 win7-x64` 警告）。

### 本地与远端不一致的文件及原因

**无**。任务书提示「本地可能有尚未推送的最新 MoveTo 实测版本」——实际核查结果：本地唯一的最新 MoveTo 代码已在 `de129776` 中并已推送；实测证据留在**未跟踪的** `outputs/p83/.../logs/log-20261206.log` 与 `debug/maafw.log`（发布包运行产物，按惯例不入库），代码本身没有未推送版本。

## 3. 已完成能力（代码层面）

- 绑定链：R01/R02/A01/A02/R03/R04/A03、关键字初始化、角色占用。
- 14 个只读 recognition：地图、坐标、属性、移动状态、动作状态、当前目标、怪物/NPC/玩家/地面物品、网格可达性、命令状态、对话状态、对话选项。
- 网格 A*：`NavigationReader.cs:48-82` 已有 `Search`（八方向、对角防穿墙、250000 节点预算、路径缓存、场景代次校验），但 `CheckReachable` **只返回布尔可达性，不返回路径点序列**。
- 移动：A04 / `QQFO_MoveTo`，cave 6 字段/24B、`lock cmpxchg` 领取、Iced 逐条校验、跨进程 cave 锁、基址上层注入。
- 工程：`--core-smoke`（139 项）、`--cave-smoke`、`--memory-smoke`、`tools/verify_recognition_agent.py --p81`（真实 Maa IPC 端到端）、7 个 GitHub Actions workflow。

## 4. 已通过实测的能力（用户确认 / 实际日志）

**A04 / `QQFO_MoveTo`：`PASS — User-confirmed live functional acceptance`。**

证据：`outputs/p83/MaaQQFO-P8.3-read-only-win-x64/logs/log-20261206.log`（2026-12-06 00:43–00:48）。

| 时间 | 证据 |
|---|---|
| 00:43:23 | `QQFO_BindCharacter {"success":true,"status":"bound"}`，pid 4804 / hwnd 1314316 / 角色「午夜探戈」/ 地图「龙城」/ mapResource 7；日志中无 `MoveTo install declined` |
| 00:47:08 / 00:47:29 / 00:47:46 | 三次 `QQFO_MoveTo {"success":true,"status":"move_submitted","outcome":"Completed","phase":"Submitted"}`，elapsedMs=0 |
| 00:47:46–00:47:49 | 目标 (8500,5500)：世界坐标 (8688,5000) → (8686,5002) → (8618,5185) → (8545,5377) → (8500,5500)，distance 1197→531→336→131→0 |
| 00:47:49 | `QQFO_CheckPosition {"success":true,"status":"matched","distance":0}` |
| 00:47:50 | `停止前状态：SUCCEEDED`，`任务已全部完成！(用时 0h 0m 3s)` |

如实记录：前两次目标 (7600,5400) 与 (7600,5500) 投放成功但 10 秒内坐标保持 (8688,5000)、未观察到位移（distance 恒 1159 / 1197），**说明「投放成功」不等于「必然移动」，更不等于「已到达」**；第三次较近目标成功到达。该证据对应的是当时仍带 `Test_A04_MoveTo_Check` 复核节点的配置；17:04 起 A04 改为命令即完成，但 `QQFO_MoveTo` 后端与 P611 两个核心文件此后未变，故能力结论有效；A04 任务级「投放后立刻结束」的当前配置已由项目负责人于 2026-12-06 18:44 在 GUI 确认（见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md) §5），不再是待验项，该确认不含位移/到达断言。

其他实测：P8.1 授权单开初始化/解绑/停止；P8.2 双开只读样本；P8.3 R16 实机；P6.12 自有窗口。均见各阶段验收记录。

## 5. 仅自动化测试通过的能力

编译、`--core-smoke`、`--cave-smoke`、`--memory-smoke`、`verify_recognition_agent.py --p81` 业务断言、A6/A7 离线快照回归、A2/A3 owned-window/IPC fixture、P8.2 十二项感知 stub。这些不含真实游戏业务结论。

## 6. 尚未实现能力

- **A8 导航调度**：没有导航请求模型、没有多段移动编排、没有「投放→复核→重规划」闭环、没有有界重试与导航级停止/超时。底层网格 A* 与可达性已有，但只输出布尔。
- 清单里的 C04 `QQFO_NavigateTo` 未注册、无节点、无任务。
- A9/A10/A11/A12 全部 NOT_STARTED；P8.3 六项注入型 Action、两个综合入口、R17 当前选项归属仍阻塞。
- 地图切换识别：只有 `CheckMap`（名字/资源键匹配），没有「目标地图不匹配时禁止移动」的编排约束。

## 7. 当前阻塞

1. `verify_recognition_agent.py --p81` 在所有业务断言通过后的 teardown 抛 `OSError WinError 0xe06d7363`（p82/p83 两套 runtime 一致，未做干净基线对照），脚本未跑到退出码 0。
2. A6 历史 live C1 qualification：普通权限读游戏进程返回 Windows 错误 5（当前 A04 实测已用管理员权限跑通，但 A6 的独立 live 布局验证仍 open）。
3. PR #1 独立复核未提交；A1 `VERIFY_PENDING`；B3 NuGet 安全门禁 open。
4. `interface.json` 的 name/version 仍为 `MaaQQFO P6.12 自有窗口测试` / `0.3.2`；`p81-provenance.json` 哈希过时；`tools/build_p81.ps1` 引用施工时删除的 fixture 依赖，重打包前需修。
5. 旧文档 `HANDOFF.md:76`、`BLOCKERS.md:17`、`EVIDENCE_MATRIX.md:79-81` 仍记载 `executor_unavailable` / `NOT_VERIFIED`，属历史状态，本轮以新增验收记录方式修订当前状态（不删历史）。

## 8. 下一阶段建议

1. 立即登记 MoveTo 实测结论（第二阶段），并形成上层调用契约，明确「坐标已投放 ≠ 已到达」。
2. A8 优先复用既有 `NavigationReader.Search` 与 `QQFO_CheckPosition`，**不重复实现 P611 移动**；调度放在 Maa Pipeline 层，Agent 只提供原子能力，避免另建调度系统。
3. 第一批可独立验收功能：导航请求模型（目标地图/坐标/容差/超时/最大步数）、距离与到达/停滞判断的纯计算、有界重试与取消判定；配 A/B/C/D 级离线测试。
4. C04 `QQFO_NavigateTo` 按清单命名规则落地；E 级真机验收由项目负责人执行，助手不代跑、不代标 PASS。
5. 后续按 A9→A12 推进；保持小步提交与每轮十项汇报。

## 9. 测试等级口径

`NOT_STARTED` / `IN_PROGRESS` / `BUILD_PASS` / `AUTOMATED_TEST_PASS` / `OWNED_FIXTURE_PASS` / `LIVE_TEST_PENDING` / `LIVE_TEST_PASS` / `BLOCKED`。离线模拟一律不得标为真实游戏 PASS；到达状态必须用实际位置观测确认。
