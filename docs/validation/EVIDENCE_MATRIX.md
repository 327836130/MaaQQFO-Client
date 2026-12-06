# Evidence matrix

- P8.3.1 自有进程固定 Action `OFFLINE_PASS`。记录请求参数、读回 42、重复、超时、取消和停止后再执行。外部进程 Code Cave、A04 与 A07 无新增业务证据。[P8.3.1 验证记录](P831_ACTION_TEST.md)

- P8.3 只读预览。R16 实机通过普通对话开关、NPC 识别及残留键处理。R17 实机通过缓存诊断与关闭保护，当前选项归属待验证。[P8.3 验收记录](P83_ACCEPTANCE.md)

- P8.2 `VERIFY_PENDING`。双开实机已读出两个人物、完成单项绑定，观察到地图和各类感知结果。关键字错窗拦截已核对，0.2.1 修正结果反馈。待确认同窗关键字初始化及空查询退出。[实测与性能](P82_MAA_TEST.md)

- P8.1 `VERIFY_PENDING`。官方 Agent IPC、任务停止、桌面连接、自有内存读取和合成会话已验证。授权单开实机记录覆盖首次弹窗、完整初始化、选角及取消、Controller 对应关系、就绪、解绑和停止。R02/R03/R04 单开性能已采样。双开、错绑和重登等待实测。[测试入口和性能证据](P81_MAA_TEST.md)
Updated 2026-11-19. All current QQ幻想 live acceptance remains pending.

| Area | Evidence | Result and exact scope |
|---|---|---|
| Metadata census | a0-file-census.md | 26,878 records across nine roots; 340 explicit skip entries; 0 errors |
| Legacy inventory | ../migration/legacy-assets.json | PARTIAL; selected extensions, 7067 files; not source migration or functional proof |
| Proto Input inventory | ../migration/p83-assets.json | 43 files hashed, including source/license/logs/binaries |
| Scene inventory | ../migration/scene-assets.json | 43 files hashed; C1/C2 reports and raw snapshots |
| Historical P8.3 | a0-p83-verification.txt; tools/verify_p83_evidence.py | OFFLINE_PASS: three historical position deltas and four binary hashes |
| Historical C2-A | a0-c2a-verification.txt; tools/verify_c2a_evidence.py | OFFLINE_PASS: six snapshots, both passes checked against raw field bytes and Q membership |
| Historical C2-B | a0-c2b-verification.txt; tools/verify_c2b_evidence.py | OFFLINE_PASS: four source hashes, Q slots, raw names/keys/vtables/types/positions/resource key and target presence/absence |
| Historical C1 | a0-c1-verification.txt; tools/verify_c1_evidence.py | OFFLINE_PASS: three registry members, raw fields, local role and one named NPC |
| Stable upstream | ../engineering/DEPENDENCY_BASELINE.md | v2.16.4 edfb87ac7a049a50b7921658cc206265c8b9e4e5; Runtime 5.14.3 / Binding 5.10.0 / AgentBinary 1.2.0 |
| Build | a1-build.log; a1-desktop-build.log; a1-locked-build.log | OFFLINE_PASS: core, desktop and locked restore builds; upstream warnings remain |
| Core tests | a1-core-tests.log | OFFLINE_PASS: 15 configuration/screenshot-option tests |
| Native runtime | a1-native-smoke.log; tools/native_smoke.py | OFFLINE_PASS: actual v5.14.3 DLL and resource-bound same-process Agent connect/disconnect/cleanup |
| Clean source build | a1-clean-result.json; a1-clean-run.txt | OFFLINE_PASS: committed 0b1ab07 archive, no old bin/obj; existing SDK/NuGet cache reused; build, 15 tests, native smoke |
| Clean Fork clone | a1-fork-clone.md | OFFLINE_PASS: remote clone at 8fcf630, locked build, 15 tests, native Agent and coordinate smokes |
| Native Agent across processes | a1-agent-cross-process.log | OFFLINE_PASS: shipped v5.14.3 client and server DLLs handshake, disconnect and exit in separate processes |
| Resource load and Agent | a1-resource-agent-smoke.log | OFFLINE_PASS: synthetic Pipeline loaded and node found before separate-process Agent handshake |
| Development package architecture | a1-package-architecture.md | Four x64 PE headers validated; non-x64 fixture rejected before archive creation |
| GUI startup | a1-desktop-startup.md | OFFLINE_PASS: main window title v2.16.4, exit code 0 |
| Remote PR/CI/review | https://github.com/327836130/MaaQQFO-Client/pull/1 | Draft opened on verified MFAAvalonia Fork. Windows run 44521355518 passed and uploaded development ZIP and TRX. Independent review pending. |
| A1 independent review corrections | a1-review-corrections.md | SDK 10.0.402 and PR merge provenance verified on run 45190167862, 15/15 tests, A1 independent re-review pending |
| Native coordinate contract | a2-coordinate-smoke.log | OFFLINE_PASS: four screenshot modes and 16 simulated callback mappings on a 1600×900 raw fixture |
| Owned Windows test window | STAGE_A2_REVIEW.md | 120 DPI, GDI and FramePool, all four screenshot modes, resize, HWND replacement and 8 received clicks per backend through native Custom callbacks |
| Managed QQFO factory | a2-managed-controller.log | OFFLINE_PASS: C# adapter on bundled native runtime, two created/released sessions, raw screenshot and typed client click. 18 core tests pass. |
| Controller / route / game | none | No current live PASS |

