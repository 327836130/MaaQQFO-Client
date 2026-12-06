# MaaQQFO handoff

P8.3.1：固定 Action 的读回、超时、MAA 停止及恢复已验证。使用 `Test_P831_ActionFixture` 复跑。R17 及 A08 等待后续专项调查。[P8.3.1 证据和复现步骤](../validation/P831_ACTION_TEST.md)

P8.3 只读预览保留 P8.2 基线。R16 实机已完成普通对话开关。R17 任务缓存与界面不一致，守城天神截图上 MaaFramework OCR 成功返回八行。验证窗口定位、截图坐标与对话上下文联动后再验收当前选项。六项业务 Action 与综合 Pipeline 仍阻塞。[P8.3 验收记录](../validation/P83_ACCEPTANCE.md)

P8.2 双开实测已读取两个角色并留下十二项只读样本。0.2.1 反馈与一次查询修复已通过自动回归。实机结论、未覆盖范围和证据索引见 [阶段验收报告](../validation/P82_ACCEPTANCE.md)。

P8.2：以 `d996e51` 保留 P8.1 基线。新包使用 `tools/build_p81.ps1` 构建，实测使用 [P82_MAA_TEST.md](../validation/P82_MAA_TEST.md)，更新后验收台账在 `outputs/p82/`。先验收双开占用与切图，再执行十二项只读感知实测。

2026-12-01 P8.1：先读 [实测及性能记录](../validation/P81_MAA_TEST.md)。使用 `tools/build_p81.ps1` 发布包。单开冷启动初始化、解绑、停止和 R02/R03/R04 性能已记录。首次选角窗继承隐藏启动状态的问题已修复并加入回归。下一实机检查点是双开错绑、切换角色、会话失效和多开性能。验收 Excel 副本在 `outputs/p81/`，PR #1 保持 Draft。

