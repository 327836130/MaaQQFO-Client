# A8 导航能力实施计划

- 日期：2026-12-06 / 基线 `de129776`
- 状态：`IN_PROGRESS`
- 前置：[工程接续审计](WORKBUDDY_PROJECT_AUDIT.md)、[A04 实机验收](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md)、[A04 调用契约](A04_MOVETO_CONTRACT.md)
- 原则：复用已实测通过的 `QQFO_MoveTo` 与既有只读 Recognition；**不重写 P611 移动实现、不修改两个受保护核心文件、不另建绕过 MaaFramework 的调度系统**。

> **V2 定案取代提示（2026-12-06 19:23）**：项目负责人已拍板形态 A（单个 `C04 QQFO_NavigateTo` 动作内部有界逐路点循环）、跨图 BFS、R15 只在重规划时跑一次完整 A\*、中间点容差先按 100、循环路线 `routes.json`。本文 §2 第 4 项「本阶段不做路径拆分」、§3「调用 QQFO_MoveTo」的流程描述、责任边界段「调度决策留在 Maa Pipeline 可见节点链」、以及「静态有限链」落地方式，均为早期保守设计，**已被 [A8 导航 V2 定案](A8_NAVIGATION_DESIGN_V2.md) 取代**。历史条目保留不改，本文仅作为第一批交付的过程记录。**19:33 补充**：项目负责人要求「多复用现有各个 custom、以 Pipeline 方式构造」，构造方式再由 [A8 导航 V3](A8_NAVIGATION_DESIGN_V3.md) 取代；V2 的业务定案仍有效。**20:10 补充**：V3 已施工并完成 C 级离线验证，见 [施工与 C 级离线证据](../validation/A8_V3_C_LEVEL_EVIDENCE.md)；本文仍仅作第一批交付的过程记录。

## 1. 能力盘点（以当前 C# Agent 实际代码为准）

| 6.1 盘点项 | 现有实现 | 是否接真实游戏数据 | 备注 |
|---|---|---|---|
| 当前人物坐标 | `QQFO_CheckPosition`（R06，`Perception.cs:83-94`）读 `Role+0x23EC/0x23F0` | 是 | 00:47 实机日志逐帧读值已验证 |
| 当前地图识别 | `QQFO_CheckMap`（R05，`Perception.cs:75-81` → `ReadMap`） | 是 | 返回 name / resourceKey / resource / ready |
| 地图资源编号 | `Character.MapResource`、`SceneMap.Resource`（`ReadMap:53-72`） | 是 | 实机日志 mapResource 7 |
| 地图切换识别 | `ReadMap` 的 manager/Role/SceneGrid 一致性 + `scene_changed` 异常；`AbilitySession._sceneGeneration` | 部分 | **没有显式「切换完成」事件或等待编排**，只能靠每次重读地图比对 |
| 目标坐标 | `QQFO_CheckPosition` 的 query `x/y`；`QQFO_MoveTo` 的 `x/y` | 是 | target 为空时 CheckPosition 恒 matched（假到达陷阱） |
| 位置距离计算 | `Perception.Distance`（private static，欧氏距离） | 是 | 只在 CheckPosition 内部使用，**未暴露为可复用 API** |
| 目标可达性判断 | `QQFO_CheckReachable`（R15，`NavigationReader.cs:11-44` → `Search` A*） | 是（真实网格 flags） | **只返回布尔可达性，不返回路径点序列**；含 8 方向、对角防穿墙、250000 节点预算、场景/flags 缓存 |
| 移动状态 | `QQFO_CheckMoving`（R08，`Perception.cs:118-137`）读 path/pathIndex + 两次采样 | 是 | `moving` 可能为 null → `motion_unconfirmed` |
| 移动完成判断 | `QQFO_CheckPosition` 的 `distance <= tolerance` | 是 | **不是 MoveTo 自报**；00:47 实机 `distance=0 / matched` |
| A7 的 `QQFO.PlayerPosition` / `IsInMap` / `AtPosition` / `Nearby*` | 属于历史 x64 **C++** Agent（`STAGE_A7_REVIEW.md`），当前 C# Agent 未注册 | 否 | **不得假定已接真实数据**；当前注册的是 14 个 `QQFO_*`（下划线）名称 |

结论：A8 的「读位置、判地图、算距离、判可达、判到达」底层都已存在且经实机/离线验证；**缺的是把它们串成有界闭环的导航调度层**。

## 2. 导航模块设计（10 项）

