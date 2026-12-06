# A8 导航 V3：Pipeline 复用构造（现有 custom 全量复用）

- 日期：2026-12-06 19:33 / 基线 `50d55092`
- 状态：**`IMPLEMENTED_OFFLINE_VERIFIED`**（2026-12-06 20:10 施工；21:00 追加 **V3.1 运行时重规划修正**，见本文 §9）。C 级四项基础假设、运行时链注入、**链中间重规划注入**与 110 项纯计算断言离线通过；首组真机地图数据（龙城 → 龙城南郊）已填入 `navigation/maps.json`；**E 级真机未验**。施工清单、命令与完整证据见 [A8 V3 施工与 C 级离线证据](../validation/A8_V3_C_LEVEL_EVIDENCE.md)，实现边界见本文 §8。定案时状态为 `DESIGN_FROZEN`（19:33）。
- 依据：项目负责人 19:33 指令「整体的方案，我希望你多复用我们现有的各个 custom，也就是 pipeline 的方式来构造，这中间的各种逻辑，你都设计好」。
- 与 V2 的关系：**业务定案全部沿用**（跨图 BFS、循环路线、容差 100、步长降级、不做清单、失败码、状态边界，见 [V2 定案](A8_NAVIGATION_DESIGN_V2.md) §4–§8），**只更换「循环体怎么落地」**：V2 的 C# 动作内循环改为「一次性规划动作 + Maa Pipeline 展开的有界节点链」。V2 §2 的调用落点论证与 §3 的 C# 骨架由本文取代。
- 前置：A04 已由项目负责人实测确认（`LIVE_TEST_PASS`），见 [A04 实机验收记录](../validation/A04_MOVETO_LIVE_ACCEPTANCE.md) §5；A04 是已闭合的可用原子能力，本文直接复用，不再与未验证项并列。
- 约束：两个 P611 核心文件不动；不复制 P611 移动实现；MaaFramework 仍是唯一顶层编排器。

## 1. 为什么要改成 Pipeline 构造

| V2（动作内循环） | V3（本方案） |
|---|---|
| 判图 / 判位置 / 判停滞 / 判到达都写在 C# 循环里 | 每个判据都是一个 Maa 节点，链上可见、可单独跑、可单独看日志 |
| 循环体里的停止靠 `MaaCallbackAccess.Stopping` 自己轮询 | 停止由 Maa 原生管理，链内每个节点 `timeout` 有界 |
| 「Custom Action 套 Custom Action」的停止传播未实测 | **不存在嵌套 Custom Action**：规划动作生成完链就返回，链由 Maa 顶层执行 |
| A04 被当作函数直调（`session.Submit`） | **A04 节点 `Test_A04_MoveTo` 原样复用**，用户已确认的能力与配置不变 |
| 新逻辑集中在 Agent 内 | 新逻辑集中在 `pipeline/navigate.json` + 动态节点 JSON，Agent 只剩纯计算 |

取舍说明：V2 里劝退 `RunAction("Test_A04_MoveTo")` 是因为「二次分发只换一个节点」没有收益。V3 不是那样 —— 规划动作返回的整条链由 Maa 顶层跑，链里有 R05 / R06 / R08 / R15 / A04 等现有 custom，二次分发换来的是**整套编排可见与全量复用**，这是应该付的成本。

## 2. 现有 custom 盘点与落点（全部复用，不新增判据能力）

注册来源：`Program.cs:79-82`（`CharacterReader.PerceptionNames` + 7 个基础 recognition + 6 个 action）；现有节点写法见 `QQFO/P81Resources/pipeline/p81.json`、参数注入见 `interface.json` 的 `pipeline_override`。

