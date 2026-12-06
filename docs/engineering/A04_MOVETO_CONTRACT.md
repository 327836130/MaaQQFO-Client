# QQFO_MoveTo 上层调用契约（A04）

- 版本：2026-12-06 / 对应提交 `de129776`
- 依据：当前工作区源码 + [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md)
- 约束：本文件描述**已通过实测**的后端能力，不改变任何参数或业务语义；P611 两个核心文件保持原样。

## 1. 能力与责任边界

`QQFO_MoveTo` 是 **一次移动请求投放**的 Custom Action：把目标世界坐标写进 code cave 数据区、最后置 `State=Pending(1)`，然后立即返回。它**不等待、不观测、不判断到达**。

> **坐标已投放 ≠ 角色已到达，也不等于一定发生位移。** 实机记录中前两次较远目标 `move_submitted` 后 10 秒坐标未变；第三次才逐帧到达。到达状态必须由实际位置观测确认。

## 2. 输入

`custom_action_param` 是 JSON 对象，由 `MoveAction.Run`（`MoveExecutor.cs:32-52`）解析：

| 字段 | 类型 | 必填 | 说明 |
|---|---|---|---|
| `x` | int 或数字字符串 | 是 | 目标**世界坐标** X |
| `y` | int 或数字字符串 | 是 | 目标**世界坐标** Y |
| `mode` | string | 否，默认 `absolute` | 只允许 `absolute`；`relative` 返回 `invalid_parameter` |
| `coordinate_space` | string | 否，默认 `world` | 只允许 `world`；`display` 返回 `invalid_parameter` |

- 旧 JSON 里的 `tolerance` / `timeout_ms` 由 `JsonDocument` 按名取值，**天然被忽略**，不报错、不做范围校验（`MoveParameterLimits` 已删除）。
- x/y 留空或空白字符串 → `FormatException` → `invalid_parameter`。界面默认值是空格，**调用方必须填**。
- 不支持增量坐标、不支持界面格坐标。`QQFO_CheckPosition` 支持 `coordinate_space: "display"`（世界坐标 `Floor(x/40)`），但那是复核能力，与 MoveTo 入参不通用。

## 3. 坐标系与角色绑定关系

- 坐标系：**绝对世界坐标**，`Absolute` 模式下 0x04/0x08 两个 DWORD 直接就是目标 X/Y，cave 把它们搬进 Point(0x10/0x14) 后调用原生函数，不做当前位置换算。
- 调用前置：必须已完成 A01 选择人物、A02 绑定人物。`AbilitySession.Submit` 要求 `_moveTo != null && _binding != null && controller != 0`，否则 `move_not_ready`。
- Controller HWND：每次动作从 Maa 原生回调取 `Adapter.ControllerWindow(context)` → `SessionActionContext.ControllerHwnd`，不是屏幕坐标/窗口标题/进程枚举。`QQFO_MoveTo.SameBinding(hwnd)` 每次复核 HWND、PID、`Started`(FILETIME)。
- 角色身份：绑定时 `Install` 注入 `reader.ModuleBase`、`Client.Started`，`CtCaveSession.ResolveRole` 现场解析 Role 指针并写入 cave 数据区；角色不是 MoveTo 的第三个入参。
- 多窗口：一个 MFA 实例一个 Agent 进程；`CharacterLease` 按 `{Pid}-{Started}.lock` 占角色，`{Pid}-{Started}.cave.lock` 防止跨进程对同一客户端重复安装 cave；安装失败完整回滚但**不推翻只读绑定**。

## 4. 返回状态

`AbilityResult(success, status, receipt)` → `IMaaCustomAction.Run` 的 bool，`true` 走 `next` 成功分支。

| 类别 | status | Outcome | bool | 含义 |
|---|---|---|---|---|
| 成功 | `move_submitted` | `Completed` | true | **仅表示请求已投放**；receipt.phase=`Submitted`，`final`/`observedIntermediate`/`stopConfirmed` 恒 null/false，不合成到达证据 |
| 参数 | `invalid_parameter` | `Rejected` | false | x/y 缺失/非法、mode/space 不支持 |
| 未就绪 | `move_not_ready` | `Rejected` | false | 未绑定、cave 未安装或现场不一致 |
| 忙 | `move_busy` | `Rejected` | false | 请求槽 Pending/Running、同会话动作占用；**不会覆盖前次请求** |
| 取消 | `move_cancelled` / `action_cancelled` | `Cancelled` | false | Maa 停止 或 `ActionLifetime.Invalidated` |
| 失败 | `move_failed` / `controller_window_mismatch` / `client_changed` | Failed / Rejected | false | 异常、窗口不匹配、会话失效 |
| 超时 | — | — | — | **A04 没有超时状态**：后端不等待。超时是上层复核/导航模块的责任 |

receipt 里的 `start` / `target` 是投放时的坐标快照，**不是到达证据**。

## 5. 到达判断责任

- 唯一实现：`QQFO_CheckPosition`（R06，`Perception.cs:83-94`），读 `Role+0x23EC/0x23F0` 得到世界坐标，按 `distance <= tolerance` 判定，默认 `tolerance = 0`。
- 陷阱：`target` 为空（`x`/`y` 都不传）时 `Point(query)` 返回 null → `distance is null` → **恒 matched**，会造成假到达。复核节点必须显式传 x/y 与合理容差。
- 当前 A04 节点**不挂**复核节点（`pipeline/moveto.json` 只有 `Test_A04_MoveTo`，无 `next`）。要判到达，由调用方在自己的 Pipeline 里显式挂 `QQFO_CheckPosition` 节点并配 `timeout` / `tolerance`。

## 6. Maa Pipeline 如何调用

```json
// pipeline/moveto.json
{ "Test_A04_MoveTo": { "action": "Custom", "custom_action": "QQFO_MoveTo",
                        "pre_delay": 0, "post_delay": 0 } }
```

```json
// interface.json（节选）
{ "name": "A04 前往指定坐标", "entry": "Test_A04_MoveTo", "option": ["A04_target"] }
// A04_target.pipeline_override: {"Test_A04_MoveTo": {"custom_action_param": {"x": "{x}", "y": "{y}"}}}
```

命名遵循验收清单：`A04` / `QQFO_MoveTo` / `Test_A04_MoveTo` / `A04 前往指定坐标` / `A04_target`；status 小写 snake_case。

## 7. 后续导航模块（A8 / C04）如何复用

1. 把 `QQFO_MoveTo` 当作**单步投放原语**，不要重写 cave、不要复制 P611 执行逻辑、不要另建移动执行器。
2. 每次投放后必须**重新读取实际位置**（`QQFO_CheckPosition` 或等价只读观测），再决定是否到达/重规划。
3. 用 `distance <= tolerance` 判到达；用「连续 N 次位置未变化」判停滞；失败原因要能在日志中定位（目标不可达、地图不匹配、槽忙、超时、取消）。
4. 有界重试：明确 `max_steps` / `timeout_ms` / `step_timeout_ms`，禁止无限循环；每步检查 Maa 停止与会话失效。
5. `move_busy` 表示本会话已有请求在途，遵循既有会话规则，不要并发投放。
6. 目标地图不匹配时禁止盲目移动：先用 `QQFO_CheckMap`（R05）与 `QQFO_CheckReachable`（R15，已有网格 A* 但只返回布尔）做前置检查。
7. 调度放在 Maa Pipeline 层，Agent 只提供原子能力（MaaFramework 是唯一顶层编排器）；导航的 E 级真机验收由项目负责人执行。
