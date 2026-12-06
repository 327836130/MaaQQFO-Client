# A8 导航 V2 定案（形态 A + 跨图 + 循环路线）

- 日期：2026-12-06 19:23 / 基线 `b691b0d7`
- 状态：`DESIGN_FROZEN`（方案定案，**未施工、未注册 GUI 任务、未真机验收**）
- 取代关系：本文取代 [A8 导航实施计划](A8_NAVIGATION_PLAN.md) §2 第 4 项「本阶段不做路径拆分」、§3 流程、责任边界段「调度决策留在 Maa Pipeline 可见节点链」、§3 末尾「静态有限链」落地方式；第一批 `NavigationPlanner.cs` / `NavigationSmoke.cs` 的 A/B 级离线断言仍有效。历史条目保留不改。
- **构造方式修订（2026-12-06 19:33）**：项目负责人要求「多复用现有各个 custom、以 Pipeline 方式构造」。本文 §2 的调用落点论证与 §3 的 C# 循环骨架，由 [A8 导航 V3：Pipeline 复用构造](A8_NAVIGATION_DESIGN_V3.md) 取代；本文 §1 的业务定案（跨图 / 循环路线 / 容差 / 步长降级 / 不做清单）与 §4–§8 仍有效。
- 前置：当前 A04「命令即完成」配置**已由项目负责人实测确认**（`LIVE_TEST_PASS`），见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md) §5；A04 是已闭合的可用原子能力，不再列为待办。本文其余内容不产生任何真机 PASS 结论。
- 约束：不改 `QQFO/P81Agent/P611/P611Cave.cs` / `P611OfflineRun.cs` 两个受保护核心文件；不复制 P611 移动实现；不另建绕过 MaaFramework 的顶层调度系统。架构依据：[总体架构设计方案](../../MaaQQFO_总体架构设计方案_V1.0_20261118.md) :254「允许执行动作内部的有限步骤（如逐路点寻路），但不负责跨任务的总体任务队列」、[P9 总开发任务书](MaaQQFO_Codex_总开发任务书_P9_20261118.md) :121 `QQFO.NavigateRoute`。

## 1. 用户拍板项（2026-12-06 19:23）

| 项 | 定案 |
|---|---|
| 形态 | **A：单个 `C04 QQFO_NavigateTo` 动作内部有界逐路点循环**；不用 `OverridePipeline` 动态注入，不用静态有限链 |
| 每次移动的调用落点 | 复用 A04 的**同一条 `Submit` 执行路径**，语义等价、不重复实现移动；不走 `context.RunAction("Test_A04_MoveTo")` |
| 路径规划 | 重规划时算**一次完整 A\***；逐点只做「切点可通行 + 相邻段连通」轻量校验，不做 N 次 250000 预算 A\* |
| 中间点容差 | **先按 100 定**，实测后调整；「越过该点」投影判定本期不做，保留为后续选项 |
| 步长降级 | 投放后观测停滞 → 1000 → 500 → 250，有界；250 仍不动则失败并留证据 |
| 跨图 | 目标图 ≠ 当前图 → `maps.json` 边 BFS → 每跳走到 `exit_point` → 轮询 R05 等 `resource_key` 变化 → 校验 `entry_point` → 下一跳 → 末图到最终目标 |
| 明确不做 | 自动发现出口、自动解析 `ov_transdesc` 坐标、传送 / NPC 对话（属 A9） |
| 切图超时 | 独立 `navigation_map_transition_timeout` |
| 循环路线 | `routes.json` 的 `loop` 执行，`max_cycles` 有界，或由 Maa 停止终止 |
| A04 状态 | 已由项目负责人实测确认（`LIVE_TEST_PASS`），作为已闭合的原子能力直接复用 |

## 2. 「调用 A04」的准确含义（术语对齐）

`Test_A04_MoveTo` 是 **Maa Pipeline 节点 + 注册名**，不是函数。移动实现只有一份，位于节点壳以下：

```
Maa 节点 Test_A04_MoveTo (custom_action = "QQFO_MoveTo")
  -> Program.cs:282-285  AgentAction.Run 的 switch
  -> AbilitySession.RunAction(controller, false, stopping, lambda)   // :218-254 绑定校验 / Actions.Count / SessionActionContext / drain
  -> AbilitySession.Submit(controller, param, stopping)              // :345-357 每次新建轻量 P611MoveExecutor
  -> MoveAction.Run(executor, param, stopping)                       // MoveExecutor.cs:32-52 解析 x/y/mode/space
  -> P611MoveExecutor.Execute
  -> QQFO_MoveTo.Submit(hwnd, x, y)                                  // P611OfflineRun.cs:132-170
  -> PostCore 写 6 字段，最后写 State=Pending(1)
  -> P611MoveStatus.Submitted -> ("move_submitted", Completed) -> Adapter.Report(Program.cs:291)
```