| 现有 custom | 类型 | 在导航中的角色 | 关键参数 | 现有实现依据 |
|---|---|---|---|---|
| `QQFO_CheckBinding` (R03) / `QQFO_GameReady` (R04) | Recognition | 链入口前置校验（绑定 / 就绪） | `benchmark` | `p81.json:6-7`、`P81_InitCheck/InitReady` |
| `QQFO_CheckMap` (R05) | Recognition | 目标图校验、切图后 `resource_key` 轮询、版本键比对 | `map_name` / `resource_key` | `Perception.cs:75-81`、`p81.json:18` |
| `QQFO_CheckPosition` (R06) | Recognition | **唯一到达判据**；中间点与终点 `tolerance=100`；entry_point 落地校验 | `x` / `y` / `tolerance` / `coordinate_space=world` | `Perception.cs:83-94`、`p81.json:19` |
| `QQFO_CheckMoving` (R08) | Recognition | 停滞观测辅助；`moving=true` 时 `motion_unconfirmed` 让节点识别失败 | `moving` | `Perception.cs:118-137`、`p81.json:21-23` 两采样结构 |
| `QQFO_CheckReachable` (R15) | Recognition | **只在重规划入口挂一次**（整段路径可达性），不逐点挂 | `x` / `y` / `coordinate_space` | `NavigationReader.cs:11-44`、`p81.json:30` |
| `QQFO_CheckActionState` (R09) / `QQFO_CheckTarget` (R10) / `QQFO_CheckCommandState` (R31) | Recognition | 可选诊断节点，只写日志、不改链走向 | 各自 filter | `p81.json:24,25,31` |
| `QQFO_MoveTo` (A04) | Action | **每次投放的唯一实现**；节点定义与用户确认的配置一字不改 | `x` / `y` | `pipeline/moveto.json`、`Program.cs:282-285` |

**唯一新增**：一个纯计算 Custom Action `QQFO_NavigatePlan`（C04 规划动作）。它不读内存、不判位置、不投放移动、不循环等待；只负责把配置算成一段 Pipeline JSON 并注入。除此之外不新增任何 recognition / action 能力。

## 3. C04 规划动作的职责边界（薄驱动）

```
QQFO_NavigatePlan(RunArgs)
  -> 读 navigation/{maps,routes}.json，校验版本键与参数
  -> 纯计算：BFS 跳序列 -> 每跳路径与切点 -> 降级档 -> route 按 max_cycles 展开
  -> 生成完整的动态节点定义 JSON（每个实例带自己的 x/y / resource_key / tolerance / timeout）
  -> context.OverridePipeline(json) 注入
  -> 返回 true；Maa 从 next 开始执行这条有界链
```

- 失败在生成前拦截：坏 JSON、空 waypoints、非整数坐标、`max_cycles <= 0`、超时 <= 0、`resource_key + flags_hash` 不匹配 → `navigation_invalid_parameter` / `navigation_route_map_mismatch`，**不生成链、不投放**。
- 规划动作自身也检查一次 `MaaCallbackAccess.Stopping(context)`，避免停止后还去注入链。
- 代码落点：`Program.cs` 的 switch 加一项 `"QQFO_NavigatePlan"`，复用 `AbilitySession.RunAction` 的绑定校验上下文；`NavigationPlanner.cs` 扩纯计算（BFS / 展开 / 降级档）；`NavigationReader.cs` 加 `TryFindPath`。均属外围，两个 P611 核心文件不动。
- 本地 binding 依据（5.10.0 反射已核）：`IMaaContext` 公开 `OverridePipeline(string)` / `OverrideNext(string, IEnumerable<string>)` / `RunAction` / `RunRecognition` / `Clone`；本地源码证据见 `MFAAvalonia/Extensions/MaaFW/Custom/HeiLiuAction.cs:777` 的 `OverrideNext` 用例、`MaaExtensions.cs:398-404` 的 `RunRecognition(name, image, nodeJson)` 与 `MaaNode.ToJson()` 动态节点生成。

## 4. 节点链模板

`pipeline/navigate.json` 放**原型节点**（参数留空，由动态注入填），沿用 `p81.json` 的既有写法：