The first native smoke failed (missing bound resource); a1-native-smoke-first-failure.log preserves it. Fixed implementation passed; the later cross-process smoke verifies the native protocol separately. C++ custom business modules remain unverified. Tools require Windows/x64 where stated. SDK 10.0.402 and CMake were found outside PATH; the earlier SDK-absent diagnosis is resolved.

Independent review of b2402a7 accepted A0 historical inventory and found B1/B2 defects in the prior CI toolchain and provenance. Treat older evidence as historical. The replacement CI must assert SDK 10.0.402 and match the checkout, head and base SHAs. B3 remains tracked in docs/engineering/A12_NUGET_SECURITY_GATE.md.

A2 production client readiness: [owned-window capture and test pipe peer](a2-production-ipc.md) passed at 120 DPI. Locked build and 21 core tests passed. Awaiting native host and cross-DPI evidence.

A3 [native wire verification](a3-input-protocol.md) passed on x86 and x64. Proto Input dispatch and game validation remain pending.

A3 x86/x64 [host lifecycle and Windows IPC](a3-input-protocol.md) passed offline, including invalid client bounds, cleanup and timeout cancellation.

A3 [P8.3 sequence and connection loop](a3-input-protocol.md) passed x86/x64 fixture replay, release and disconnect cases. The concrete historical backend remains pending.

A4 [window selection checkpoint](STAGE_A4_REVIEW.md) covers unresolved candidates and selection invalidation with offline regression tests.