**定案**：C04 动作本身已在 `AgentAction.Run` 内、已持有 `MaaContext` 与 `session`。每个路点需要投放时，直接调用

```csharp
session.Submit(ctx.ControllerHwnd, actionParam, stopping)
```

这与 `Program.cs:282-285` lambda 内的调用**一字不差**，即「复用 A04 的同一条 Submit 执行路径」。C04 外层用 `session.RunAction(...)` 开一次上下文，循环内**不再嵌套** `RunAction`。好处：

- `Actions.Count` 只加一次，`SessionActionContext` 的 `RoleGeneration` / `SceneGeneration` / `IsStopping()` / `ActionLifetime.Invalidated` 贯穿整个循环，停止与会话失效能一路传下去；
- `AbilitySession.cs:344` 注释已明确「每次动作新建轻量 executor，HWND 取本次 Controller；重量级 `QQFO_MoveTo` 按绑定会话复用」，循环内重复调 `Submit` 是既有设计允许的；
- 不重写 cave、不复制 `PostCore`、不新增移动执行器。

**不采用** `context.RunAction("Test_A04_MoveTo", ...)` 的原因（不是能力不行，是副作用）：

1. 二次分发：内层会再进一次 `AgentAction.Run` 的 switch、再走一遍 `RunAction` → `Submit`；
2. 第二份 report：内层 `Adapter.Report` 一次，外层 C04 返回时再 report 一次；
3. `Actions.Count` 嵌套 +1/-1、drain 与 lease 释放时序在嵌套下未测；Custom Action 套 Custom Action 时 `MaaCallbackAccess.Stopping` 的传播路径**未实测**，长循环可能停不干净。

## 3. 形态 A 动作骨架

```
C04 QQFO_NavigateTo(RunArgs)
  -> session.RunAction(controller, false, stopping, ctx => Loop(ctx, request))
Loop:
  校验配置 / 版本键 -> 读 R05 当前图 -> 与 request 目标图比对
  读 R06 当前世界坐标
  规划或复用路径（§4） -> 取下一个切点
  每步检查：MaaCallbackAccess.Stopping(context) + ctx.IsStopping() + ActionLifetime.Invalidated
  投放：session.Submit(ctx.ControllerHwnd, {"x":..., "y":...}, stopping)
  分片轮询（sleep <= 100ms，每片查停止）R06 位置 / R08 移动状态，直到 step_timeout_ms
  判到达（§5）/ 判停滞（§6）/ 判切图（§7）/ 判圈数（§8）
  有界：max_steps / timeout_ms / step_timeout_ms / cycle_timeout_ms / max_cycles
```

- 停止返回 `navigation_cancelled`，**不残留新投放**；已经投放的不回滚（cave 是 fire-and-forget，`move_submitted` 之后原生线程自行执行）。
- 每个 `Submit` 结果按 A04 契约处理：`move_busy` 不并发、`move_not_ready` / `client_changed` / `controller_window_mismatch` 立即失败，不重试覆盖前次请求。
- 失败 status 沿用 `navigation_invalid_parameter` / `navigation_map_mismatch` / `navigation_unreachable` / `navigation_stalled` / `navigation_timeout` / `navigation_step_limit` / `navigation_busy` / `navigation_cancelled` / `navigation_failed`，新增 `navigation_map_transition_timeout` / `navigation_entry_mismatch` / `navigation_route_map_mismatch` / `navigation_route_completed`，全部小写 snake_case。

## 4. 规划与 R15（按用户方案）

