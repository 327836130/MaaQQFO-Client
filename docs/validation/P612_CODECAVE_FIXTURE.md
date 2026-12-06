# P6.12-C 验收记录

- 日期 2026-12-02
- 开发基线 `131dfbaf1819c8ccb93f0afbb75ba4641dafac0f`
- 专项状态 `NOT_VERIFIED`

P6.11 历史报告记载的是用户离线环境下的 CE 实验。此次重新运行了基线中的自有窗口和 Agent 回归。没有执行 Code Cave 安装、原线程指令改写或卸载实验。

## 基线回归

本次使用本机 `artifacts/p612-131dfba`，对照包内 `p81-provenance.json` 校验源码提交以及 `MoveToFixture.exe` 和 `Memory.dll` 的 SHA-256。沿用 Memory.dll 1.2.28 和固定源码提交 `6f0b21756a60a3a7ee815d623a8dc2c99eab323b`。

| 复验 | 基线上实际观察 |
| --- | --- |
| PE32 自检 | 测试模型逐步到达 `(100,98)`，周期计数 5，提交和完成计数各 1 |
| Maa Win32 Controller 与 Custom | 第一个窗口从 `(80,90)` 相对移动到 `(200,90)`，随后到达 `(240,180)`，提交数为 2 |
| 同目标再次运行 | 返回 `fixture_already_at_target`，窗口提交数仍为 2 |
| 超时与 Maa 停止 | 分别返回 `fixture_timeout` 和 `fixture_cancelled`，两个结果均确认停止 |
| 独立窗口 | 第二个窗口从初始位置开始，单独提交一次。测试进程分别核对窗口线程，观测 ID 为 31692 和 34944 |
| 退出与重连 | 拒绝已失效窗口句柄，能够连接新启动的自有窗口 |
| Memory.dll | `--memory-smoke` 通过，精确读回自有进程测试值 |
| 历史 Agent 回归 | P8.3.1、Maa IPC、JSON Recognition/Action、任务停止、角色占用及崩溃恢复通过 |

上表的周期、线程和计数由现有窗口逻辑提供。窗口运行说明及原始验收范围见 [P6.12 自有窗口](P612_OWNED_FIXTURE.md)。本次本地原始日志位于 `artifacts/p612c-owned-baseline.log`、`artifacts/p612c-memory-baseline.log` 和 `artifacts/p612c-agent-baseline.log`。

## P6.12-C 专项验收

本次未实现 `CodeCaveFixtureExecutor`、实验目标配置或安装、执行和恢复模块。没有产生 Cave 空闲计数、原生函数调用次数、调用线程一致性、寄存器恢复、堆栈平衡或原始字节恢复证据，也没有对应的 Maa 入口或专项发布包。用户无需提供其他目标地址或复测 QQ幻想。

基于 `0eb053f` 的后续开发已独立验证磁盘文件分析和自有程序内 ABI。对应结果及范围见 [本地 x86 验证](P612_X86_LOCAL_ANALYSIS.md)。P6.12-C 继续为 `NOT_VERIFIED`。

## MoveTo 集成检查点（2026-12-05）

已核对用户提交的原文件 SHA-256，文件保留在原路径。

| 输入 | SHA-256 |
| --- | --- |
| `P611Cave.cs` | `CDDF3C0203AC830F4C34E00EBC9DC374380579EBF50CE0203AF9EA635CD089FD` |
| `P611OfflineRun.cs` | `7AA8B7776CC78141BE98967BBAA944BE451DA3FDA85DD251ECDE8AD6D9E6FEE8` |

在 SDK `10.0.404` 构建的基线包上运行 `tools/verify_recognition_agent.py --p81`。新增的 `MoveExecutorUnavailable` 节点通过真实 MaaFramework Agent 连接调用现有 `QQFO_MoveTo` 注册入口，断言任务失败且 Agent 明确返回 `executor_unavailable`。原用例中的 Agent IPC、任务停止、占用恢复和 P8.3.1 同次回归通过。此节点仅由测试脚本生成。