```json
{
  "Nav_CheckMap":  {"recognition":"Custom","custom_recognition":"QQFO_CheckMap","custom_recognition_param":{}},
  "Nav_Reach":     {"recognition":"Custom","custom_recognition":"QQFO_CheckReachable","custom_recognition_param":{}},
  "Nav_Submit":    {"action":"Custom","custom_action":"QQFO_MoveTo","custom_action_param":{},"pre_delay":0,"post_delay":0},
  "Nav_Wait":      {"recognition":"Custom","custom_recognition":"QQFO_CheckPosition","custom_recognition_param":{},"timeout":12000},
  "Nav_Motion1":   {"recognition":"Custom","custom_recognition":"QQFO_CheckMoving","post_delay":90},
  "Nav_Motion2":   {"recognition":"Custom","custom_recognition":"QQFO_CheckMoving","custom_recognition_param":{"moving":true},"timeout":1500},
  "Nav_End":       {"action":"DoNothing"}
}
```

规划动作按实例复制原型，生成带下标与实参的节点（`Nav_Wp3_Submit`、`Nav_Hop2_WaitMap` 等），每个节点的 `custom_*_param` 由 `OverridePipeline` 注入。

### 4.1 单个路点 `wp_i` 的展开链

```
Nav_Plan_Reach (R15, 目标终点，整段只一次)
  -> Nav_Wp{i}_Map (R05, resource_key=当前图)
  -> Nav_Wp{i}_Submit (A04, x/y=1000档切点)
  -> Nav_Wp{i}_Motion1 -> Nav_Wp{i}_Motion2 (R08 两采样, moving=true)
  -> Nav_Wp{i}_Wait (R06, x/y=wp_i, tolerance=100, timeout=step_timeout_ms)
       next: [ Nav_Wp{i+1}_Map , Nav_Wp{i}_Retry500 ]
  -> Nav_Wp{i}_Retry500 (A04, x/y=500档切点)
  -> Nav_Wp{i}_Wait500 (R06)
       next: [ Nav_Wp{i+1}_Map , Nav_Wp{i}_Retry250 ]
  -> Nav_Wp{i}_Retry250 (A04, x/y=250档切点)
  -> Nav_Wp{i}_Wait250 (R06)
       next: [ Nav_Wp{i+1}_Map , Nav_Fail_stalled ]
```

- `next` 第一个候选是「到达后继续下一路点」，第二个候选是「本档未到达 → 降级重投」。用 Maa 的候选顺序表达 V2 §6 的 1000 → 500 → 250 降级，**不在 C# 里写循环**。
- R15 只在 `Nav_Plan_Reach` 挂一次（重规划入口 / 每个 hop 起点），逐点走轻量校验结果已由规划动作算进切点，不重复跑全图 250000 预算 A\*。
- R08 两采样节点复用 `p81.json:21-23` 的结构；`moving=true` 时 `motion_unconfirmed` 使识别失败，可直接走降级候选。R08 结果同时进日志。
- `Nav_Fail_stalled` 是带 reason 的终点节点（`action: DoNothing`），Maa 任务失败，日志里能直接定位哪个路点没动。

### 4.2 跨图跳 `hop_h` 的展开链（V2 §7）

```
Nav_Hop{h}_ExitSubmit (A04 -> exit_point)
  -> Nav_Hop{h}_ExitWait (R06, exit_point, tolerance=100)
  -> Nav_Hop{h}_WaitMap (R05, resource_key=to_map, timeout=navigation_map_transition_timeout)
       next: [ Nav_Hop{h}_EntryCheck , Nav_Fail_map_transition_timeout ]
  -> Nav_Hop{h}_EntryCheck (R06, entry_point, tolerance=100)
       next: [ 下一图路点链 , Nav_Fail_entry_mismatch ]
  -> 末图：Nav_Plan_Reach -> 路点链 -> Nav_End
```

BFS 跳序列由规划动作从 `maps.json` 算出并展开；`resource_key + flags_hash` 版本键不匹配 → `Nav_Fail_map_mismatch`。自动发现出口 / 解析 `ov_transdesc` 坐标 / 传送 NPC 对话仍按 V2 §7 明确不做。