- `NavigationReader.cs`（外围文件）新增 `TryFindPath`：在现有 `Search` A\* 基础上返回 `came_from` 与路径点序列。250000 节点预算只在**重规划**时消耗一次。
- 切点：按 world 距离 `step_distance = 1000` 切，**吸附到可通行格心** `(cell + 0.5) * CellWidth`，不能几何等分；`CellWidth` 由 `ReadMap` 内存实读，与 R06 的 display 换算 40 不是一回事。
- 逐点轻量校验：切点 `(flags[y*w+x] & 0xA0) == 0` + 相邻两切点之间的局部连通（有界小预算 A\* 或逐格直线），不做全图 250000 预算 A\*。
- 重规划触发：首次进入、切图落地后、停滞降级后、路径轻量校验失败。**不是每个路点**。
- `QQFO_CheckReachable`（R15）保留为独立原子能力，C04 不把它当逐步判据；其现有 `grid.Paths` 缓存（128 条、1 秒 flags 新鲜度）继续沿用。

## 5. 到达判据

- 中间点与最终目标本期**都按 `tolerance = 100`**，每次显式传目标 x/y；`target` 为空时 `CheckPosition` 恒 matched（假到达陷阱，`Perception.cs:87-93`）。
- 已知风险：中间点 100 容差会「人还没到精确点就投下一个」，长路径可能切弯。参数 `waypoint_tolerance` 独立可调，实测后按用户决定调整或改为「越过该点」投影判定；本期不实现投影判定。
- 判到达一律以 R06 实际读值（`Role+0x23EC/0x23F0`）为准，绝不以 `move_submitted` 为准。

## 6. 停滞与步长降级（纠正触发条件）

**R15 不能当降级触发**。`NavigationReader.cs:50` 的判据是静态网格 `flags`，回答的是「网格上走不走得通」，与「客户端是否真的启动移动」无关。00:47 日志里 (7600,5400) / (7600,5500) 两次投放成功却 10 秒坐标不变，R15 大概率仍返回 `grid_reachable = true`。因此：

| 事件 | 处理 |
|---|---|
| R15 / 轻量校验失败（网格不可达） | `navigation_unreachable`，**不降级**；缩短步长解决不了被墙挡住的格子 |
| 投放后 `step_timeout_ms` 内 R06 坐标变化 < `stall_threshold`，或 R08 `motion_unconfirmed` | 判**停滞** → 触发步长降级 |

降级序列：当前路段 `step_distance` **1000 → 500 → 250**，每级重新吸附格心、重新轻量校验、重新投放，每级最多一次，全程受 `max_steps` / 总超时约束。250 仍不动 → `navigation_stalled`，记录证据（map / resource_key、from、to、distance、role、客户端版本、每级 submit status），**不继续细分、不标 PASS**。

> 「1000 是否足够触发移动」「250 是否一定能动」**只能真机验**，不能从投放成功外推。列为 E 级验收项，由项目负责人确认；助手不给「一定可以动」的保证。

## 7. 跨图

```
目标图 != 当前图
  -> maps.json 的地图边 BFS 出跳数（有向边、显式配置）
  -> 每跳：走到本图 exit_point（容差 100）
  -> 轮询 R05 直至 resource_key 变化，独立超时 navigation_map_transition_timeout
  -> 校验落地 entry_point（超出容差 -> navigation_entry_mismatch）
  -> 下一跳
  -> 末图：走到最终目标
```

`maps.json`（`QQFO/P81Resources/navigation/maps.json`）字段：`version`、`edges[] = { from_map, to_map, resource_key, flags_hash, exit_point{x,y}, entry_point{x,y}, transition }`。`resource_key + flags_hash` 作版本键，不匹配 → `navigation_route_map_mismatch`，禁止按旧配置盲走。

**明确不做的原因（不是「能做而不做」，是本期没有可靠数据源 / 不属 A8）**：

| 不做项 | 依据 |
|---|---|
| 自动发现出口 | [P7.8 05_地图连接及场景实体关系.md](../../2026.11.29-操作调查结果/P7.8_MapGameConfig/05_地图连接及场景实体关系.md) :5 只有两条人工观察双向边 `qw0007↔qw0003`、`qw0037↔qw0049`，触发边界、门前限制、服务端实例归属无独立样本；`evidence/map_manual.jsonl` 只有地图身份与网格参数，**无出口坐标** |
| 自动解析 `ov_transdesc` 坐标 | 同文档 :6，50×0x28 记录只有文本描述与行动键，**无坐标字段**；分组 3078/3079/3258/3259 且样本缺 3、7 两组；反汇编只证明按序号取文本 |
| 传送 / NPC 对话 | 属 A9（NPC / 拾取）分工，需点击、对话、服务端交互，超出 A8「走过去」的边界 |

