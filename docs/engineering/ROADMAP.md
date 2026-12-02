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
