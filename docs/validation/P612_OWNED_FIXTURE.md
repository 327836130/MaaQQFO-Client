# P6.12 自有 x86 测试

本包的独立 Windows 测试窗口由 `MoveToFixture.exe` 提供。窗口的周期线程消费请求并逐步更新坐标。界面上蓝点为当前位置，红点为目标。输入 X、Y 后可使用 **Manual move**，也可用 **Pause** 暂停坐标更新或 **Stop** 清理待执行请求及移动状态。

## Maa 测试

1. 在解压目录启动 `MoveToFixture.exe`，再启动同一目录的 `MFAAvalonia.exe`。
2. 选择控制器 **MoveToFixture 自有窗口**，绑定标题为 `MaaQQFO MoveToFixture x86` 的窗口。两个窗口的标题相同，做双开验证时可先绑定第一个窗口，再启动第二个窗口用于另一份配置。
3. 运行 **自有窗口 相对移动 X+120**。冷启动的 `(80,90)` 应逐步走到 `(200,90)`。再运行 **自有窗口 绝对移动到 240,180**。检查蓝点和最终坐标。
4. 勾选 **Pause** 后运行一个目标与当前坐标不同的任务。约 3 秒后应看到 `fixture_timeout` 和 `stopConfirmed=true`。也可以在等待时按 Maa 的停止按钮，日志应出现 `fixture_cancelled`。取消勾选后重跑，核对可以继续移动。

`QQFO_MoveToFixture` 的参数包括 `mode`（`absolute` 或 `relative`）、`coordinate_space`（`world`）、整数 `x/y`、每轴 `tolerance`（0–20）、`timeout_ms`（1–4500）。位置范围是两轴各 0–1000。Maa 系列测试使用官方 Agent 连接。独立测试使用 `p81-agent\QQFO.P81Agent.exe --move-fixture-file <十进制HWND> fixture-config\absolute.json`。可用 PowerShell 的 `Get-Process MoveToFixture | Select-Object Id,MainWindowHandle` 查看窗口句柄。也可用 `--move-fixture` 直接传 JSON。Ctrl+C 请求取消。

窗口状态依次显示当前坐标、目标坐标、周期次数、已接收执行次数、到达次数、移动标记、暂停标记、频率设置、来源、请求状态、执行线程 ID。由窗口在原有 Win32 消息循环中发布 `IDLE / PENDING / EXECUTING / RETURNED`。执行过程很短，外部采样可能跳过 `EXECUTING`。到达由最终坐标和完成次数核验。取消和超时会报告是否确认停止。

## 构建与边界

在 Windows 安装 VS C++ x86 工具及 global.json 锁定的 .NET SDK 10.0.404。运行 `cmd /c tools\build_move_fixture.cmd` 构建和自检。运行 `tools/build_p81.ps1` 打包现有宿主、资源、Agent 和测试窗口。打包依赖沿用 MaaFramework 5.14.3、.NET Binding 5.10.0 和 Memory.dll 1.2.28（`6f0b21756a60a3a7ee815d623a8dc2c99eab323b`）。Memory.dll 现有只读路径由原有回归覆盖。自有移动走测试窗口公开控件，正式 `QQFO_MoveTo` 返回 `executor_unavailable`。

P6.12 的 Code Cave、指令编解码与外部地址配置没有实现。QQ幻想的真实目标接入仍未验证。用户可直接测试自有窗口路径，无需提供游戏地址或启动游戏。

## 本地验收记录

2026-12-02 使用 .NET SDK 10.0.402 构建了 C++ PE32 窗口和 C# Agent，运行 `python tools/verify_owned_movement.py <打包目录>`。Maa 5.14.3 实际调用结果覆盖相对和绝对移动、中间坐标、已在目标时不重复提交、同窗口并发拒绝、超时、Maa 停止、停止后新请求及双窗口隔离。两组执行线程 ID 均与各自窗口线程 ID 一致。独立入口验证了配置缺项、失效窗口拒绝和新进程连接。测试依据实际状态与计数断言，耗时随周期和 Windows 调度变化。

既有 Agent 核心、Memory.dll 精确读取、P8.1–P8.3.1 的自动回归已通过。Release 解决方案构建成功，解决方案测试共通过 139 项，包括修复冷启动类型解析后通过的 Markdown HTML 112 项。保留既有 NuGet 告警和 A12 发布门槛。两个 Maa 调用使用各自的原生 Tasker 和 Win32 Controller。MFAAvalonia 图形界面人工操作及窗口线程异常恢复仍待实测。
