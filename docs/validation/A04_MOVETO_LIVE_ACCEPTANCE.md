# A04 / QQFO_MoveTo 实机功能验收记录

- 登记日期：2026-12-06
- 状态：**`PASS — User-confirmed live functional acceptance`**（`LIVE_TEST_PASS`）
- 依据：《MaaQQFO 项目 Workbuddy 接续开发总任务书 V1.0》§二特别说明 + 第二阶段；由项目负责人确认实测通过。
- 本记录为**新增验收记录**，不删除也不改写 `P612_CODECAVE_FIXTURE.md` / `HANDOFF.md` / `BLOCKERS.md` / `EVIDENCE_MATRIX.md` 中的历史 `NOT_VERIFIED` / `executor_unavailable` 条目；那些条目自此仅代表其记录时点。

## 1. 运行配置与版本

| 项 | 值 |
|---|---|
| 宿主 | MFAAvalonia v2.16.4 GUI（管理员权限），`outputs/p83/MaaQQFO-P8.3-read-only-win-x64/MFAAvalonia.exe` |
| Agent | 自包含 `p81-agent/QQFO.P81Agent.exe`（net10.0-windows x64） |
| 资源 | `interface.json` + `p81-resource/pipeline/{p81,moveto}.json`（2026-12-06 00:40 命名版） |
| 目标客户端 | `qqfo.exe`，pid 4804，hwnd 1314316，标题「QQ幻想之龙飞凤舞(4.76） 客户端版本号:10.1.14.148」 |
| 角色 | 「午夜探戈」，runtimeId 243293869，Lv60，地图「龙城」，mapResource 7 |
| SDK / 构建 | .NET SDK 10.0.404 / Release |
| Git | 实测发生在 **2026-12-06 00:43–00:48**，当时 HEAD 为 `54cda356`，工作区含 00:25 施工与 00:40 命名改动（尚未提交）。这些改动于 17:23 以 `de129776` 入库；此后未再修改任何 C# 代码，`de129776` 中的 `QQFO_MoveTo` 后端与实测二进制一致。**17:04 的 A04 Pipeline 资源变更发生在实测之后** |
| 执行方式 | 项目负责人在 MFAAvalonia GUI 中操作，无命令行；本次登记**未复跑**实机测试 |
| 日志位置 | `outputs/p83/MaaQQFO-P8.3-read-only-win-x64/logs/log-20261206.log`（187 KB）、`debug/maafw.log`（8.3 MB）。两者为发布包运行产物，未纳入 git |

## 2. 实测步骤与结果

1. A01 选择人物 → A02 绑定人物：`QQFO_BindCharacter {"success":true,"status":"bound"}`（日志 `:495`）。同段 `QQFO_CheckBinding binding_valid`、`QQFO_GameReady ready`（`:502`、`:509`）。日志中**未出现** `MoveTo install declined`，即 cave 随绑定安装成功。
2. 勾选「A04 前往指定坐标」，依次填入三组目标，每次投放均得到 `QQFO_MoveTo {"success":true,"status":"move_submitted","phase":"Submitted","outcome":"Completed","elapsedMs":0}`：

| 次序 | 时间 | 目标 (x,y) | 投放结果 | 位置观测 |
|---|---|---|---|---|
| 1 | 00:47:08.595 | (7600, 5400) | `move_submitted` / Completed | 10 秒内世界坐标恒 (8688,5000)，distance 恒 1159.20，`CheckPosition no_match`，任务超时失败 |
| 2 | 00:47:29.854 | (7600, 5500) | `move_submitted` / Completed | 同上，distance 恒 1197.39，`no_match` |
| 3 | 00:47:46.547 | (8500, 5500) | `move_submitted` / Completed | (8688,5000) → (8686,5002) → (8618,5185) → (8545,5377) → (8500,5500)，distance 1197.39 → 531.60 → 336.38 → 130.97 → **0**，`QQFO_CheckPosition {"success":true,"status":"matched"}` |

3. 任务结局：`停止前状态：SUCCEEDED`、`任务已全部完成！(用时 0h 0m 3s)`（日志 `:1410-1420`）；00:48:18 应用正常关闭。
4. 关键日志行：`:1278`（第 1 次投放）、`:1280-1309`（第 1 次复核）、`:1350`（第 2 次）、`:1400`（第 3 次）、`:1402-1409`（第 3 次逐帧位置与到达）。

## 3. 验收结论与边界

- **能力结论**：`QQFO_MoveTo` 在真实 QQ幻想客户端中完成「绑定 → 安装 cave → 接收世界坐标 → 投放移动请求 → 角色实际位移 → 到达目标」的完整链路，`LIVE_TEST_PASS`。
- **到达证据**来自 `QQFO_CheckPosition`（R06）对 `Role+0x23EC/0x23F0` 的实际读值，不是 `MoveTo` 自报。`move_submitted` 仅表示请求已投放。
- **如实记录的反例**：前两次较远目标投放成功但未观察到位移，10 秒后复核超时。这证明「投放成功 ≠ 一定移动 ≠ 已到达」；A8 导航必须处理停滞/不可达，不能把 `move_submitted` 当作移动完成。
- **配置差异**：实测时 `moveto.json` 含 `Test_A04_MoveTo → Test_A04_MoveTo_Check(timeout 10000)`，`A04_target` 带 `tolerance` 输入框。2026-12-06 17:04 起 A04 改为「命令即完成」（只有 `Test_A04_MoveTo`、无 next、无容差输入）。**当前配置的任务级 GUI 行为已于 2026-12-06 18:44 由项目负责人确认「投放后立刻结束」**（见 §5）；底层 `QQFO_MoveTo` 后端、`P611Cave.cs`、`P611OfflineRun.cs` 未变，能力结论不受影响。
- **未覆盖范围**：多窗口并发双装、解绑时 cave 卸载/lease 释放、地图切换后移动、任务中途 Maa 停止、长时间多次连续投放、非管理员权限、不同客户端版本。这些均未在本次日志中出现，不标 PASS。
- 本记录不产生「P611 原始独立实现成果外推」的结论，也不把离线 fixture 结果当作真实游戏验收。

## 4. 复现入口（仅供参考，本次未复跑）

管理员启动 p83 包 `MFAAvalonia.exe` → 选 QQ幻想 Win32 controller → A01 → A02 → 勾选「A04 前往指定坐标」→ 填 x/y → 观察 Agent stdout 的 `QQFO_MoveTo` JSON；若要判到达，需自行在别的 Pipeline 显式挂 `QQFO_CheckPosition` 复核节点（当前 A04 不挂）。

## 5. 当前配置的任务级 GUI 行为补充确认（2026-12-06 18:44）

- **确认人 / 方式**：项目负责人在对话中明确确认，原文「当前 A04 无复核节点配置在 GUI 里投放后立刻结束确认，这个已经确认」。按验收清单约定，验收状态只能由用户确认，故本项由助手据用户确认登记，非助手自判。
- **状态**：`LIVE_TEST_PASS — user-confirmed GUI task-level behavior`（当前 A04 Pipeline 配置的任务级行为）。
- **确认范围（严格）**：`pipeline/moveto.json` 只有 `Test_A04_MoveTo`、无 `next`、无 recognition / timeout / 容差输入时，在 MFAAvalonia GUI 中投放 x/y 后**任务立刻结束**，不再等待、不再走任何复核节点。
- **不在本次确认范围内**：本次投放后角色是否位移、是否到达目标（§2 的到达证据来自 00:47 旧配置 + `QQFO_CheckPosition`，不是本次确认）；00:47 日志属于 17:04 改资源**之前**的带 Check 节点配置，未被重跑；多窗口双装、解绑卸载、地图切换后移动、任务中途 Maa 停止、长时间连续投放等实机场景仍未覆盖。
- **证据性质**：用户 GUI 观察确认，本轮**无新增日志文件**、未复跑实机、未修改任何代码或 Pipeline 资源。相关状态文档与台账按此口径同步，历史条目不改写。
- **对 A8 的约束**：A04 节点返回 `true` 即代表「投放完成」且链在此终止，Maa 不会再给任何到达语义。因此导航链**不得**把 A04 的 `next` 当作「已到路点」的传递条件；每个路点的到达判定必须由导航逻辑自己显式调用 R06 `QQFO_CheckPosition`（带目标 x/y 与容差）完成，再决定下一个投放。这正是 C04 动作内部有界循环要解决的问题。
