# P8.1 首批原子能力实测

测试包是 `MaaQQFO-P8.1-win-x64.zip`。解压到单独目录，启动 `MFAAvalonia.exe`。窗口标题应显示 `MaaQQFO P8.1 v0.1.0`。桌面宿主需要 Windows x64 和 .NET 10 Desktop Runtime，随包的 C# Agent 自包含。资源和测试任务随包加载。测试过程只读取游戏进程和验证窗口绑定。

## 第一次实测

1. 保持一个 QQ幻想客户端已登录并显示在桌面上。在 MAA 的设备或窗口列表选中该游戏窗口。若开启了多个客户端，按游戏窗口与 PID 确认目标，并保持窗口可见。
2. 只勾选 **P8.1 初始化综合测试**，点击开始。选角窗出现后核对人物、运行期 ID、等级、地图、PID 和窗口。选择与 MAA 已连接窗口对应的角色。
3. 在 MAA 日志查看 `selected → bound → binding_valid → ready`。若只有 `access_error_5`，记录一次 R02 输出和选角窗状态后结束本组。该状态表示当前进程无法取得只读句柄。配合使用双方同一用户批准的权限环境。
4. 只勾选 **A03 解除绑定** 运行，再执行 **R03 检查绑定** 和 **R04 检查就绪**。二者应报告 `unbound`。游戏客户端仍保持开启。

MAA 在执行 Pipeline 前已创建 Controller。A01 可显示所有候选角色，A02 只接受对应窗口。在初始选角改为另一窗口时，应得到 `controller_window_mismatch`。切回 MAA，连接该窗口，再执行综合测试。独立 A02 需要在同一个 MAA 实例及 Controller 生命周期内先执行 A01。改变窗口或重建实例后用综合入口重新建立会话。

## 场景和观察项

| 场景 | 入口和预期 |
|---|---|
| 无游戏 | 双击 `启动无客户端测试窗口.cmd`。MAA 选择 `MaaQQFO P8.1 测试窗口`，执行 R01、R02，应返回 `no_client`、空人物列表。 |
| 单开、双开已登录 | 运行 R01 和 R02，核对候选数量、身份和逐窗人物字段。 |
| 双开其中一个未登录 | 运行 R02，已登录窗口与其余候选状态独立。观察 `scene_not_initialized`、`role_missing`、`role_incomplete` 或 `map_loading`，按游戏当时画面记录。 |
| 取消与停止 | 打开 A01 后点击取消。另运行一次 A01，点击 MAA 停止，确认选角窗退出。 |
| 验证错绑 | MAA 连接 A 窗口，在 A01 明确选择 B，然后执行 A02。预期 `controller_window_mismatch`。 |
| A 到 B | 综合入口选 A，R03 应通过。执行 A03，再将 MAA 窗口换到 B，运行综合入口，应为新会话。 |
| 绑定时退出、重新登录 | 绑定后关闭目标窗口或重新登录另一人物，再执行 R03。检查失效状态、旧会话无法继续，以及未自动改绑。 |

日志位于压缩包解压目录的 `logs`。按 `QQFO_FindClients`、`QQFO_FindCharacters` 等注册名查找结果。对外分享时可遮盖人物信息和本机路径。

## 依赖、证据和性能

- SDK 10.0.402，MaaFramework 原生运行时 5.14.3，官方 .NET Binding 5.10.0。直接使用 `MaaAgentServer`。Memory.dll 版本 1.2.28，目标 `netstandard2.0`，从固定源码构建为 x64，授权和源码 ZIP 随包。包内 `p81-provenance.json` 记录源码与二进制哈希。[Memory.dll 上游提交](https://github.com/erfg12/memory.dll/tree/6f0b21756a60a3a7ee815d623a8dc2c99eab323b)
- P7.2/P7.3/P7.9 调查提供候选身份、属性和场景布局。Agent 每次读取前核验固定版本的两个运行期指令片段，采样后复核场景和身份。未知、变化中或解析失败的状态不通过 R04。
- 本机实际加载八个 Pipeline 入口。官方通信完成识别与动作 JSON 往返、R01、R02、A03 和 Maa 任务停止。MFAAvalonia 桌面启动并自动连接 C# Agent。普通环境 R02 返回 Windows 错误 5。用户于 2026-12-01 23:28–23:30 使用授权环境复测，R02 成功读取 60 级人物、运行期 ID、职业原值、华山脚及原状态，A01 记录 `cancelled` 和 `selected`。
- 首轮实机初始化在 A02 抛出 `MaaTaskerGetController` 托管包装异常。修正版从回调上下文通过官方 C API 获取借用的 Tasker 和 Controller，再读其 JSON 信息。跨进程回归验证实际返回 Controller 信息，实机复测验证了同一 HWND 绑定。[MaaFramework 5.14.3 Controller API](https://github.com/MaaXYZ/MaaFramework/blob/v5.14.3/include/MaaFramework/Instance/MaaController.h)
- 同进程 Memory.dll 成功读取自有测试数据。合成会话覆盖无客户端、单开、双开、部分未登录、取消、A→B、拒绝选 A 控 B、身份变化、窗口退出和旧会话失效。绑定成功后，连续 R03/R04 重用同一读取实例。A03 和失效检查释放实例。R02 每次扫描独立管理候选句柄。

本机每项预热 15 次，稳定样本 100 次。计时单位为微秒，Maa 项包含任务提交、空 Custom 往返和完成状态查询。`direct_function` 的中位数低于本机在该测量方式下的有效分辨率。

| 项目 | 首次 | P50 | P95 | P99 | 最大 |
|---|---:|---:|---:|---:|---:|
| Maa 空 Custom 任务 | 3150.8 | 2854.0 | 3453.2 | 3722.3 | 3771.4 |
| C# 函数 | 26.2 | <0.1 | 0.1 | 0.1 | 0.1 |
| Memory.dll 自有进程读取 | 32.6 | 0.3 | 0.4 | 3.2 | 5.3 |
| 单人物合成扫描 | 1180.2 | 0.1 | 0.2 | 4.2 | 5.6 |
| 双客户端合成扫描 | 32.2 | 0.1 | 0.2 | 2.9 | 3.9 |
| R03 合成会话 | 32.8 | 0.1 | 0.2 | 3.6 | 6.1 |
| R04 合成会话 | 31.1 | 0.1 | 0.2 | 0.2 | 3.4 |

独立运行 R02、R03 或 R04 可生成性能日志。R03 与 R04 需要先初始化。日志 `PERF` 包含首次和稳定统计。只有 `PERF_SAMPLE_STATUS` 的 `noncomparable=0` 代表这组样本始终可用且候选身份一致。实机性能与合成数据分别记录。以上数据只用于 P8.1，未测量 Code Cave 业务。

## 单开实机日志摘录

2026-12-01，本地 `artifacts/p81-rc5/logs/log-20261201.log`。角色姓名、运行期 ID 和本机路径省略。

| 时间 | 节点或事件 | 返回状态 |
|---|---|---|
| 23:34:29.712 → 23:34:29.888 | MAA 停止正在等待选择的任务 | `cancelled` |
| 23:35:23.534 | A01 | `selected` |
| 23:35:26.606 | A02 | `bound` |
| 23:35:29.630 | R03 | `binding_valid`，Controller HWND 和人物窗口一致 |
| 23:35:33.110 | R04 | `ready` |
| 23:35:36.484 | A03 | `unbound` |
| 23:35:39–23:35:46 | 初始化综合测试 | `discovered → scanned → selected → bound → binding_valid → ready` |

双开、部分客户端未登录、窗口错配、退出和重登仍需实机检查。