### 4.3 循环路线展开（V2 §8）

`routes.json` 的 `loop` / `max_cycles` 在规划动作里被**展开成有限个路点实例**：`cycle 1` 的 waypoints → `cycle 2` 的 waypoints → … → `cycle max_cycles` → `Nav_End`。`return_to_start=true` 时把「末点 → 首点」补成下一圈第一段；`false` 则从当前位置重新规划到首点。链里**没有自引用 `next`、没有环**，圈数上限天然由链长保证；`Nav_End` 是唯一成功终点，不会重复触发。

## 5. 中间逻辑逐项设计

| 逻辑 | 落在哪里 | 具体规则 |
|---|---|---|
| 到达判定 | R06 `Nav_Wait*` | 显式传 `x/y` + `coordinate_space=world` + `tolerance=100`；空 target 恒 matched 是假到达，规划动作生成参数时强制填 |
| 停滞判定 | R06 超时 + R08 `motion_unconfirmed` | 不用 R15（R15 只判静态网格 `flags & 0xA0`，与是否真启动移动无关）；超时即走 `next` 的降级候选 |
| 步长降级 | `Retry500` / `Retry250` 节点 | 1000 → 500 → 250，每档一次，切点重新吸附可通行格心、走轻量校验；250 仍不动 → `Nav_Fail_stalled`，留 waypoint / hop / 坐标 / 版本信息，不承诺「一定可以动」 |
| 参数注入 | `OverridePipeline` | 每个实例节点的 `custom_action_param` / `custom_recognition_param` 独立填本次 x/y、目标图、容差、timeout；原型节点不带具体坐标 |
| 前置校验 | R03 / R04 / R05 节点 | 绑定、就绪、目标图一致；不一致 → `Nav_Fail_map_mismatch`，禁止盲目投放 |
| 切图等待 | `Nav_Hop{h}_WaitMap` | R05 轮询 `resource_key` 变化，独立 `navigation_map_transition_timeout`，超时 → `Nav_Fail_map_transition_timeout` |
| 失败原因 | 各 `Nav_Fail_<reason>` 终点 | reason 直接体现在节点名，Maa 日志可见；规划动作 report 带 `route_id / hop / wp_index / cycle` |
| 有界性 | 展开算法 | 链长 = `cycles × hops × (waypoints × 3 档 × 节点数)`，全部由配置限定；所有 `next` 只指向下标更大的节点或失败终点，**无环、必然终止** |
| 停止 / 取消 | Maa 原生 | 规划动作返回后不再干预；链运行期间由 Maa 管停止，每个节点 `timeout` 有界。已投放的 cave 请求不回滚（fire-and-forget） |
| 每步日志 | 节点 report | 每个 custom 节点自带 `Adapter.Report`，天然有 `scene / step / status / distance`；无需在 C# 循环里手写日志 |

## 6. 资源与注册改动清单

| 文件 | 改动 |
|---|---|
| `QQFO/P81Resources/pipeline/navigate.json` | 新增：§4 原型节点 + `Nav_Fail_<reason>` 终点 + `Nav_End` |
| `QQFO/P81Resources/navigation/maps.json` / `routes.json` | 新增，schema 沿用 V2 §7 / §8 |
| `QQFO/P81Resources/interface.json` | 新增任务 `C04 导航到目标`，entry `Test_C04_NavigateTo`，option `C04_target`（`route_id` / `x` / `y` / 可选 `map_key`）；注册名 `QQFO_NavigatePlan`。`name` / `version` 升阶段号仍待用户决定 |
| `QQFO/P81Agent/Program.cs` | switch 加 `"QQFO_NavigatePlan"`；注册列表加该名字 |
| `QQFO/P81Agent/NavigationPlanner.cs` | 扩纯计算：BFS、切点、降级档、route 展开、动态节点 JSON 生成 |
| `QQFO/P81Agent/NavigationReader.cs` | 加 `TryFindPath` 返回 `came_from` + 路径点（外围文件） |
| `pipeline/moveto.json` / `p81.json` | **不改**（保护用户已确认的 A04 与既有回归） |
| `QQFO/P81Agent/P611/*` | **不改**（两个受保护核心文件） |