| 任务书条目 | 本次结果 |
| --- | --- |
| M01 | PASS，核对原文件摘要 |
| M04、M05 | PARTIAL，确认现有入口被 Maa 调度并返回失败。正式参数和执行路径未验证 |
| M08、M10、M11 | PARTIAL，已有 Agent 回归通过。正式 MoveTo 尚未接入，无法复验联动 |
| M02、M03、M06、M07、M09、M12–M15 | NOT_VERIFIED，缺少新执行器、实际执行和交付证据 |

跨进程代码写入和执行流改写未纳入 Agent。P6.12-C 保持 `NOT_VERIFIED`，当前无正式 MoveTo 离线实测入口。

## 用户适配后的外围验证（2026-12-05）

主工作区分支为 `phase/A0-inventory`，本次开始时检出 `be93701`。远端最新提交 `10481ea` 已在本地历史中。以下是主工作区未跟踪的受保护适配稿，开工和完成检查的 SHA-256 一致。

| 文件 | 开工 SHA-256 | 完成 SHA-256 |
| --- | --- | --- |
| `QQFO/P81Agent/P611/P611Cave.cs` | `554C588B3EF8B6380FA71D111A1B9E097D6059CFCC76A0C52D9C2AD16A117183` | `554C588B3EF8B6380FA71D111A1B9E097D6059CFCC76A0C52D9C2AD16A117183` |
| `QQFO/P81Agent/P611/P611OfflineRun.cs` | `68F62B1AF13480F767AD9C3BA24506CF380C22D7800FBCEB3C0C8FBD6DAE8C0F` | `68F62B1AF13480F767AD9C3BA24506CF380C22D7800FBCEB3C0C8FBD6DAE8C0F` |

`P611MoveExecutor` 实现了 `IMoveExecutor.Execute` 的方法签名，并由调用方提供执行委托和会话。`Program.cs` 当前的 `QQFO_MoveTo` 分支仍返回 `executor_unavailable`，没有实际接入。方法签名核对无法证明角色绑定、会话归属和执行结果。

本次扩展 `tools/verify_owned_movement.py`，在 SDK 10.0.404 的既有发布包实测负增量、零增量、越界、非法坐标类型和超时参数。零增量保持请求计数，负增量到达 `(120,160)`。原 Maa 双窗口、停止和重连回归同次通过。改变的文件仅为本记录和上述自动化脚本。

用户可按 [自有窗口操作说明](P612_OWNED_FIXTURE.md) 使用既有发布包复测窗口路径。本次没有构建或分发含用户适配稿的包，正式 MoveTo 的会话接入和核心执行验收保持 `NOT_VERIFIED`。

## 当前源码的外围核查（基线 `617e0a1`）

- **既有发布包**：前节的 Maa 与窗口证据来自早期 SDK 10.0.404 发布包，本轮未复跑同类 Fixture 测试。
- **当前源码构建**：在主工作区使用 SDK 10.0.404 重新构建 Release 解决方案，31 个警告、0 个错误。139 项现有解决方案测试通过。用固定源码归档重建 Memory.dll 后，单独构建 Release win-x64 P81Agent，0 个警告、0 个错误。日志在 `artifacts/p612c-source-617e0a1`。
- **打包核查**：PowerShell 打包脚本解析通过，发布步骤指向同一个 SDK 项目。MSBuild 编译清单含 `P611Cave.cs`、`P611OfflineRun.cs`、`P611MoveExecutor.cs`。Agent 构建输出包含重新构建的 Memory.dll、Iced 1.21.0 和 Maa Binding 5.10.0。核对了依赖清单和复制后的 Memory.dll 哈希。本轮验证到编译输出及打包脚本静态检查，未生成或运行含 P611 的新发布 ZIP。
- **实际功能**：正式 `QQFO_MoveTo` 保持 `NOT_VERIFIED`，尚无实际移动、到达或会话联动证据。

