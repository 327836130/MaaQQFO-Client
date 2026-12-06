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

## 2026-12-06 状态修订（新增记录，历史条目保留）

- **已解除**：上条「跨进程 Code Cave / executor_unavailable」阻塞。`QQFO_MoveTo` 已在真实客户端实机通过（`PASS — User-confirmed live functional acceptance`），见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md)。该结论不改写历史条目本身。
- **仍开放（第 1 项为当前主要阻塞，第 3 项为未覆盖范围提醒）**：
  1. A8 V3 / V3.1 已按 [设计](A8_NAVIGATION_DESIGN_V3.md)（含 §9 运行时重规划）施工并完成 C 级离线验证（110 项纯计算断言、300 节点链 / next 候选 / C4 入口失败语义 / 长链停止、入口与链中间两处运行时链注入端到端），见 [施工与 C 级离线证据](../validation/A8_V3_C_LEVEL_EVIDENCE.md) §6。`maps.json` 已填首组真机数据。**剩余阻塞**：E 级真机验收、`routes.json` 循环 waypoints、网格吸附接入、深层子链失败回退、运行时几百节点注入压测、多跳跨图、p83 包 Agent 二进制覆盖（MFA 运行中 DLL 被锁，需先关闭 MFA）。
  2. `verify_recognition_agent.py --p81` 业务断言全过后的 teardown 固定抛 `OSError WinError 0xe06d7363`；p82/p83 两套 runtime 一致，未做干净基线对照，脚本未跑到退出码 0。
  3. 当前 A04 任务配置（17:04 起无复核节点）已由项目负责人实测确认、不再是阻塞；多窗口双装、解绑卸载、地图切换后移动、任务中途停止等实机场景仍未覆盖，保持开放。
- P8.3 对话选项归属、六项注入型 Action、两个综合入口；A1 独立复核；A6 live C1 读取错误 5；B3 NuGet 门禁 —— 均保持原有阻塞状态，未因本次登记解除。
- 工程遗留：`interface.json` name/version 未升阶段号、`p81-provenance.json` 哈希过时、`tools/build_p81.ps1` 引用已删 fixture 依赖。
