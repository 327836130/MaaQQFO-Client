# Blockers and pending gates

- P8.3 的注入型 Action 和综合 Pipeline 阻塞，R17 缓存须取得与当前界面选项的归属证据。R16 及 R17 诊断可独立实测。[P8.3 验收记录](../validation/P83_ACCEPTANCE.md)

- P8.2 新增能力及配置组合等待授权实机。当前普通权限下游戏读取返回 Windows 错误 5，测试锁、自有内存与原生 Agent 通信已经跑通。

- P8.1 普通环境读取实机返回错误 5。授权单开已完成冷启动初始化、解绑、停止和性能采样。仍需双开、错绑、重登、进程退出和多开性能实测。[实测说明](../validation/P81_MAA_TEST.md)

- Independent review accepted A0 within its historical scope. B1/B2 corrections in [draft PR #1](https://github.com/327836130/MaaQQFO-Client/pull/1) passed CI 45190167862 and require independent A1 re-review.
- A2 passed owned-window GDI, FramePool and production IPC checks at 120 and 144 DPI. QQ幻想 raw GDI frame dimensions matched the client rectangle at both Windows scales. Native host integration and connected/cross-monitor DPI transitions remain.
- Persistent Automation and first game injection/admin components require explicit authorization under P9 §7.
- B3 remains open at the [A12 NuGet security gate](A12_NUGET_SECURITY_GATE.md).
- A4 role name, map and stable ID need validated per-session state evidence. Window fallback and shared test entry points can proceed independently.
- A5 upstream MPE v2.1.3 Win32 debugging constructs its own controller. Resource access passed independently; the shared QQFO controller and runtime compatibility need integration before live editor Click tests.
- A6 live C1 qualification: basic QQ幻想 process metadata is readable and its file digest matched the early audit. Windows denies the read-only process handle with error 5. Live layout and scene verification remain open.

P6.12 尚缺跨进程 Code Cave、指令改写与外部地址配置的实现与证据。正式 QQFO_MoveTo 返回 executor_unavailable。自有窗口可独立验收。
