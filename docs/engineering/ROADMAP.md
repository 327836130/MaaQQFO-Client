# Roadmap

P8.3.1 自有进程 Action 工程回归通过。外部进程 Code Cave 和 A04/A07 迁移保持阻塞。R17 与 A08 暂停开发。[P8.3.1 专项记录](../validation/P831_ACTION_TEST.md)

P8.3 只读预览 `VERIFY_PENDING`。R16 可验收，R17 提供缓存诊断。六项注入型 Action 和两个综合入口阻塞。[P8.3 验收记录](../validation/P83_ACCEPTANCE.md)

P8.2 `VERIFY_PENDING`。已完成双开实机取证与阶段验收报告。当前保留同窗关键字初始化、0.2.1 实机反馈和未覆盖场景的待验证项。[阶段验收报告](../validation/P82_ACCEPTANCE.md)

2026-12-01 P8.1 `VERIFY_PENDING`。C# Agent 首批七项能力和八个 MAA 入口已接入。用户实测单开初始化、解绑和停止已有通过记录。剩余实机验收包括双开、错绑、重登与性能。其余 62 项等待首批验收。

| Stage | Status | Next acceptance gate |
|---|---|---|
| A0 | PASS | Independent acceptance of historical asset inventory and evidence classification only. |
| A1 | VERIFY_PENDING | B1/B2 Windows CI passed and artifacts verified. Independent re-review pending. |
| A2 | IN_PROGRESS | Owned-window capture and IPC passed at 125% and 150%, and live raw GDI dimensions matched at both scales. Cross-monitor DPI and native host integration remain. |
| A3 | IN_PROGRESS | Archived P8.3 backend passed owned-window IPC, click and reconnect. Production launch, activation handling and game Click remain. |
| A4 | IN_PROGRESS | Window selection and shared screenshot test implemented. Verified role identity, remaining diagnostics and configuration acceptance remain. |
| A5 | IN_PROGRESS | MPE v2.1.3 resource file access verified. Shared QQFO controller and recognition/debug compatibility remain. |
| A6 | IN_PROGRESS | Offline layout and entity checks passed. Live C1 qualification is blocked by read access; wider coverage remains. |
| A7 | IN_PROGRESS | Six C++ Agent recognitions and native Pipeline branching passed offline. Live GameStateReader wiring and validation remain. |
| A8 | NOT_STARTED | Navigation |
| A9 | NOT_STARTED | NPC and pickup |
| A10 | NOT_STARTED | Buff/combat/fishing |
| A11 | NOT_STARTED | Multi-instance recovery |
| A12 | NOT_STARTED | Reproducible release, live acceptance and NuGet security gate |

P6.12 专项：自有 x86 周期线程移动和 Maa 自动验证已通过。完整 Memory.dll 原线程执行框架未验收。见 [专项记录](../validation/P612_OWNED_FIXTURE.md)。

## 2026-12-06 状态修订（新增记录，历史条目保留）

以下为当前有效状态；上文表格与 P6.12 段落中的 `NOT_VERIFIED` / `executor_unavailable` 类表述自此仅代表其记录时点，不删除、不改写。

| Stage / 能力 | 当前状态 | 证据 |
|---|---|---|
| A04 / `QQFO_MoveTo` | **`PASS — User-confirmed live functional acceptance`**（`LIVE_TEST_PASS`） | [实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md)，接口契约 [A04_MOVETO_CONTRACT.md](A04_MOVETO_CONTRACT.md) |
| A4 当前 A04 任务配置（17:04 起「命令即完成」） | **`LIVE_TEST_PASS`**（用户实测确认） | 项目负责人已按最短流程确认：投放后任务立刻结束、无复核节点、界面只有两个输入框。见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md) §5 |
| A7 | `IN_PROGRESS`（历史 C++ Agent 六项 recognition 为离线证据；当前 C# Agent 走 `QQFO_*` 命名） | [STAGE_A7_REVIEW.md](../validation/STAGE_A7_REVIEW.md) |
| A8 | `IN_PROGRESS`（V3 已施工，C 级离线通过；E 级真机与真机路线数据待项目负责人） | [A8 V3 设计](A8_NAVIGATION_DESIGN_V3.md)、[施工与 C 级离线证据](../validation/A8_V3_C_LEVEL_EVIDENCE.md)、[A8 实施计划](A8_NAVIGATION_PLAN.md)、[工程接续审计](WORKBUDDY_PROJECT_AUDIT.md) |
| A9–A12 | `NOT_STARTED` | 保持原表 |
| P8.3 对话选项 / 业务 Action / 综合 Pipeline | `BLOCKED`（保留独立任务状态） | [P83_ACCEPTANCE.md](../validation/P83_ACCEPTANCE.md) |

历史基线：`phase/A0-inventory` @ `de129776`（记录时点）；后续提交见 `git log`。P611 两个核心文件保持原样、只读。
