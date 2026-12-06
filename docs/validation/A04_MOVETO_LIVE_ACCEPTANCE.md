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
- **配置差异**：实测时 `moveto.json` 含 `Test_A04_MoveTo → Test_A04_MoveTo_Check(timeout 10000)`，`A04_target` 带 `tolerance` 输入框。2026-12-06 17:04 起 A04 改为「命令即完成」（只有 `Test_A04_MoveTo`、无 next、无容差输入），**当前 A04 任务级配置属 `LIVE_TEST_PENDING`**；但底层 `QQFO_MoveTo` 后端、`P611Cave.cs`、`P611OfflineRun.cs` 未变，能力结论不受影响。
- **未覆盖范围**：多窗口并发双装、解绑时 cave 卸载/lease 释放、地图切换后移动、任务中途 Maa 停止、长时间多次连续投放、非管理员权限、不同客户端版本。这些均未在本次日志中出现，不标 PASS。
- 本记录不产生「P611 原始独立实现成果外推」的结论，也不把离线 fixture 结果当作真实游戏验收。

## 4. 复现入口（仅供参考，本次未复跑）

管理员启动 p83 包 `MFAAvalonia.exe` → 选 QQ幻想 Win32 controller → A01 → A02 → 勾选「A04 前往指定坐标」→ 填 x/y → 观察 Agent stdout 的 `QQFO_MoveTo` JSON；若要判到达，需自行在别的 Pipeline 显式挂 `QQFO_CheckPosition` 复核节点（当前 A04 不挂）。

## 5. 当前配置的最短确认流程（待项目负责人执行）

- **状态**：当前 17:04 起「命令即完成」的 A04 Pipeline 配置维持 **`LIVE_TEST_PENDING`**。原因：改资源之后 GUI 没有跑过；§2 的 00:47 实机日志属于改资源**之前**带 `Test_A04_MoveTo_Check` 的旧配置，不能作为当前任务级配置的实测证据；后端 `QQFO_MoveTo` / `P611Cave.cs` / `P611OfflineRun.cs` 虽未变，也不能据此推断 GUI 任务链行为。
- **口径确认（2026-12-06 19:13，项目负责人）**：助手不得替用户标确认。用户确认的是「下面这条最短确认流程成立、且只能由用户本人点」，**不是**已完成 GUI 实测。此前把 ① 登记为 `LIVE_TEST_PASS` 属助手过度解读，已由 `f328d2a7` 撤回。
- **最短确认（只能由项目负责人执行）**：
  1. **重启 MFA**（改资源后必须重读 `interface.json`）。
  2. **绑定**：A01 选择人物 → A02 绑定人物。
  3. 勾选「**A04 前往指定坐标**」。
  4. 填 **x / y**（默认空格会被解析为 `invalid_parameter`）。
  5. 观察：Agent 回 `move_submitted`，任务**不转 10 秒、立刻结束**；界面**只有两个输入框**（无容差/超时输入）。
- 判据全部满足后，由项目负责人明确给出确认，助手再据用户确认登记状态；在此之前一律不写 PASS。助手不代跑、不代点、不代标。