- Branch: `phase/A0-inventory`, fork `327836130/MaaQQFO-Client`, upstream MFAAvalonia tag `v2.16.4` (`edfb87ac7a049a50b7921658cc206265c8b9e4e5`).
- Resume with `git status`, ROADMAP, PROGRESS, BLOCKERS and EVIDENCE_MATRIX. Preserve the three original untracked bootstrap documents.
- A0: historical asset inventory, P3/D1 evidence, P8.3 and C1/C2 checks recorded. A1: locked Windows x64 build, 15 core tests, native Agent handshake, archive checksum and GUI start/exit verified. See STAGE_A0_REVIEW.md and STAGE_A1_REVIEW.md under docs/validation.
- [Draft PR #1](https://github.com/327836130/MaaQQFO-Client/pull/1) targets `qqfo/stable-v2.16.4`. [Windows CI](https://github.com/327836130/MaaQQFO-Client/actions/runs/44521355518) passed on `2f5340f`, with development bundle artifact 14527309277 and test results artifact 14527329931. Check the latest PR run for subsequent changes. Independent review remains pending.
- A2: run `python tools/controller_coordinate_smoke.py bin/AnyCPU/Release/runtimes/win-x64/native` using 64-bit Python. Real 5.14.3 DLL with offline callbacks verifies four screenshot modes and 16 mappings. Next: owned Windows test window, resize/DPI and lifecycle, then connect the production Custom Controller factory. Current fixture contains no game integration.
- Local pinned SDK: `../17.MaaQQFantasy/debug/dotnet-sdk/dotnet.exe`. Local x64 Python: `../17.MaaQQFantasy/.venv/Scripts/python.exe`.

The two queued commits were pushed to PR #1 through the user-provided per-command parameters `-c http.proxy=http://127.0.0.1:7890 -c http.version=HTTP/1.1`. Use these with `git` if direct GitHub HTTPS is unreachable and the proxy is running. Fresh Fork clone build and tests at `8fcf630` passed. Cross-process Agent smoke subsequently passed against the same build. See `docs/validation/a1-fork-clone.md` and check the newest PR run.

A1 additional gates: synthetic resource load and PE architecture checks passed locally. Check latest PR Windows CI jobs and artifact before stage sign-off. Independent review still has no submission.

Independent review dated 2026-11-23 accepted A0 historical inventory only. A1 B1/B2 remediation uses global.json plus tools/record_windows_build.ps1 and needs clean build/CI and independent re-review. A12_NUGET_SECURITY_GATE.md tracks B3. Keep PR #1 draft.

B1/B2 CI passed in run 45190167862. See a1-review-corrections.md and A12_NUGET_SECURITY_GATE.md. A1 remains VERIFY_PENDING. Reproduce A2 with both commands in STAGE_A2_REVIEW.md. Next: production factory/IPC and verified DPI transition. Do not schedule game input until integrated controller is ready for a one-session acceptance plan.

Managed factory smoke added to CI. Continue with a versioned and bounded IPC backend, then register the QQFO factory in MaaProcessor.InitializeController using an explicit controller selection. Test adapter is never selected automatically. Cross-monitor DPI coverage is not available on the current one-monitor setup.

A2 production path uses qqfo_input_session on a Win32 resource profile. Build ManagedControllerSmoke then run tools/owned_window_ipc_smoke.py with SDK executable, built smoke DLL and native directory. 21 core tests passed. Compatible native input host remains A3 work. Keep game-side validation pending P9 authorization.

A3 has native frame validation and replay rejection. Run tools/verify_native_input_protocol.cmd x86 and x64. Next wire the native pipe host and validate a cross-process test peer before game-side input.

Native x86 and x64 fixtures now run end-to-end over Windows named pipes. Reproduce with tools/verify_native_input_protocol.cmd for each architecture, then run the managed smoke with --pipe-fixture artifacts/a3-native/x86.exe or x64.exe. Production host/Proto Input still pending.

A3 reusable InputHostSession.hpp and LocalInputPipe.hpp now handle cleanup, bounds, identity and bounded I/O. The smoke scripts exercise the same code using fixture endpoints. Next connect the reviewed P8.3 backend to InputEndpoint and verify its reset path without a game target before requesting P9 live authorization.

Historical P8.3 fixture recheck is incomplete. Two selftests in artifacts/a3-p83-fixture-8dae84fd82484803b38af035554ecaf3 exited 1 at the desktop stability guard. Preserve the guard and rerun only when the desktop is stable. Current code CI run 45412178095 covers the native host changes.

CI caught an owner mismatch in 45412178095. LocalInputPipe now distinguishes TokenOwner for the .NET owner check and TokenUser for DACL access. Verify the updated PR Windows run on the hosted account.

A3 dispatch sequence now sits in P83InputEndpoint.hpp and uses a provisioned P83Bridge. LocalInputSession.hpp runs the named pipe protocol through that endpoint and is exercised by the managed/native cross-process tests. Next concrete work is to connect the historical P8.3 session, including activation and detach, to P83Bridge. Game execution remains subject to P9.

A3 hosted run 45420020488 and its ZIP/TRX provenance verified. A4 uses the existing device selector and a volatile QQFO window identity (HWND, PID, thread, process creation time). Refresh requires explicit selection after window replacement. The managed `--window-identity` smoke validates same-title window identities and process exit with an owned Windows fixture. Next add the shared test entry points. Only populate role identity after validated state data is available.

A4 Screenshot Test now uses the current QQFO tasker and shares its image coordinate space. Run the core suite for preview mapping and use the steps in `docs/validation/STAGE_A4_REVIEW.md` for a connected instance. Latest role-window baseline CI 45623121781 passed and artifacts were verified. Continue with the remaining A4 diagnostic entry points and the P8.3 historical session bridge recorded above.

A5 pinned editor bridge read a synthetic Pipeline project from a loopback workspace. Rerun with `tools/verify_mpe_workspace.ps1 -Bridge <verified-mpelb.exe>`. Review `docs/validation/STAGE_A5_REVIEW.md` for the bundled runtime and controller gap before wiring editor debugging.

A3 distinguishes idle clients from partial requests; reproduce with both native smoke architectures and managed `--pipe-fixture` checks. Continue with the concrete P8.3 bridge and owned-window attachment/detach verification. The real-client preparation checklist is in `docs/validation/A2_A3_LIVE_ACCEPTANCE.md`.

The archived P8.3 owned-window run now passes. Use the hash, local log and scope in `docs/validation/a3-input-protocol.md` as a retest baseline for the concrete bridge.

A2 same-monitor 150% and 125% results are in `docs/validation/a2-display-scale-retest.md`. Keep live Click, connected DPI transition and cross-monitor acceptance open.

A3 transport now pins its provisioned Win32 target and checks actual client dimensions before dispatch. Run both native verification architectures and managed `--pipe-fixture` checks. The next production dependency remains the concrete P8.3 attach/detach bridge.

A3 owned-only concrete P8.3 bridge now passes through the native transport. Reproduce via `tools/verify_p83_owned_host.ps1` and the local archive. Continue with production provisioning and game-specific activation behavior. Keep actual game attachment subject to P9.

A3 Windows run 45643470432 passed and downloaded artifacts were verified. A6 scene decoder and snapshot cache compile and pass synthetic checks plus hash-verified C1 byte replay. Continue with the qualified read-only Windows source and per-type Q registry decoding. See `docs/validation/STAGE_A6_REVIEW.md`.

A6 Q registry now supplies bounded, double-read member snapshots with raw key/filter data. Use `tools/verify_game_state.cmd` and the archive extractor. Next wire the qualified read-only Windows source and verify per-type fields against C1/C2.

A6 Windows source holds a creation-time-validated process handle and passes the native smoke. Before enabling live reads, identify the exact client build for the C1 offsets. Continue with per-type C1/C2 replay.

A6 named C1/C2 entity replay passes via `tools/extract_c2_entity_replay.py` and `state.exe --entity-replay`. Next qualify the installed client executable and compare a read-only scene capture against the visible game. See `docs/validation/STAGE_A6_REVIEW.md`.

A6 runtime signature probe built and passed offline regressions. `state.exe --qualify-client <pid>` returned access denied before any live reads. Follow the live blocker in `BLOCKERS.md`, and continue development against validated archives and owned fixtures.

A7 Agent offline entry and three Pipeline branches pass via `tools/verify_recognition_agent.cmd` and `tools/verify_recognition_agent.py`. See `docs/validation/STAGE_A7_REVIEW.md` for parameters, details and requirements for the live source.

P6.12 恢复检查点：使用 tools/build_p81.ps1 打包，再运行 python tools/verify_owned_movement.py <包目录>。自有窗口图形界面实测步骤见 docs/validation/P612_OWNED_FIXTURE.md。

P6.12 本地工具与验证命令见 [x86 和 PE32 验证](../validation/P612_X86_LOCAL_ANALYSIS.md)。打包脚本将从当前自有窗口生成静态配置。P6.12-C 保持 `NOT_VERIFIED`。

P6.12-C 后续以当前源码 Release 构建及实际功能分别记录。617e0a1 的外围检查结果见 [P6.12-C 验收记录](../validation/P612_CODECAVE_FIXTURE.md)。正式动作仍返回 executor_unavailable，既有 Fixture 专项回归已结束。

## 2026-12-06 接续检查点（Workbuddy）

- 分支 `phase/A0-inventory`；`de129776` 为接管时历史基线，当前提交与工作区状态以 `git status` / `git log` 为准。恢复顺序：`git status` → `git branch --show-current` → `git log` → [ROADMAP](ROADMAP.md) / [PROGRESS](PROGRESS.md) / [BLOCKERS](BLOCKERS.md) / [EVIDENCE_MATRIX](../validation/EVIDENCE_MATRIX.md) / [工程接续审计](WORKBUDDY_PROJECT_AUDIT.md)。
- **A04 / `QQFO_MoveTo` 已由项目负责人实机验收通过**（`PASS — User-confirmed live functional acceptance`）。完整证据、版本边界与未覆盖范围见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md)；上层调用契约见 [A04_MOVETO_CONTRACT.md](A04_MOVETO_CONTRACT.md)。上文 `executor_unavailable` / `NOT_VERIFIED` 为历史状态，不得再作为当前结论。
- 原始日志在 `outputs/p83/MaaQQFO-P8.3-read-only-win-x64/logs/log-20261206.log`（未入库）；00:47 段落含绑定、三次投放、逐帧位置与到达，属 17:04 改资源之前的旧配置。当前 A04 资源（17:04 起无复核节点）的任务级 GUI 行为**已由项目负责人实测确认**（`LIVE_TEST_PASS`）：投放后任务立刻结束、无等待无复核节点、界面只有两个输入框，见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md) §5。此项已闭合，不再列为待办。
- **受保护文件**：`QQFO/P81Agent/P611/P611Cave.cs`、`P611OfflineRun.cs` 只读，禁止格式化/重构/改代码；每轮开始与结束记录 SHA-256。本轮开始指纹见审计报告 §0。
- **A8 导航 V3 / V3.1 已施工**（2026-12-06 20:10 / 21:00）：`QQFO_NavigatePlan` 纯计算生成有界节点链，链内复用 R05/R06/R08/R15 与 A04；21:00 追加运行时重规划（落点不固定、按地图名判图、切图即转段），见 [A8_NAVIGATION_DESIGN_V3.md](A8_NAVIGATION_DESIGN_V3.md) §9，完整证据见 [A8_V3_C_LEVEL_EVIDENCE.md](../validation/A8_V3_C_LEVEL_EVIDENCE.md) §6。首组真机数据已填 `navigation/maps.json`（龙城 → 龙城南郊，出口 5500,7000；`routes.json` 仍为空）。C 级离线全 PASS（110 项断言），**E 级真机验收由项目负责人执行，助手不代跑、不代标 PASS**。下一步：**关闭 MFA → 把 `artifacts/a8-v31-agent/` 复制进 p83 包的 `p81-agent/`（当前 Agent 二进制因进程占用未覆盖）→ 重启 MFA → 真机验收**；在 Agent 覆盖完成前不要重启 MFA。
- 已知遗留：端到端回归 teardown 抛 `OSError 0xe06d7363`（业务断言全过后）；`interface.json` name/version 仍 `P6.12 / 0.3.2`；`tools/build_p81.ps1` 依赖已删 fixture；PR #1 独立复核 pending。