| 位置 | 当前接口及待完成事项 |
| --- | --- |
| `QQFO/P81Agent/MoveExecutor.cs` | `MoveAction.Run` 当前接收 `x/y`、`mode`、`coordinate_space`、`tolerance` 和 `timeout_ms`，默认绝对 world 坐标。现有接口没有 `dx/dy` 别名。正式位移的参数语义和范围仍未启用，窗口参数保持原约定。 |
| `QQFO/P81Agent/P611/P611MoveExecutor.cs` | `Execute` 签名符合 `IMoveExecutor`，其会话由调用端提供。`ConvertResult` 只有到达或已在目标位置才映射为完成，单独的 `NativeReturned` 映射为到达未确认。缺少独立观测时，`Final` 保持为空。 |
| `QQFO/P81Agent/Program.cs`、`AbilitySession.cs` | `AgentAction.Run` 的正式动作分支仍返回 `executor_unavailable`。正式执行器与 Controller、绑定角色和任务停止链路尚未接通。跨进程执行接口本轮未集成。 |
| `QQFO/P81Resources/interface.json`、Pipeline 资源 | 新增资源说明，标明正式 MoveTo 未启用、无可配置的正式移动参数。静态核对全部 27 个任务入口和选项引用。当前没有正式动作的 Pipeline 节点。 |
| `QQFO/P81Agent/Feedback.cs` | 增加参数无效、执行器不可用、到达未确认、未就绪、忙、超时、取消及失败的中文反馈。现有机器可读状态码保持原值。 |

两个受保护文件的 SHA-256 与上一节一致。本次仅修改界面说明、通用反馈及工程记录。

## 通用动作会话生命周期

生产接口为 `AbilitySession.RunAction(long? controller, bool requireReady, Func<bool> stopping, Func<SessionActionContext, AbilityResult> action)`。开始时使用现有绑定和就绪校验，在锁内捕获 `SessionId`、`Character`、`ControllerHwnd`、`RoleGeneration`、`SceneGeneration`。这些属性是启动时快照。执行回调、调用方停止检查以及动作资源的清理均在会话锁外运行。

- `SessionActionContext.IsStopping()` 合并调用方取消与绑定失效信号。动作开始前若已取消，则不调用动作。动作开始后由回调检查信号，停止工作并返回。解绑、确认窗口或人物失效、Agent 关闭都会撤销旧绑定并通知正在执行的动作。
- `SessionActionContext.Own<T>(T resource) where T : class, IDisposable` 在返回时转移动作资源所有权。资源仅限本次同步回调使用。回调负责等待使用资源的工作结束，随后会话按登记逆序释放资源。正常返回和异常路径均清理。资源释放失败会记录日志，正常返回的动作报告 `action_cleanup_failed`。
- 会话撤销时立即停止接纳旧绑定上的工作并释放绑定读器。旧角色租约保留到最后一个动作结束和释放资源后。若会话在动作期间失效，动作正常返回的结果以 `action_session_invalidated` 结束。相同进程身份在旧动作退出期间无法重绑。
- `AbilitySession.Dispose()` 标记会话失效并通知动作。`AbilitySession.WaitForActions(TimeSpan timeout)` 供 Agent 宿主在 Dispose 后从回调外等待，返回是否释放完毕。Agent 关闭等待上限为 5 秒，超时写入日志。仍被动作使用的资源由该动作返回时释放。

Release win-x64 Agent 构建通过，0 警告、0 错误。通用动作测试覆盖正常清理、异常清理、Controller 拒绝、提前取消、锁外执行、解绑、窗口失效、人物变化、退出和角色租约保留。现有 Maa IPC、Recognition、Action、绑定回归及 139 项解决方案测试通过。日志在 `artifacts/p612c-action-session`。MoveToFixture 测试覆盖未扩展，两个 P611 核心文件 SHA-256 一致，`MoveParameterLimits` 保留原样。正式 MoveTo 保持 `NOT_VERIFIED`。

## 后续验收结论（2026-12-06，新增记录，上文保持原样）

上文末句 `正式 MoveTo 保持 NOT_VERIFIED` 是 2026-12-02 时点的历史状态。此后由项目负责人完成了跨进程 Code Cave 实装与真实客户端实测：**`PASS — User-confirmed live functional acceptance`**。当前有效证据、版本边界与未覆盖范围见 [A04_MOVETO_LIVE_ACCEPTANCE.md](A04_MOVETO_LIVE_ACCEPTANCE.md)，接口契约见 [A04_MOVETO_CONTRACT.md](../engineering/A04_MOVETO_CONTRACT.md)。本专项文件作为历史验收记录保留，不再用作当前状态判据。
