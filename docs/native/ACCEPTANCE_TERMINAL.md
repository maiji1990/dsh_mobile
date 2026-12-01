# ACCEPTANCE_TERMINAL — 原生终端真机验收（ADR-0041）

> 状态：**部分执行**（2026-11-30，M2007J1SC / Android 17；详见 [parity 记录](../migration/parity/2026-11-30-M2007J1SC-A17-native-terminal.md)）。
> 规则：没有真机记录的格子不勾通过（AGENTS 规则 5 / 9）；每项须附设备、ROM、APK SHA-256、logcat 片段与截图。

## 设备与构建登记

| 日期 | 设备 / Android | APK SHA-256 | 构建 | 结论 | 证据 |
|---|---|---|---|---|---|
| 2026-11-30 | M2007J1SC（LineageOS） / Android 17 (API 37) | Release `BDB578F1…071F`；Debug perf APK | Debug + Release（TrimMode=full） | 入口/shell/输入/颜色/换行/旋转/100 MiB 吞吐/S1 通过；IME 中文、TUI、选择、OSC 52、后台未验 | `docs/migration/parity/2026-11-30-M2007J1SC-A17-native-terminal.md` |

## 验收项（与任务清单 §7.3 对应）

| 编号 | 场景 | 期望 | 状态 | 证据 |
|---|---|---|---|---|
| TERM-D01 | 更多 → 功能 → 终端 进入 / 返回 | 独立 Activity；返回回到「更多」；不改三栏 | ✅ | `term-first-open.png`、`term-release.png` |
| TERM-D02 | 登录 shell | 提示符为 root；`whoami` = root；`$SHELL` 为登录 shell | ✅（提示符与 whoami；`$SHELL` 未单独取） | `term-whoami-stty.png` |
| TERM-D03 | Ctrl-C / Ctrl-D | `sleep 100` 可中断（130）；退出 shell 后会话关闭且无残留进程 | 部分：Ctrl-C 通过键栏 CTRL 双击锁定 + 字母 c 验证（^C 后提示符返回）；Ctrl-D 未测 | `term-ctrlc.png` |
| TERM-D04 | 窗口尺寸 | 旋转 / IME 弹出后 `stty size` 与可视行列一致；TUI（如 `top`）重排正确 | ✅ | `term-whoami-stty.png`、`term-landscape.png`、`term-top.png` |
| TERM-D05 | 选择与复制 | 双向选择、宽字符与换行正确；复制内容与屏幕一致 | ✅（含 CJK 宽字符选区、复制后粘贴不自动执行；候选词精确选择未复现） | `term-selection.png`、`term-selection-cjk.png`、`term-selection-cjk-paste.png` |
| TERM-D06 | OSC 52 | 允许写入剪贴板但**上限 64 KiB**；仅前台生效；非法 Base64 被忽略 | 待执行 | |
| TERM-D07 | 100 MB 压测 | `head -c 100000000 /dev/urandom | base64` 持续输出：UI 不冻结、内存有界（scrollback 5000 行）、可随时 Ctrl-C | 部分：`dd` 100 MiB（13.9 GB/s）UI 未冻结；持续 urandom 输出与 Ctrl-C 未测 | `term-stress.png` |
| TERM-D08 | 会话生命周期 | 后台 / 锁屏 / 切回不丢会话；App 强杀后无 guest 残留 | 部分：HOME → 最近任务返回后会话与内容保留；锁屏与强杀未测 | `term-resumed.png` |
| TERM-D09 | 无障碍与字号 | TalkBack 可读出终端区块；1.3x 字号不裁切 | 待执行 | |

## 桌面基线（每个 PR 必跑）

- `dotnet test tests/DshMobile.Core.Tests`（含 `tests/DshMobile.Core.Tests/Terminal/*`）
- `dotnet test tests/DshMobile.Runtime.Tests`、`tests/DshMobile.Application.Tests`、`tests/DshMobile.Agent.Tests`
- `dotnet build DshMobile.slnx -c Debug` 0 错误；`XmlFirstUiGateTests` / `NoBusinessWebViewGateTests` 保持绿
