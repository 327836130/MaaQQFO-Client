# A8 V3 施工与 C 级离线证据

- 日期：2026-12-06 20:10 / 分支 `phase/A0-inventory`
- 运行环境：本机 `outputs/p83/MaaQQFO-P8.3-read-only-win-x64/runtimes/win-x64/native`（MaaFramework **v5.14.3**）、8×8 自有 synthetic custom controller。
- **无真实 QQ幻想客户端、无绑定人物、无 GUI、无真机投放**。本文全部结论是 OFFLINE，不产生任何 live PASS。
- 依据：[A8 V3 设计](../engineering/A8_NAVIGATION_DESIGN_V3.md) §7 要求先验三个 C 级实现假设；本轮施工同时补齐 A/B 级纯计算断言。

## 1. C 级三项语义验证（纯 Maa，无 Agent）

脚本：`tools/verify_a8_pipeline.py <runtime>`，退出码 0。

| 编号 | 假设 | 判据 | 结果 |
|---|---|---|---|
| C1 | 大规模动态生成的节点链可被 Maa 接受并跑完 | 300 个 `DoNothing` 节点预置链，任务 status=3000，链尾节点执行到 | `PASS  C1 generated chain of 300 nodes accepted and fully executed` |
| C2a | `next` 候选在 recognition 失败时跳到下一候选 | `TemplateMatch` 恒失败节点 → 第二候选 `DoNothing` 被执行，status=3000 | `PASS  C2a next falls through ...` |
| C2b | 候选按顺序、耗尽即失败 | 第一候选成功时不再试第二个；两候选全失败 status=4000 | `PASS  C2b first successful candidate wins` / `PASS  C2b exhausted next candidates fail the task (status=4000)` |
| C3 | 长链中途停止干净 | 300 节点长链（每点 12ms）运行中 `MaaTaskerPostStop`，停在 index 22/299，停后 0.25s 无后续节点执行，`MaaTaskerRunning=false` | `PASS  C3 long chain stopped at index 22/299; no later node ran` |

同时核对 native 导出：`MaaContextOverridePipeline` / `MaaContextOverrideNext` / `MaaContextRunAction` / `MaaContextRunRecognition` / `MaaTaskerPostStop` 全部存在。

## 2. 运行时链注入端到端验证（真实 C# Agent）

脚本：`tools/verify_a8_navigate_agent.py <runtime> <agent-exe>`，退出码 0。

- 任务 `Test_C04_NavigateTo` 通过 **pipeline override**（`MaaTaskerPostTask` 第三参数）注入 `custom_action_param`：`x/y`、`from_x/from_y/from_map`、`navigation_dir`（临时配置目录）。
- 规划动作 `QQFO_NavigatePlan` 读配置 → 纯计算生成 16 个动态节点 → `context.OverridePipeline(...)` 注入 → `context.OverrideNext(nodeName, [entry])` 把当前节点 next 指向链首 → 返回 `navigation_plan_ready`。
- **实测结论**：
  - `PASS planning report: entry=Nav_L000_Reach nodes=16`
  - Agent 回调日志出现 **21 次 `QQFO_CheckReachable`**，证明动态链的 R15 节点确实由 Maa 调度执行；
  - 任务 status=**4000**（离线无绑定 → R15 识别失败），说明**链失败正确传播到任务**，没有被规划动作吞掉；
  - 对照实验：PostTask 的 task 级 pipeline override 定义全新节点 `A8_Probe_Node` 并让 entry 指向它，`node seen=True`。

### 关键排错记录（避免后人重复踩坑）

1. `MaaTaskerPostTask(tasker, entry, json)` 的第三参数是 **pipeline override**（每个 key 必须是节点定义对象），不是动作的裸参数。曾误传 `{"x":200,...}`，Maa 报 `parse_node input is not object`，任务根本没启动。动作参数必须写成 `{"Test_C04_NavigateTo":{"custom_action_param":{...}}}`。
2. `MaaTaskerGetLatestNode` **不记录识别失败的节点**。离线无绑定时链首 R15 恒失败，因此 `Nav_L000_*` 一律 `seen=False`，据此误判过「动态节点没执行」。正确判据是 Agent 回调日志（`Adapter.Report` 的 `QQFO_*` 行）。
3. 曾试过 `MaaTaskerOverridePipeline` 裸 P/Invoke、`context.Tasker.OverridePipeline(context.TaskJob, json)`、`context.RunTask(entry, json)` 三条备选路径；最终保留 V3 原定的 `context.OverridePipeline + OverrideNext`（最简、失败传播最正确）。这些探测代码已从产品代码删除。
4. 长期存在的 Maa native teardown `OSError 0xe06d7363` 仍会在 `agent_session` 清理时抛；该脚本显式隔离此已知噪音，业务断言全部在它之前完成，退出码 0。`verify_recognition_agent.py --p81` 未做同样处理，仍是已知未闭环项。

## 3. 已施工内容（全部离线验证）