命名规则：`Test_C04_NavigateTo` / `C04_target` 符合验收清单 `Test_<编号>_<注册名去前缀>` / `<编号>_<用途>`；`Nav_*` 辅助节点沿用 `P81_Init*` / `P82_*` 既有惯例，不占原子能力编号。

## 7. 施工状态与 C 级结论（2026-12-06 20:10）

全文方案已按 §6 清单施工；编译、自检、离线断言、C 级 Maa 语义与运行时链注入端到端全部通过，证据见 [A8 V3 施工与 C 级离线证据](../validation/A8_V3_C_LEVEL_EVIDENCE.md)。

| 原 C 级假设 | 结论 |
|---|---|
| ① 大规模动态节点链被 Maa 接受并生效 | 基础假设 PASS：预置 300 节点链跑完；运行时注入 16 节点链由 Maa 调度执行（Agent 侧 21 次 R15 回调）、任务失败正确传播。**几百节点运行时注入未单独压测** |
| ② `next` 候选失败跳过语义 | 单层 PASS：失败跳下一候选、第一成功即停、候选耗尽 status=4000。**深层子链失败回退语义未单独实测** |
| ③ 长链中途停止干净 | 预置 300 节点长链 PASS：停止后无后续节点执行。**动态注入链的中途停止未单独实测** |

- E 级真机验收仍由项目负责人执行：1000 步长、500/250 降级、容差 100 切弯、跨图落地、循环路线、长链停止。离线结果一律不标 live PASS。
- `maps.json` 已填首组真机数据（龙城 → 龙城南郊，出口 (5500,7000)；2026-12-06 21:00，见 §9）；`routes.json` 仍为空模板，循环路线真实 waypoints 未填，填入前 `route_id` 模式返回 `navigation_route_not_found`。
- A04 已用户实测确认，直接复用，不作为待办或对比项。

## 8. 施工偏离与实现边界（相对本文定案）

1. **只读快照**：§3 写「不读内存」。实现中未显式给 `from_x/from_y` 时，规划动作做**一次**只读 `Sense`（当前世界坐标 + 地图 resource_key）作为规划起点；离线测试用显式起点绕过。它不投放、不判到达、不循环等待，判据与执行仍全在 Maa 节点上。
2. **网格吸附未接入**：`TryFindPath` / `LocallyConnected` 纯函数已实现并有 49 项断言中的离线覆盖，但规划动作当前按**几何切点**生成链（规划阶段不读网格 flags）；整段可达性由链首 R15 节点承担。静态网格数据接入属后续专项，不影响链结构。
3. **失败终点**：`Nav_Fail_<reason>` 复用 `QQFO_CheckPosition` 配一个恒不匹配坐标使 recognition 失败，从而让 Maa 任务失败并把 reason 留在节点名里；未新增任何 custom 能力。
4. **降级语义**：1000/500/250 三档的投放点沿同一段按比例取点，各档 R06 判各自投放点；到达后继续下一路点。这是静态有界展开的固有简化，切弯/降级有效性由 E 级真机判定。
5. **`return_to_start`**：实现为「最后一圈结束后补一段回到首点」，圈间衔接统一由末点规划到下一圈首点；无自引用 `next`、无环。
6. **配置来源**：1000/100/500/250、超时、`max_waypoints` / `max_nodes` / `path_budget` 全在 `navigation/maps.json` 的 `settings`，GUI 不暴露；`navigation_dir` 是仅供离线测试的隐藏参数。
7. **原型节点**：`navigate.json` 的 `Nav_Proto_*` 带哨兵坐标（`x/y=-1000000, tolerance=0`），避免 R06 空 target 恒 matched 的假到达；生成链使用动态实例节点，不引用原型。

## 9. V3.1 运行时重规划修正（2026-12-06 21:00，已施工）

