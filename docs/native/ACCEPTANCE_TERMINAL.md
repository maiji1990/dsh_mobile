# ACCEPTANCE_TERMINAL — 原生终端真机验收（ADR-0041）

> 状态：**待执行**（PR-TERM-0 只立文档；代码自 PR-TERM-1 起）。
> 规则：没有真机记录的格子不勾通过（AGENTS 规则 5 / 9）；每项须附设备、ROM、APK SHA-256、logcat 片段与截图。

## 设备与构建登记

| 日期 | 设备 / Android | APK SHA-256 | 构建 | 结论 | 证据 |
|---|---|---|---|---|---|
|  |  |  |  |  |  |

## 验收项（与任务清单 §7.3 对应）

| 编号 | 场景 | 期望 | 状态 | 证据 |
|---|---|---|---|---|
| TERM-D01 | 更多 → 功能 → 终端 进入 / 返回 | 独立 Activity；返回回到「更多」；不改三栏 | 待执行 | |
| TERM-D02 | 登录 shell | 提示符为 root；`whoami` = root；`$SHELL` 为登录 shell | 待执行 | |
| TERM-D03 | Ctrl-C / Ctrl-D | `sleep 100` 可中断（130）；退出 shell 后会话关闭且无残留进程 | 待执行 | |
| TERM-D04 | 窗口尺寸 | 旋转 / IME 弹出后 `stty size` 与可视行列一致；TUI（如 `top`）重排正确 | 待执行 | |
| TERM-D05 | 选择与复制 | 双向选择、宽字符与换行正确；复制内容与屏幕一致 | 待执行 | |
| TERM-D06 | OSC 52 | 允许写入剪贴板但**上限 64 KiB**；仅前台生效；非法 Base64 被忽略 | 待执行 | |
| TERM-D07 | 100 MB 压测 | `head -c 100000000 /dev/urandom | base64` 持续输出：UI 不冻结、内存有界（scrollback 5000 行）、可随时 Ctrl-C | 待执行 | |
| TERM-D08 | 会话生命周期 | 后台 / 锁屏 / 切回不丢会话；App 强杀后无 guest 残留 | 待执行 | |
| TERM-D09 | 无障碍与字号 | TalkBack 可读出终端区块；1.3x 字号不裁切 | 待执行 | |

## 桌面基线（每个 PR 必跑）

- `dotnet test tests/DshMobile.Core.Tests`（含 `tests/DshMobile.Core.Tests/Terminal/*`）
- `dotnet test tests/DshMobile.Runtime.Tests`、`tests/DshMobile.Application.Tests`、`tests/DshMobile.Agent.Tests`
- `dotnet build DshMobile.slnx -c Debug` 0 错误；`XmlFirstUiGateTests` / `NoBusinessWebViewGateTests` 保持绿