| 层 | 文件 | 内容 |
|---|---|---|
| 纯计算 | `QQFO/P81Agent/NavigationReader.cs` | 新增 `TryFindPath`（A* `came_from` 路径点、预算耗尽显式 null）、`LocallyConnected`；原 `Search` 一字未改 |
| 纯计算 | `QQFO/P81Agent/NavigationPipeline.cs`（新增） | 配置解析/严格校验、BFS 跳序列、1000 切点、500/250 降级档、`max_cycles` 展开、动态节点链 JSON 生成（有界、无环、参数独立注入、失败终点节点） |
| 接线 | `QQFO/P81Agent/Program.cs` | 注册并分发 `QQFO_NavigatePlan`；纯计算 + `OverridePipeline`/`OverrideNext`；缺省起点时一次只读 Sense；检查 `Stopping` |
| 断言 | `QQFO/P81Agent/NavigationV3Smoke.cs`（新增）、`NavigationSmoke.cs` 末尾挂接 | 49 项 V3 断言（配置/切点/BFS/A*/链完整性/无环/跨图/循环/失败码），加原有 42 项共 **91 项** |
| 资源 | `QQFO/P81Resources/pipeline/navigate.json`（新增） | `Test_C04_NavigateTo` entry + 原型节点 + `Nav_End` + 5 个 `Nav_Fail_<reason>` 终点 |
| 资源 | `QQFO/P81Resources/navigation/{maps,routes}.json`（新增） | **schema 模板**，非真机数据；`UNCONFIGURED` 资源键、空 edges、空 routes |
| GUI | `QQFO/P81Resources/interface.json` | 任务「C04 导航到目标」、entry `Test_C04_NavigateTo`、option `C04_target`（route_id / x / y / map_key） |
| 回归 | `tools/verify_recognition_agent.py` | bundle 复制 `navigate.json`；`run` 支持 `param` / `probe` |
| 验证 | `tools/verify_a8_pipeline.py`、`tools/verify_a8_navigate_agent.py`（新增） | §1 / §2 的全部离线证据 |

命名符合验收清单规则（`C04` / `Test_C04_NavigateTo` / `C04_target`）；`interface.json` 的 name/version 仍按用户决定暂不升阶段号。

## 4. 回归结果（2026-12-06 20:08）

| 项 | 结果 |
|---|---|
| `dotnet build -c Release` | 0 错误 0 警告 |
| `--core-smoke` / `--cave-smoke` / `--memory-smoke` | 全部 PASS |
| `--navigation-smoke` | `NavigationSmoke PASS 42 checks` + `NavigationV3Smoke PASS 49 checks` |
| `verify_a8_pipeline.py` | `OFFLINE_PASS`（C1/C2/C3 + 5 项导出） |
| `verify_a8_navigate_agent.py` | `OFFLINE_PASS`（链注入执行、失败传播、对照实验） |
| `verify_recognition_agent.py --p81` | 业务断言全过（含 `PASS QQFO_MoveTo dispatch`）；teardown 固定抛 `OSError 0xe06d7363`，退出码 1，长期未闭环、与本轮改动无关 |
| 受保护核心文件 SHA-256 | `P611Cave.cs 8b8a5713…29ec`、`P611OfflineRun.cs 7fa040b1…9ba3`，施工前后一致 |

## 5. 明确未闭环（不得标 PASS）

1. **E 级真机**：1000 步长是否触发移动、500/250 降级是否有效、中间点容差 100 是否切弯、跨图落地、循环路线、长链中途停止 —— 全部由项目负责人真机确认。离线结果不外推。
2. **真机数据**：`maps.json` / `routes.json` 当前是模板。真实 `resource_key` / `flags_hash` / `exit_point` / `entry_point` / `waypoints` 需 P7.8 数据补全专项提供；填前 route 模式返回 `navigation_route_not_found`，单次目标模式的 R05 会因 `UNCONFIGURED` 失配，不会盲投放。
3. **网格吸附未接入**：`TryFindPath` 纯函数已实现并有离线断言，但规划动作当前按几何切点生成链（规划阶段不读网格 flags）；可达性由链首 R15 节点承担。接入静态网格数据是后续专项。
4. **深层 `next` 回退语义**：C2 只验证单层候选；「到达成功后继续下一路点、后续整条子链失败时 Maa 回退到本路点降级候选」的实际行为未单独实测，静态展开的已知风险，需真机观察。
5. **运行时注入规模**：端到端只验了 16 节点链；几百节点运行时注入未单独压测（C1 验的是预置 300 节点链）。
6. **p83 包未覆盖**：源码与资源已就位，但 `outputs/p83/...` 内的 Agent/资源未替换（真机配置未填，覆盖后也无法验）；`interface.json` 的 name/version 与 `p81-provenance.json` 哈希仍按旧状态。
7. 规划动作在**未显式给 `from_x/from_y`** 时会做一次只读 Sense 取当前位置/地图，属 V3 §3「不读内存」措辞的最小修正；它不投放、不判到达、不循环等待，链的判据与执行全在 Maa 节点上。