A4 [shared screenshot test](STAGE_A4_REVIEW.md#shared-screenshot-test) compiles into the desktop client. Preview coordinate regressions passed within the 27-test core suite. Live validation remains pending.

A5 [MPE workspace checkpoint](STAGE_A5_REVIEW.md) passed the v2.1.3 loopback Pipeline JSON read. Runtime, recognition and input alignment remain pending.

A3 [input protocol](a3-input-protocol.md) passed idle, partial-frame and disconnect coverage on x86 and x64. [A2/A3 live checklist](A2_A3_LIVE_ACCEPTANCE.md) records pending real-client gates.

A2 [same-monitor scale retest](a2-display-scale-retest.md) verified read-only live raw GDI dimensions and owned-window lifecycle/coordinate checks at 150% and 125%.

A3 [native target checks](a3-input-protocol.md) passed with real owned Windows HWNDs on x86 and x64, including physical bounds and window replacement.

A3 [archived P8.3 backend through the native host](a3-input-protocol.md#archived-backend-through-the-native-host) passed two real owned-window IPC/Click/detach cycles on Windows. Game-mode activation and input remain pending.

A6 [GameStateReader checkpoint](STAGE_A6_REVIEW.md) passed C1 recorded-byte player and map resource decoding and synthetic session/cache tests.

A6 [Q registry](STAGE_A6_REVIEW.md) passed three-member C1 replay and synthetic stale membership, bounds and session isolation tests.

A6 [Windows memory source](STAGE_A6_REVIEW.md) passed owned-process identity, inaccessible range, exact-length read and exit checks.

A6 [named entity replay](STAGE_A6_REVIEW.md) decoded the archived NPC, monster and item signatures and candidate coordinates.

A6 [runtime qualification](STAGE_A6_REVIEW.md) passed the synthetic signature/status tests. Live file fingerprint matched the earlier audit and Windows denied the runtime read handle.

A7 [recognition Agent](STAGE_A7_REVIEW.md) passed six offline recognitions through real Maa Agent IPC, including three native branches and isolated details.

P6.12 [自有窗口](P612_OWNED_FIXTURE.md) 已通过本地 Maa Win32 Controller、周期线程、同窗并发拒绝及双窗口隔离测试。真实 QQ幻想原线程执行未验证。

P6.12-C [专项验收记录](P612_CODECAVE_FIXTURE.md) 为 `NOT_VERIFIED`。已复验 `131dfba` 的自有窗口和 Agent 基线。缺少 Code Cave 安装、原线程执行及恢复证据。

P6.12 [本地 x86 和 PE32 验证](P612_X86_LOCAL_ANALYSIS.md) 覆盖字节数组编解码、磁盘文件校验、进程内 ABI 测试和 Maa 移动诊断。P6.12-C 专项状态继续为 `NOT_VERIFIED`。

## 2026-12-06 状态修订（新增验收记录，历史行保留）

上表中 `P6.12-C NOT_VERIFIED`、`No current live PASS`、`Controller / route / game | none` 等行自此仅代表其记录时点；以下为当前有效证据，不删除历史。

| Area | Evidence | Result and exact scope |
|---|---|---|
| A04 / `QQFO_MoveTo` 实机功能 | [A04_MOVETO_LIVE_ACCEPTANCE.md](A04_MOVETO_LIVE_ACCEPTANCE.md)；原始日志 `outputs/p83/MaaQQFO-P8.3-read-only-win-x64/logs/log-20261206.log` :495, 1278, 1350, 1400-1420 | **`PASS — User-confirmed live functional acceptance` / `LIVE_TEST_PASS`**：真实客户端 pid 4804，绑定后 cave 安装成功，三次 `move_submitted`，目标 (8500,5500) 世界坐标逐帧收敛至 distance=0、`QQFO_CheckPosition matched`、任务 `SUCCEEDED`。**前两次较远目标投放成功但未位移**，如实记录为投放≠到达 |
| A04 上层调用契约 | [A04_MOVETO_CONTRACT.md](../engineering/A04_MOVETO_CONTRACT.md) | 输入/坐标系/绑定/状态/到达责任/Pipeline 调用/导航复用方式；后端代码 = `de129776` |
| 当前 A04 Pipeline 配置 | `QQFO/P81Resources/pipeline/moveto.json` | **`LIVE_TEST_PASS`（用户实测确认）**：17:04 起「命令即完成」配置已在 GUI 按最短流程确认——投放后任务立刻结束、无等待无复核节点、界面只有两个输入框。见 [A04 实机验收记录](A04_MOVETO_LIVE_ACCEPTANCE.md) §5。00:47 日志属旧配置，仅作历史证据 |
| 工程接续审计 | [WORKBUDDY_PROJECT_AUDIT.md](../engineering/WORKBUDDY_PROJECT_AUDIT.md) | 架构、git 状态、能力分级、阻塞、核心文件 SHA-256 |
| A8 导航 | [A8_NAVIGATION_PLAN.md](../engineering/A8_NAVIGATION_PLAN.md) | `IN_PROGRESS`；能力盘点、分层测试与未覆盖范围 |
| A8 V3 施工与 C 级离线验证 | [A8_V3_C_LEVEL_EVIDENCE.md](A8_V3_C_LEVEL_EVIDENCE.md) | `OFFLINE_PASS`：Release 0 错误 0 警告、91 项纯计算断言、300 节点链 / `next` 候选 / 长链停止、规划动作 `QQFO_NavigatePlan` 运行时链注入端到端（21 次 R15 回调、失败传播 status=4000）。**E 级真机未验、真机路线数据未填**，不产生任何 live PASS |