按配置给出的跨图能力（BFS、exit/entry、R05 轮询、独立超时）**全部做**。若以后要从客户端资源自动挖出口坐标，单列 P7.8 数据补全专项，不在 A8 拿猜测坐标跑真机。

## 8. 循环路线细化（`routes.json`）

```json
{
  "version": 1,
  "routes": [
    {
      "id": "longcheng_patrol",
      "map": { "resource_key": "<map key>", "flags_hash": "<flags sha256>" },
      "loop": true,
      "max_cycles": 10,
      "return_to_start": true,
      "timeout_ms": 900000,
      "cycle_timeout_ms": 180000,
      "step_timeout_ms": 12000,
      "step_distance": 1000,
      "tolerance": 100,
      "waypoints": [
        { "x": 8500, "y": 5500, "hold_ms": 0, "tag": "gate" },
        { "x": 8600, "y": 5200, "hold_ms": 500, "tag": "corner" }
      ]
    }
  ]
}
```

| 字段 | 语义 |
|---|---|
| `map.resource_key` / `flags_hash` | 版本键，与实时 `ReadMap` 比对；不匹配 → `navigation_route_map_mismatch`，不投放 |
| `loop` | `false`：走完 waypoints 即结束；`true`：整圈完成后 `cycle + 1` |
| `max_cycles` | 必须 >= 1，有界。走到上限是**正常结束** `navigation_route_completed`，不是失败 |
| `return_to_start` | `true` 时把「末点 → 首点」作为下一圈第一段补上；`false` 则不自动补边，下一圈从当前位置重新规划到首点。**两种都走完整路径规划，不做几何直连** |
| `waypoints[]` | `x/y` 为 world 整数；`hold_ms` 到点后驻留（期间仍分片查停止）；`tag` 只用于日志 |
| `step_distance` / `tolerance` | 配置文件常量，**不做 GUI option**，便于真机实测后直接调整（本期 1000 / 100） |
| 三级超时 | 总 `timeout_ms` / 单圈 `cycle_timeout_ms` / 单步 `step_timeout_ms`；切图等待另有 `navigation_map_transition_timeout` |

**执行与停止**：

- 圈计数以「最后一个 waypoint 判到达」为准，中途失败不增圈；`cycle >= max_cycles` → `navigation_route_completed`。
- 停止检查点：每圈开始、每个 waypoint 前后、每次投放前、每次轮询 sleep 分片（<= 100ms）、每次重规划、每跳切图等待。检查 `MaaCallbackAccess.Stopping(context)` + `SessionActionContext.IsStopping()` + `ActionLifetime.Invalidated`。
- Maa 停止 / 会话失效 → `navigation_cancelled`，不再投放下一个点；已投放的不回滚。
- **组合限制**：本期 `loop` 路线**限同图**；跨图由 BFS 生成跳序列，`loop` 只作用于每一跳内的 waypoints，不做「跨图 loop 嵌套」，避免状态爆炸。
- 配置注入：`interface.json` 的 `C04_target` 只暴露 `route_id`（或最终目标 x/y）与可选目标图；1000 / 100 / 500 / 250 留在配置文件，不放 GUI。
- 配置校验：JSON 解析失败、waypoints 为空、坐标非整数、`max_cycles <= 0`、超时 <= 0、版本键不匹配 → `navigation_invalid_parameter` / `navigation_route_map_mismatch`，**不投放任何移动**。
- 日志：每点一行 `{cycle, wp_index, wp_tag, hop, from, to, distance, tolerance, submit_status, elapsed_ms}`；每圈一汇总；失败带 `reason` 与最后实际位置，便于真机定位「哪一段没动」。

## 9. 状态与证据边界

- 本文只定案，**没有施工**：未改 C# 代码、未改 `interface.json` / Pipeline、未注册 GUI 任务、未跑 C 级 Maa 停止测试、未跑真机。
- C 级（Maa Pipeline / 停止传播）与 E 级（用户真机）仍 `LIVE_TEST_PENDING`；离线 smoke 与配置断言一律不标 live PASS。
- A04 当前配置已由用户实测确认（`LIVE_TEST_PASS`），导航链直接复用该能力；A8 的 C 级停止测试与 E 级真机验收仍待进行，不与 A04 状态混列。
- 待施工文件（均属外围）：`NavigationReader.cs`、`NavigationPlanner.cs`、`Program.cs`、`QQFO/P81Resources/navigation/{maps,routes}.json`、`interface.json`、新增导航 smoke 断言。两个 P611 核心文件保持原样。
