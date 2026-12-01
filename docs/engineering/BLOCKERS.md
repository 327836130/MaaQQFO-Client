# Blockers and pending gates

- P8.1 普通进程对实机申请 `PROCESS_VM_READ` 仍返回 Windows 错误 5。用户在授权环境已成功读取并选择人物。A02 读取跨进程 Controller 的异常已修复并通过自动回归，等待用户复测绑定、解绑和双开。详见 [实测说明](../validation/P81_MAA_TEST.md)。

- Independent review accepted A0 within its historical scope. B1/B2 corrections in [draft PR #1](https://github.com/327836130/MaaQQFO-Client/pull/1) passed CI 45190167862 and require independent A1 re-review.
- A2 passed owned-window GDI, FramePool and production IPC checks at 120 and 144 DPI. QQ幻想 raw GDI frame dimensions matched the client rectangle at both Windows scales. Native host integration and connected/cross-monitor DPI transitions remain.
- Persistent Automation and first game injection/admin components require explicit authorization under P9 §7.
- B3 remains open at the [A12 NuGet security gate](A12_NUGET_SECURITY_GATE.md).
- A4 role name, map and stable ID need validated per-session state evidence. Window fallback and shared test entry points can proceed independently.
- A5 upstream MPE v2.1.3 Win32 debugging constructs its own controller. Resource access passed independently; the shared QQFO controller and runtime compatibility need integration before live editor Click tests.
- A6 live C1 qualification: basic QQ幻想 process metadata is readable and its file digest matched the early audit. Windows denies the read-only process handle with error 5. Live layout and scene verification remain open.