| # | 项 | 定案 |
|---|---|---|
| 1 | 请求数据结构 | `NavigationRequest`：`target_x/target_y`（int）、`map_name` / `map_resource_key` / `map_resource`（可选）、`tolerance`（>0）、`timeout_ms`（总）、`step_timeout_ms`（单步）、`max_steps`（1..N）、`stall_limit`（连续无位移次数上限）、`coordinate_space=world` |
| 2 | 当前地图 / 目标地图 | 每步用 `QQFO_CheckMap` 重读；目标地图任一字段不匹配 → 立即失败 `navigation_map_mismatch`，**禁止盲目移动** |
| 3 | 当前 / 目标世界坐标 | 每步用 `QQFO_CheckPosition` 重读当前位置；目标坐标固定，不随投放改变 |
| 4 | 步长 / 分段策略 | 本阶段**不做路径拆分**：网格 A* 只给布尔可达性。采用「单目标 + 有界重投放」。后续若需要长距离导航，再扩展 `Search` 输出路径点序列（改 `NavigationReader.cs`，属外围文件），按路径点逐段投放 |
| 5 | 到达阈值 | `tolerance > 0`，必须显式给；禁止空 target（会假到达）。`distance <= tolerance` 判到达 |
| 6 | 移动超时 | 总 `timeout_ms` + 单步 `step_timeout_ms`；超时失败 `navigation_timeout`，不无限等待 |
| 7 | 目标位置更新 | 每步重读实际位置，计算 distance；未到达则判断是否停滞、是否还有步数，再决定重投放或失败 |
| 8 | 取消与停止 | 每步检查 Maa 停止 + `ActionLifetime.Invalidated`；取消返回 `navigation_cancelled`，不残留新投放 |
| 9 | 地图切换处理 | 本阶段不做跨图导航；地图变化/不匹配即失败并给出原因。跨图留作 A8 后续专项 |
| 10 | 失败原因与重试 | status 小写 snake_case：`navigation_invalid_parameter` / `navigation_map_mismatch` / `navigation_unreachable` / `navigation_stalled` / `navigation_timeout` / `navigation_step_limit` / `navigation_busy` / `navigation_cancelled` / `navigation_failed`；日志带 step、position、distance、reason |

**责任边界**：导航模块负责规划与调度决策，不复制 P611 底层移动；`QQFO_MoveTo` 只负责一次投放。调度决策留在 Maa Pipeline 可见的节点链上，Agent 只提供原子能力（`MaaFramework` 是唯一顶层编排器）。

## 3. 最小可运行流程（设计）

```
读取当前地图 → 目标地图匹配？ ─否→ navigation_map_mismatch 失败
      │是
读取当前位置 → distance <= tolerance？ ─是→ navigation_arrived 成功
      │否
有界步数/总超时/停止检查 ─超限→ navigation_step_limit / timeout / cancelled
      │
调用 QQFO_MoveTo(x, y)   （复用 A04 已通过能力；move_busy 时不并发、按会话规则等待/失败）
      │
等待位置变化（step_timeout_ms，响应 Maa 停止）
      │
重新读取实际位置 → 判断是否到达 / 停滞 → 未到达则重新规划（本阶段 = 重新投放同目标）
```

硬约束：每次移动请求都有明确目标；每次移动后必须重新检查实际位置；禁止无限循环；必须响应 Maa 停止；目标地图不匹配不得移动；目标坐标无效明确失败；`move_busy` 遵循既有会话规则；失败原因可在日志定位。

**Pipeline 落地方式**：Maa 的 `next` 列表按候选顺序尝试，识别失败的候选会被跳过，因此可用「到达检查节点 + 投放节点」交替的有限链实现有界重试；动态目标由 `pipeline_override` 注入固定 x/y，不在 JSON 里做无限环。当前第一批先交付决策引擎与离线测试，Pipeline 草案在 [A8 测试记录](../validation/A8_NAVIGATION_TEST.md) 中给出，**未注册到 `interface.json` GUI 任务**，状态 `IN_PROGRESS`。

## 4. 分层测试计划（6.4）

| 级别 | 内容 | 当前状态 |
|---|---|---|
| A | 参数解析、坐标/距离/到达阈值计算、边界与非法输入 | 本轮实现并跑，`AUTOMATED_TEST_PASS` |
| B | 自有测试数据上的地图匹配、位置推进、停滞、超时、取消、步数上限 | 本轮实现并跑，`AUTOMATED_TEST_PASS` |
| C | Maa Pipeline 调度与停止（真实 Maa IPC，离线 fixture） | `IN_PROGRESS`（Pipeline 草案已给，未跑） |
| D | 已有 `QQFO_MoveTo` 调用链回归（`--core-smoke` / `--cave-smoke` / `verify_recognition_agent.py --p81`） | 本轮重跑，`AUTOMATED_TEST_PASS`（teardown 异常未闭环） |
| E | 用户实际游戏环境验收 | `LIVE_TEST_PENDING`，**由项目负责人执行，助手不代跑、不代标 PASS** |

离线模拟不得标记为真实游戏导航 PASS。

## 5. 第一批交付（本轮）

- 新增 `QQFO/P81Agent/NavigationPlanner.cs`：纯计算决策引擎（无内存读写、无 Maa 依赖、不改 P611）。
- 新增 `QQFO/P81Agent/NavigationSmoke.cs` + `Program.cs` 的 `--navigation-smoke` 入口：A/B 级离线断言。
- 不改 `interface.json` 的任务表，不挂 GUI 导航任务；不改 `pipeline/moveto.json`（保护已通过的 A04）。
- 后续批次：C 级 Pipeline 落地与停止测试 → 长距离路径点分段 → E 级真机。

## 6. 与后续阶段的关系

A9（NPC/拾取）依赖 A8 的「到达目标」语义；A10（Buff/战斗/钓鱼）依赖 A8 的稳定停止/取消；A11（多实例恢复）依赖 A8 不破坏角色租约与 cave 锁；A12 需要可复现发布与完整实机验收。P8.3 对话选项与业务 Action 遗留项保持独立 `BLOCKED`，不与 A8 混标完成。
