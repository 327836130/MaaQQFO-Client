# A8 导航能力分层测试记录

- 日期：2026-12-06 / 被测代码提交 `98317b4c666b793948e2e31b0b85e54e42104840`（基线 `de129776`）
- SDK：.NET SDK `10.0.404`；构建配置 `Release`；项目 `QQFO/P81Agent/P81Agent.csproj`
- 日志位置：`docs/validation/a8-navigation-smoke.log`（130 行，含 build、42 项断言、三项既有自检的实际输出）
- 口径：离线断言一律不标 `LIVE_TEST_PASS`；E 级真机由项目负责人执行。

## 1. 测试等级总览

| 级别 | 内容 | 状态 | 未覆盖范围 |
|---|---|---|---|
| A | 参数解析、坐标/距离/阈值计算、非法输入 | **`AUTOMATED_TEST_PASS`**（20 项） | 真实 GUI 输入控件、非 UTF-8 参数 |
| B | 地图匹配、位置推进、停滞、超时、步数上限、取消、会话失效、busy | **`AUTOMATED_TEST_PASS`**（22 项） | 真实游戏内存读值、真实场景切换 |
| C | Maa Pipeline 调度与停止（真实 Maa IPC） | **`IN_PROGRESS`**（草案见 §3，本轮未跑） | 节点候选超时/`rate_limit` 的真实语义、`next` 重复执行风险、Maa 停止中断 |
| D | 已通过 `QQFO_MoveTo` 调用链回归 | **`AUTOMATED_TEST_PASS`**（业务断言）/ 清理异常 open | teardown 原生异常未闭环 |
| E | 用户实际游戏环境验收 | **`LIVE_TEST_PENDING`** | 全部真机导航行为 |

## 2. 实际执行的命令与结果

| # | 命令 | 结果 |
|---|---|---|
| 1 | `dotnet build QQFO/P81Agent/P81Agent.csproj -c Release --nologo -v minimal` | 0 警告 / 0 错误，`build_exit=0` |
| 2 | `dotnet QQFO.P81Agent.dll --navigation-smoke` | `NavigationSmoke PASS 42 checks`，`navigation_smoke_exit=0` |
| 3 | `dotnet QQFO.P81Agent.dll --core-smoke` | `core_smoke=PASS`（139 项既有回归 + drain/lease/锁生命周期） |
| 4 | `dotnet QQFO.P81Agent.dll --cave-smoke` | `CT Demo PASS`（19 项 Iced / 33 指令 / 6 字段 24B / 1 lock / 字节还原） |
| 5 | `dotnet QQFO.P81Agent.dll --memory-smoke` | `PASS Memory.dll exact read of test-owned process` |
| 6 | `python tools/verify_recognition_agent.py --p81 outputs/p83/.../runtimes/win-x64/native QQFO/P81Agent/bin/Release/net10.0-windows/QQFO.P81Agent.exe` | 业务断言全过，含 `PASS QQFO_MoveTo dispatch`；**teardown 仍抛 `OSError WinError 0xe06d7363`**，脚本未跑到退出码 0 |

命令 2–5 的完整输出在 `a8-navigation-smoke.log`；命令 6 的输出未落盘（沿用 [A04 实机验收记录](A04_MOVETO_LIVE_ACCEPTANCE.md) 与既有回归结论），其 teardown 异常在 [工程接续审计](../engineering/WORKBUDDY_PROJECT_AUDIT.md) §7 中登记为当前阻塞。

### 关键断言摘录（§1 的 A/B 级）

- 参数：缺 x/y、缺 `tolerance`、`tolerance<=0`、`max_steps` 越界、`step_timeout_ms > timeout_ms`、分数坐标、负 map_resource 全部被拒绝；`target_x/target_y` 别名与数字字符串可用；默认 `timeout=30000 / step=3000 / max_steps=8 / stall_limit=3`。
- 距离：`Distance(0,0,3,4)=5`；`Distance(8686,5002,8500,5500)=531.6013544000805`，与 00:47 实机日志一致。
- 决策：`distance<=tolerance` 才 `Arrived`；`move_submitted` 后位置未变仍是 `Wait`（**投放≠到达**）；单步超时→`Submit`；stop 优先于 arrival；地图不匹配/不可达/总超时/步数上限/停滞/busy/会话失效各有独立 status 且带 reason 与实测 distance。

## 3. C 级最小 Pipeline 草案（未验证、未注册 GUI）

设计依据：Maa 的 `next` 候选按序尝试，识别失败的候选会被跳过，识别成功的节点执行其 `next`。因此用「到达检查 + 投放」交替的**有限链**实现有界重试，目标 x/y 由 `pipeline_override` 静态注入。

```json
{
  "Test_C04_NavigateTo": {"action": "DoNothing", "next": ["Nav_Arrival_0", "Nav_Step_1"]},
  "Nav_Arrival_0": {"recognition": "Custom", "custom_recognition": "QQFO_CheckPosition",
    "custom_recognition_param": {"coordinate_space": "world", "x": "{x}", "y": "{y}", "tolerance": "{tolerance}"},
    "next": ["Nav_Done"]},
  "Nav_Step_1": {"action": "Custom", "custom_action": "QQFO_MoveTo",
    "custom_action_param": {"x": "{x}", "y": "{y}"}, "next": ["Nav_Arrival_1", "Nav_Step_2"]},
  "Nav_Arrival_1": {"recognition": "Custom", "custom_recognition": "QQFO_CheckPosition",
    "custom_recognition_param": {"coordinate_space": "world", "x": "{x}", "y": "{y}", "tolerance": "{tolerance}"},
    "next": ["Nav_Done"]},
  "Nav_Step_2": {"action": "Custom", "custom_action": "QQFO_MoveTo",
    "custom_action_param": {"x": "{x}", "y": "{y}"}, "next": ["Nav_Fail"]},
  "Nav_Done": {"action": "DoNothing"},
  "Nav_Fail": {"action": "DoNothing"}
}
```

**未落地理由**（不得据此声称 C 级通过）：
1. 候选节点的 `timeout` 在 `next` 列表中表现为「跳过」而非「等待」（见 17:04 本地探针），「等待位置变化」需要 `pre_delay`/`rate_limit` 且语义尚未实测；
2. arrival 成功时 `Nav_Done` 可能由父列表与 `Arrival.next` 重复触发，次数未验证；
3. 未验证 Maa 停止在长链中的中断行为、会话失效时的清理；
4. 有限链是固定步数，尚未与 `NavigationPlanner` 的 `max_steps`/`stall_limit`/`timeout_ms` 决策结果打通。

下一批次先把决策引擎接成可观测的 Custom Recognition/Action 原子能力，再用真实 Maa IPC 跑 C 级，通过后才在 `interface.json` 注册 `C04 QQFO_NavigateTo` 任务。

## 4. 本轮未覆盖 / 明确不声明的内容

- 没有执行任何真实客户端导航测试，也没有复跑已通过的 A04 实机测试。
- 没有把离线断言标为真实游戏导航 PASS；没有把「投放成功」当作「到达」。
- 没有修改 `QQFO/P81Agent/P611/P611Cave.cs` 或 `P611OfflineRun.cs`（本轮开始/结束 SHA-256 一致，见 [审计](../engineering/WORKBUDDY_PROJECT_AUDIT.md) §0 与阶段汇报）。
- 没有改动 `pipeline/moveto.json` 或 A04 任务表；已通过的 MoveTo 调用链保持原样。
- 未实现跨图导航与路径点分段（`NavigationReader.Search` 目前只返回布尔可达性）。