触发：项目负责人给出首组真机数据「龙城 (5500,7000) → 龙城南郊 (8884,2712)，角色起点任意」，并指出三点：「跨图后的坐标读人物坐标不就好了，落点不固定」、「checkmap 能读到名称」、「如果切图了，就从切图开始啊，就非得走到地点吗」。这三条推翻了 V3 静态全展开在跨图场景的核心假设，以下是修正后的实现。

### 9.1 三条修正

| 原设计 | V3.1 |
|---|---|
| `edges[].entry_point` 必填，切图后 R06 判固定落点，并作为末图段几何起点 | **删除 `entry_point`**。切图成功后由链上的 `Nav_Replan`（`QQFO_NavigatePlan` 的 `replan:true` 模式）**运行时 Sense 读人物世界坐标 + 地图名**，从真实落点生成末图段。规划动作仍不投放、不判到达、不循环等待。 |
| R05 只发 `resource_key`；新图必须先补资源键 | `QQFO_CheckMap` 本就支持 `map_name` 且返回 `Name`。配置里 `resource_key` 改为可选：已验证的龙城用 `qw0007`，未验证的龙城南郊按 `map_name` 判图；`ResolveStart` 也按 `resourceKey` **或** `Name` 匹配地图键。 |
| 出口段必须 R06 判到达 (5500,7000) 才进切图段；若中途已切图会误判停滞并在新图重投旧坐标 | **切图事件本身就是出口段的成功判据**。每个出口 waypoint 的 `next` 候选首位插入 `Nav_Lxxx_SwitchProbe`（R05 判目标图名，600ms 短探测），图已变就直接进 `Nav_Replan`；没变才走下一 waypoint / 500·250 降级。走完所有切点仍未切图时，由 `Nav_Lxxx_WaitMap`（R05，`map_transition_timeout_ms=15000`）收尾，超时走 `Nav_Fail_map_transition_timeout`。 |

### 9.2 新增的 C 级语义结论

- **C4（新）**：任务**入口节点自身**识别失败会直接让任务失败（status=4000），**不会**尝试它自己的 `next`；只有 `next` **候选列表里**的节点识别失败才跳到下一候选。因此「切图短路」「降级档」必须挂在候选列表里，不能指望当前节点自己回退。此前登记的「深层 `next` 回退语义未实测」部分闭合。
- **链中间 Override（新）**：`Nav_Replan` 本身是 `next` 候选节点，在它的 Custom Action 回调里调 `OverridePipeline + OverrideNext` **实测生效** —— 生成 16 节点、Agent 侧 21 次 R15 回调、失败正确传播。V3 不再要求「规划动作只能是入口」。

### 9.3 边界与状态

- **本期只支持一跳**：每一跳都要运行时重规划，多跳需要 per-hop replan payload，故 BFS 返回 >1 跳时直接 `navigation_multi_hop_unsupported`，不猜落点。当前真机数据只有一跳。
- **`flags_hash` 仍未进判据**：R05 只发 `resource_key` 或 `map_name`；V2 定的 `resource_key + flags_hash` 版本键未落地。P7.8 记录「返回后同名同资源键配不同网格地址」，纯资源键判不出实例更替。
- 链中间重规划由 Maa 原生管停止；已投放的 cave 请求不回滚。E 级真机仍归项目负责人：1000 步长、500/250 降级、容差 100 切弯、切图落地、长链停止。
- **p83 包状态（21:00）**：`interface.json`、`pipeline/{p81,moveto,navigate}.json`、`navigation/{maps,routes}.json` 已就地覆盖；**`p81-agent` 二进制未覆盖** —— 当时 MFA（PID 9012）与 `QQFO.P81Agent`（PID 27396）正在运行，DLL 被锁（`EBUSY`），已用 `p81-agent.bak-20261206-2100` 完整恢复为覆盖前状态。关闭 MFA 后把 `artifacts/a8-v31-agent/` 内容复制进 `p81-agent/` 即可。**在此完成前不要重启 MFA**，否则会出现「新资源 + 旧 Agent」的混跑。
