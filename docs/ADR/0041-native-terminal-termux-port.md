# ADR-0041：恢复原生终端（Termux terminal-emulator / terminal-view 的 C# 移植）

- **状态**：已接受（2026-11-29；项目负责人三项决策：独立 `TerminalActivity`／SSH 交互 shell 为 P1／scrollback 5000 行 + 100 MB 输出验收 + 保留 root 登录 shell）。**尚未实施**：本 ADR 只记录决策与边界，代码、单测与真机证据均未产生。本 ADR **只取代 [ADR-0028](0028-remove-native-terminal-and-plugin-pages.md) 中「删除终端页」的部分**；插件页移除、三栏导航与其余决策继续有效。
- **关联**：[ADR-0028](0028-remove-native-terminal-and-plugin-pages.md)（移除终端页与插件页；本 ADR 部分取代其终端部分）、[ADR-0025](0025-terminal-v2-flow-control-and-links.md)（旧 WebView 终端 V2 的流控与链接策略，不恢复）、[ADR-0021](0021-product-ui-material3.md)（Material 3 与三栏导航）、[ADR-0007](0007-source-ownership-csharp-first.md)（C#-first）、[ADR-0018](0018-remove-dshbox.md)（无 AAR / 无 Java 业务层 / 无 Gradle）、[ADR-0012](0012-csharp-ssh-client-sshnet.md) / [ADR-0013](0013-remote-dsh-start-stop-shadow.md)（远程 SSH，P1 的复用边界）
- **输入 / 任务拆分**：[DSH_Mobile_原生终端移植任务清单](../plan/DSH_Mobile_原生终端移植任务清单.md)
- **代码基线**：2026-11-29 工作副本（`main` @ `f1f58dc`），.NET SDK `11.0.100`，`minSdk=29`，`TrimMode=full`，目标 API 37
- **上游**：`termux/termux-app` `v0.118.3`（`5b657c6adf4304e5198951ce815fe0205dcac29c`，2025-05-22）的 `terminal-emulator` / `terminal-view`
- **约束**：[AGENTS.md](../../AGENTS.md) 规则 1–12；零 JDK / 零 Gradle；无真机证据不得宣称通过；失败一律稳定错误码、不伪造成功

---

## 背景

### 1. 终端页为什么被删

[ADR-0028](0028-remove-native-terminal-and-plugin-pages.md)（2026-11-17，含 Android 17 arm64 真机验收）删除了 App 内的终端页与插件页，导航固定为「会话 / 工作区 / 更多」三栏。其核心理由不是「终端没价值」，而是：

- 当时终端是 **xterm.js + WebMessagePort** 的自研 WebView 渲染链：页面、CSP、资源拦截、`TYPE_NULL` 键盘、键盘避让、会话回放与重命名都由 App 维护；
- 它是 App 里唯一自研的 WebView 渲染链，维护成本与「跑 DSH 工具」的收益不成比例；
- 需要命令行时，用户可以在 DSH 会话里完成。

插件页同时移除；本 ADR **不恢复插件页**，也不改变三栏导航。

### 2. 为什么现在恢复

1. **需求变化**：项目负责人明确要求 App 内提供可用终端，用于在 guest 环境里直接执行命令、查看 DSH 工具链与调试（2026-11-29 决策）。
2. **技术路线变了**：这次不恢复 WebView，而是移植 Termux 的 **原生 View** 渲染（`TerminalView` + `TerminalRenderer`）。业务 WebView 仍为零，ADR-0028 真正反对的「自研 WebView 渲染链」不再存在。
3. **后端已经就位**：C# 侧已有 [NativePty](../../src/DshMobile.Native/NativePty.cs)、[ProotPtySession](../../src/DshMobile.Runtime/Guest/ProotPtySession.cs)、[TerminalCommandBuilder](../../src/DshMobile.Runtime/Guest/TerminalCommandBuilder.cs) 与 [PtyProbe](../../src/DshMobile.Application/Runtime/PtyProbe.cs)。缺的只是 emulator 与 view，不需要新的原生层。
4. **上游适合翻译**：`terminal-emulator` / `terminal-view` 是 **Apache-2.0**（`termux-app` 的明确例外），UI 只依赖 Android Framework `View`（无 AppCompat / 第三方 UI 库）；emulator 约 6.2k 行、测试是纯 JUnit 3，可移植到 xUnit。
5. **成本可控**：不引入 JDK / Gradle / JNI；不进入 DSH 内核；终端只写 PTY 字节，不构造 shell 命令。

### 3. 当前代码事实

| 事实 | 位置 / 结论 |
|---|---|
| PTY 能力 | `NativePty` 已有 spawn / read / write / resize / wait / kill；`ProotPtySession` 已有 HUP→KILL→close 的 dispose 顺序与 `Completion` |
| 登录 shell | `TerminalCommandBuilder.LoginShell()` 以 `-0` / `--login` / `--noprofile` 启动 guest bash，环境含 `TERM=xterm-256color`、`COLORTERM=truecolor`；已被 PTY 自检使用 |
| 协调器 | [RuntimeCoordinator](../../src/DshMobile.Application/Runtime/RuntimeCoordinator.cs) 的 `SemaphoreSlim _op` 是单操作锁；终端打开只应在锁内做「确保 guest 资产 + spawn」，会话生命周期在锁外 |
| 旧会话实现 | `DshMobile.Application/Terminal/TerminalSessions.cs`（501 行）等在删除提交 `75208e4` 中移除；可参考会话列表语义，但 xterm.js 的 256 KiB 原始回放不再需要 |
| Android 底座 | 三栏 `MainActivity`；[DshActivity](../../src/DshMobile.Android/Ui/DshActivity.cs) + [Edges](../../src/DshMobile.Android/Ui/Edges.cs)（IME 底部 insets）；Material 3 主题；`TrimMode=full`；未声明 `ConstraintLayout`；触控基线 48dp |
| 门禁 | `NoBusinessWebViewGateTests`、[build-clean-release-apk.ps1](../../tooling/build-clean-release-apk.ps1)、[UpstreamPinnedValuesTests](../../tests/DshMobile.Runtime.Tests/UpstreamPinnedValuesTests.cs) |
| 上游 Android 依赖 | `TerminalEmulator` 使用 `android.util.Base64`（OSC 52）；`KeyHandler` 只使用 `KeyEvent` 常量；`WcWidth` 是 Unicode 15 表；`TerminalRenderer` 用 `drawTextRun(char[], …)`；`TerminalView` 用 `BaseInputConnection` + `InputType.TYPE_NULL` + dead key |
| 上游并发模型 | `TerminalSession` 用 3 条线程 + `MainThreadHandler`，最终在**主线程** `append`；emulator/buffer/row 内部无 `synchronized`。本 ADR **不照搬**该模型（见决策 4） |

### 4. 硬约束

- 规则 1：不重写 / 不移植 DSH 内核；终端只跑 PRoot 内的 guest 登录 shell。
- 规则 2：业务逻辑、状态机在 C#；禁止重新引入 Gradle / Java Facade / Kotlin 业务层。
- 规则 4：上游代码保留路径、commit 与许可证声明；本仓库自有名称不用 `dshbox`。
- 规则 5 / 9 / 12：失败给稳定错误码；无真机证据不宣称通过；界面用 Material 3 并附截图级验收。
- 规则 11：不削弱主机密钥固定、权限门禁与命令参数引号；终端输入是 PTY 字节，不拼 shell 字符串。
- 零 JDK / 零 Gradle：本移植全部落在 .NET 11 + Android Framework，不新增构建链。

---

## 决策

### 1. 恢复范围与入口：独立的 `TerminalActivity`，不恢复第四栏

- 终端是「更多 → 功能 → 终端」进入的**二级页面**：`TerminalActivity : DshActivity`，承载工具栏 + 终端 View + Extra Keys。
- **不**改 [MainActivity](../../src/DshMobile.Android/MainActivity.cs) 的三栏、宽屏双栏、Tab 保存逻辑；不恢复 ADR-0021 的「终端栏」。
- 开发者选项里的「PTY 自检」（`runtime.pty-probe`）保持不变，继续作为真机 PTY 回归手段。
- `TerminalActivity` 声明与 `MainActivity` 相同的 `ConfigurationChanges`（orientation / screenSize / screenLayout / smallestScreenSize / keyboard / keyboardHidden）与 `AdjustResize`，旋转与键盘不重建会话。

理由：三栏与宽屏双聊是当前产品导航的一部分；终端是高频但独立的工具页，用 Activity 改动面最小，也不需要把会话生命周期绑到 Fragment 的 show/hide。

### 2. 分层与所有权

| 层 | 负责 | 明确不做 |
|---|---|---|
| `DshMobile.Core.Terminal` | `TerminalEmulator`、`TerminalBuffer`、`TerminalRow`、`TextStyle`、`TerminalColors`、`TerminalColorScheme`、`WcWidth`、`TerminalKey` / `KeyHandler`、`ITerminalOutput` | 不引用 Android、不做 I/O、不持有锁、不回调 UI |
| `DshMobile.Application.Terminal` | `TerminalSession` / `TerminalSessions`、有界读环、drain、视口快照、出站写队列、错误码映射 | 不引用 Android、不长期持有协调器 `_op` |
| `DshMobile.Runtime` | 现有 `GuestPtySession` / `ProotPtySession` / `ProotGuestProcess`；P1 的 `SshShellSession` | 不感知会话列表、不做 UI 决策 |
| `DshMobile.Android.Terminal` | `TerminalActivity`、`TerminalView`、`TerminalRenderer`、IME、选择手柄、Extra Keys | 不解析 VT / OSC、不管理 PTY |
| `DshMobile.Native` | `NativePty` 现有 API | 本 ADR 不新增原生代码 |

**不新增 `ITerminalTransport`**：现有 `GuestPtySession` 就是传输契约；再抽象一层会让 Runtime 依赖 Core 的 UI 语义，且没有第二个实现需要统一（SSH 是 P1，可继续实现同一基类）。

### 3. 只移植 emulator 与 view，不移植会话 / JNI

移植：

- `terminal-emulator`：`TerminalEmulator`、`TerminalBuffer`、`TerminalRow`、`TextStyle`、`TerminalColors`、`TerminalColorScheme`、`WcWidth`、`KeyHandler`（拆成纯 `TerminalKey` + 映射）、`TerminalOutput`（改为 `ITerminalOutput`）。
- `terminal-view`：`TerminalView`、`TerminalRenderer`、`TerminalViewClient`、`GestureAndScaleRecognizer`、`textselection/{CursorController, TextSelectionCursorController, TextSelectionHandleView}`、3 个字符串、2 个 handle drawable。

不移植：

- `JNI.java`、`termux.c`：使用现有 `NativePty`（已在真机 PTY 自检中验证）。
- `TerminalSession.java`、`TerminalSessionClient.java`：会话状态机在 Application 重写，不照搬 3 线程 + `ByteQueue` + `Handler`。
- `ByteQueue.java`、`Logger.java`：读环与日志由 Application 提供；上游的 base64/WebMessagePort 管线不复存在。
- 不引入 `termux-app` 的 `app` / `termux-shared` 代码，不新增 Gradle 模块。

### 4. 线程、内存与背压：单写者 + 短锁 + 视口快照

不采用上游「主线程 append」，也不采用「后台 append + UI 直接读 buffer」：

~~~text
PTY read pump (background) ──▶ bounded byte ring (per session, 256 KiB)
                                      │ 满则暂停读取 → PTY 反压 → shell 写阻塞
Session drain loop (per session) ─────┘
   每次 ≤16 KiB：lock(_gate) { TerminalEmulator.Append }
                                      └──▶ 合并 ScreenUpdated（≤60/s）
UI OnDraw ──▶ lock(_gate) { CopyViewport(...) } ──▶ TerminalRenderer.Render
键盘/粘贴/辅助键 ──▶ WriteAsync ──▶ 有界出站队列 ──▶ writer task ──▶ PTY
~~~

- **单写者**：append / resize / reset 只由会话 drain 线程执行；Core 本身不加锁，调用方保证串行写。
- **短锁**：append 每次 ≤16 KiB；UI 只在锁内拷贝可见视口（文本 + style + 光标 + 选择），**锁内不做 Canvas/JNI、不回调 UI**。
- **后台继续消费**：drain 独立于 UI，离开终端页或切后台时输出仍被消费，不会把 shell 冻住。
- **有界内存**：inbound 256 KiB/会话；**不保留原始字节回放**；scrollback 固定 **5000 行**；并发会话上限 **4**（超出返回 `TERMINAL_SESSION_LIMIT`）。
- **100 MB 验收**：输出不进入无界队列；scrollback 固定，旧行丢弃；结束时以最后一屏与提示符为准。
- **出站写**：独立队列 + writer task；UI 永不因 PTY 缓冲满而阻塞；写失败转会话错误状态。
- **resize**：UI 计算行列后 `RequestResize` 入控制队列；drain 线程改 emulator，再异步 `ResizeAsync`（ioctl）。
- **退出**：由 `Completion` 驱动，状态转 `Exited`，保留最后屏幕并显示「会话已结束（exit N）」；不自动关闭。

内存估算：5000 行 × 80 列 × 约 10 B/cell ≈ **4 MB/会话**，加行开销与 inbound 256 KiB；4 会话约 20 MB 量级，不含渲染缓冲。

### 5. 终端能力边界

**保留**（按上游 0.118.3 的支持范围）：

- 16 色 / 256 色 / truecolor 的 SGR；bold、dim、italic、underline、inverse、strikethrough（按上游实现）；
- 光标移动/形状/闪烁、擦除、插入/删除、滚动区、tab、字符集；
- 主/备用屏幕、scrollback 5000 行、resize/reflow；
- OSC 标题、颜色查询/设置/重置、bell、OSC 52 剪贴板（受 §10 限制）；
- 鼠标上报（由上游支持范围决定）；
- 选择、按词边界、复制/粘贴、滚动回看；
- Unicode 15 字宽（CJK / emoji / 组合字符）。

**明确不做（本期）**：

- 搜索栏、web-links / 链接确认、会话重命名、字号以外的行距/主题编辑器（ADR-0025 的 V2 功能不随迁）；
- 图片协议（sixel / kitty / iTerm2 inline image）、命令补全、AI 建议、会话落盘恢复；
- 远程 SSH 交互 shell（P1，见决策 8）。

### 6. 键盘、IME 与辅助键

- 保留上游 `BaseInputConnection` 行为：`InputTypes.Null`（关闭联想，保证退格与快捷键准确）、`CommitText` / `SetComposingText` / `FinishComposingText` / `DeleteSurroundingText` / `SendKeyEvent`。
- 保留 dead key 归一化：`0x02DC -> ~`、`0x02CB -> 反引号`、`0x02C6 -> ^`；中文/第三方输入法下符号键不能失灵。
- Extra Keys：ESC / TAB / CTRL / ALT / 方向 / HOME / END / PGUP / PGDN / 减号 / 竖线 / 粘贴；CTRL、ALT **单击粘滞、双击锁定**；长按重复；高度 **≥48dp**（仓库触控基线）。
- 粘贴不自动追加回车、不自动执行。

---

### 7. root 登录 shell 与信任边界

- 复用 `TerminalCommandBuilder.LoginShell()`：PRoot `-0`（root）、`--login`、`--noprofile`；环境变量与 PTY 自检一致（`TERM=xterm-256color`、`COLORTERM=truecolor`、`HOME=/root` 等）。
- 终端只**写 PTY 字节**，不构造 argv、不拼 shell 字符串；用户输入就是终端输入，由 shell 自行解析（规则 11 的 argv 引号要求针对 guest 命令，终端不绕过它）。
- 信任边界与 DSH 相同：guest 内 root、PRoot 绑定不变（`/system`、`/apex`、`/proc`、`/dev`、user-data 等）；**不新增宿主权限、不新增宿主文件访问、不新增后台服务**。
- 不恢复 `GuestUser` 供给：登录 shell 以 root 运行是明确决策，不因提示符用户名缺失而伪造用户。
- 登录 shell 的环境复用 `TerminalCommandBuilder.Environment()`，其中包含 `DSH_PERMISSION_MODE=danger-full-access`；这是旧终端 / PTY 自检的既有行为，本 ADR 不扩大也不静默修改。若后续要收紧，必须同时评估 DSH 自身启动环境，另立 ADR / 切片。

### 8. SSH 交互 shell 为 P1

- 本期只做本地 PRoot 终端；SSH 交互 shell 单列 `PR-TERM-6`，需要独立安全评审。
- P1 复用 `RemoteSshConnector` / `HostKeyPin` / `SshIdentity`，使用 `ShellStream` 与公开的 `ChangeWindowSize`；**不得**关闭主机密钥校验、不得导出私钥、不得新增任意主机信任。
- 若 SSH.NET 无法给出远端 shell 退出码，UI 必须显示「已断开」而不是伪造 `exit 0`。
- P1 不影响本 ADR 的本地终端验收，也不改变三栏导航。

### 9. 上游固定、许可与登记

- 固定 `termux/termux-app` `v0.118.3`（`5b657c6adf4304e5198951ce815fe0205dcac29c`）；不允许浮动分支；升级单独 PR 并更新钉值与变更日志。
- **许可证是 Apache-2.0 例外**：`termux-app` 整体 GPLv3-only，但其 `LICENSE.md` 明确将 `terminal-emulator` / `terminal-view` 列为来自 Android Terminal Emulator 的 **Apache License 2.0**。移植文件头保留 AOSP / Termux 版权、上游路径、commit 与 Apache-2.0；App 整体仍为 GPL-3.0（Apache-2.0 与 GPLv3 兼容）。
- 登记：`docs/UPSTREAMS.md`、README 第三方清单、应用内「开源许可」`licenses_body`；`UpstreamPinnedValuesTests` 钉 commit 与关键常量。
- 不把上游源码树放进仓库（规则 7）；翻译文件是本仓库源码，测试不引用上游路径。

### 10. 安全

- **OSC 52**：建议默认允许（与 Termux 行为接近；实现前由安全审查确认是否改为默认关闭），单次 **≤64 KiB**、仅当 App 在前台、可在偏好关闭；非法 Base64 忽略。前台状态由 Android 注入，Application 不猜。
- **剪贴板**：只在用户主动粘贴时读取；粘贴不自动回车；复制只复制用户选择。
- **链接**：不自动打开 URL，不恢复 web-links；终端输出中的 URL 只是文本。
- **日志**：记录会话生命周期（pid、行列、退出码/信号），**不记录终端输出内容、命令或凭据**。
- **无新增权限 / 无新增服务 / 无业务 WebView**；`NoBusinessWebViewGateTests` 保持绿。
- **PTY 生命周期**：运行环境停止时先 `CloseAllAsync`，再停宿主；依赖既有 `--kill-on-exit` 与孤儿回收，不新增裸 kill。

### 11. 错误与可观测

UI 可见的稳定错误码：

| 码 | 触发 |
|---|---|
| `TERMINAL_NOT_INSTALLED` | 无 rootfs / PRoot 不可执行 |
| `TERMINAL_SPAWN_FAILED` | `dshm_pty_spawn` errno |
| `TERMINAL_WRITE_FAILED` | PTY 写失败 |
| `TERMINAL_EXITED` | 会话自然退出（附退出码 / 信号） |
| `TERMINAL_SESSION_LIMIT` | 超过 4 个会话 |
| `TERMINAL_RESIZE_FAILED` | ioctl 失败 |

不把原生 errno 直接当 UI 文案；Application 做映射并保留原始 errno 供日志。0 用例不算测试通过；失败不得显示为成功。

### 12. 验收

- **桌面**：`Core.Tests`（emulator 移植测试）、`Runtime.Tests`（Fake PTY）、`Application.Tests`（会话/背压/停止关闭），`dotnet build` 0 错误。
- **APK**：`./tooling/build-clean-release-apk.ps1`；Release 0 错误、警告不高于基线；零业务 WebView 门禁绿；`TerminalView` 的 ACW 在 DEX 中。
- **真机**（Honor PTP-AN10 / Android 17 / arm64）：未安装运行层提示、prompt / `tty` / `stty size`、旋转、`vim` / `htop` / `less`、`tmux`、`Ctrl+C/D`、中文 IME、emoji/CJK 宽度、选择/复制/粘贴、5000 行回滚、后台 60 s、运行环境停止无残留、100 MB 输出、深浅色/字号、零 WebView。
- **100 MB 方法**：终端内 `yes 0123456789ABCDEF | head -c 100000000`；记录 PSS、logcat GC/ANR、结束到提示符时间、期间可操作性。
- **证据**：设备/ROM/构建指纹、APK SHA-256、截图（规则 12）、logcat；未覆盖项明确写「未做」。
- **当前状态**：以上全部**待验证**；本 ADR 通过不代表实现或真机通过。

---

## 明确不做

1. 不恢复第四栏导航、不改 `MainActivity` 三栏与宽屏双栏。
2. 不恢复 xterm.js / 任何业务 WebView；不恢复 ADR-0025 的页面确认、1 MiB 流控窗口与链接确认。
3. 不恢复插件页（ADR-0028 的插件部分继续有效）。
4. 不做 SSH 交互 shell 的 P0 范围；不做 SFTP / 端口转发 / 任意主机信任。
5. 不移植 `JNI.java` / `termux.c` / `TerminalSession.java` / `ByteQueue.java` / `Logger.java`。
6. 不改 DSH 内核，不把终端输出解析成命令再拼 shell。
7. 不做搜索、web-links、会话重命名、图片协议、命令补全、AI 建议、会话落盘恢复。
8. 不新增原生代码、Gradle、JDK、前台服务或系统权限。

---

## 被否决的方案

| 方案 | 否决理由 |
|---|---|
| 维持 ADR-0028，不提供 App 内终端 | 与 2026-11-29 的需求决策冲突；用户需要 guest 内交互 shell，DSH 内的 Web 终端不能替代全部场景 |
| 恢复 xterm.js + WebView | 违反「零业务 WebView」；ADR-0028 删除的正是这条渲染链；CSP/资源拦截/回放/IME 维护成本高 |
| 用 Java/Kotlin 重新实现或保留 Gradle 模块 | 违反零 JDK/Gradle 与 C#-first；现有 `NativePty` 已可复用 |
| 嵌入 Termux APK / 调起外部终端 | 引入外部依赖与第二套权限/数据边界；无法保证 UI 一致与可验收 |
| 只保留 PTY 自检，不做 UI | 不满足交互使用；自检不能替代终端 |
| 把终端做成第四栏 | 改导航、宽屏双栏与保存态，回归面大；独立 Activity 改动最小 |
| 逐行直译并保留 3 线程 + `ByteQueue` + `MainThreadHandler` | Android `Handler`/线程模型与 .NET 异步不匹配；后台会话需要独立消费；会引入不必要的 JNI 与队列 |
| 后台 append + UI 直接读 `TerminalBuffer` | 会撕裂；必须锁或快照。本 ADR 选择「单写者 + 短锁 + 视口快照」 |
| 直接把终端设为 root 且暴露宿主文件 | 不新增宿主能力；只在既有 PRoot 绑定内以 root 运行，与 DSH 相同 |

---

## 后果与权衡

### 正面

- 终端回到 App，但**不再有业务 WebView**：原生 Canvas 渲染，符合 ADR-0028 的技术初衷与 ADR-0021 的 Material 3 方向。
- 复用现有 PTY / PRoot / 登录 shell，后端零新增原生代码；Core emulator 可在桌面 xUnit 中验证。
- 有界内存与短锁：100 MB 输出不会线性增长；切后台/离开页面不冻 shell。
- 上游测试可移植：17 个可移植 JUnit 测试类（18 个测试类去掉 `ByteQueueTest`；`TerminalTestCase` 是 harness）提供强行为基线，不依赖 JDK 双跑。
- 许可证清晰：Apache-2.0 例外可登记、可归属，不与 GPL-3.0 冲突。

### 负面 / 代价（如实标注）

1. **代码量**：新增约 7.5–8k 行主代码 + 约 3.7k 行测试（按上游 19 个 JUnit 文件估算），是长期维护面。
2. **APK 体积**：托管程序集体积增加（未测）；不新增 native。
3. **Android 特有维护**：IME、dead key、选择手柄、ActionMode、裁剪 keep、JNI 渲染分配都需要真机回归；中文输入法是最易回归项。
4. **行为变化**：`WcWidth` 从旧 xterm.js Unicode 11 变为 **Unicode 15**；CJK/emoji 宽度可能与旧页面不同。
5. **能力回退**：不恢复搜索、web-links、会话重命名；scrollback 固定 5000 行，超出丢弃；最多 4 个并发会话。
6. **root shell**：终端内是 guest root；虽然不新增宿主权限，但误操作会改 guest 环境，需要文档提示。
7. **真机成本**：Android 17 主验收之外，API 29–37 的 IME/剪贴板/ActionMode 差异至少再补一台设备；未测项必须如实标注。
8. **上游升级**：固定 v0.118.3 后，上游安全/行为修复需要单独 PR 与钉值更新。

### 兼容

- 不做数据迁移；旧 `terminal_font_size` / `terminal_key_bar` 偏好不读取（作为无害残留），新偏好用新键。
- 导航、journal、运行层格式、DSH 启动链路不变；终端是增量页面。
- ADR-0025 的 xterm.js 资产与流控代码保持删除状态，不回流。

### 安全

- 不新增宿主权限、服务、文件访问；OSC 52 有上限与前台限制；P1 SSH 不削弱主机密钥固定（规则 11）。
- 终端输入是字节流，不经过 `GuestCommandLine` 的 argv 构造；不引入命令注入面。

### 维护

- 上游固定 commit，升级单独 PR；移植文件头可追溯；新增行为由 Core 测试与真机矩阵锁定。

---

## 验证计划（落地后补证据，未做前一律标「待验证」）

1. **PR-TERM-0（决策）**：本 ADR、UPSTREAMS / 许可、钉值测试；无生产代码。
2. **PR-TERM-1 / 2（Core）**：移植 17 个可移植上游测试类（18 个测试类去掉 `ByteQueueTest`；`TerminalTestCase` 为 harness），加分块不变性与 UTF-8 偏移切分属性测试；桌面 100 MB 解析基准。
3. **PR-TERM-3（Runtime / Application）**：Fake PTY 的读/写/resize/退出/dispose；背压；停止关闭；错误码映射；PTY 自检回归 PASS。
4. **PR-TERM-4 / 5（Android）**：S1（Release + `TrimMode=full` XML 自定义 View）与 S2（`DrawTextRun(char[])` 吞吐）spike；Release APK 门禁；真机矩阵（任务清单 §7.3）与 100 MB 压测（§7.4）；证据落 `docs/native/ACCEPTANCE_TERMINAL.md`。
5. **PR-TERM-6（P1）**：SSH 交互 shell 单独安全评审与 OpenSSH e2e；未完成前不宣称 SSH 终端可用。

**当前**：本 ADR 只有决策，没有任何代码或真机证据；所有「通过」均为**待验证**。

---

## 未决

1. **OSC 52 默认值**：本 ADR 建议默认允许 + 64 KiB + 仅前台 + 偏好关闭；实现前由安全审查确认是否改为默认关闭。
2. **字号默认值**：建议 12sp、范围 8–24sp；以真机可读性与 dpi 验收后定稿。
3. **终端入口可见性**：本期放在「更多 → 功能 → 终端」对所有用户可见；是否需要在开发者选项中再加一个入口，待 UI 评审。
4. **SSH P1 的退出码**：SSH.NET `ShellStream` 是否能稳定取得远端退出码；不能则 UI 只显示「已断开」。
5. **上游升级节奏**：v0.118.3 之后的安全修复是否 cherry-pick，需在实现后按 UPSTREAMS 流程决定。

---

## 附：上游与许可

| 项 | 值 |
|---|---|
| 仓库 | `termux/termux-app` |
| Tag / commit | `v0.118.3` / `5b657c6adf4304e5198951ce815fe0205dcac29c`（2025-05-22） |
| 模块 | `terminal-emulator`（14 个 Java 文件）、`terminal-view`（4 个 Java 文件 + `textselection/` 3 个类） |
| 规模 | 10 个核心文件 6254 行；测试 19 个 JUnit 文件（约 137 KB） |
| 许可证 | `terminal-emulator` / `terminal-view`：**Apache License 2.0**（`termux-app` LICENSE.md 明确例外）；仓库其余部分 GPLv3-only |
| 归属 | Android Terminal Emulator（AOSP）与 Termux 贡献者；移植文件逐文件保留版权与来源 |
| 登记 | `docs/UPSTREAMS.md`、README、应用内「开源许可」；`UpstreamPinnedValuesTests` 钉 commit 与关键常量 |
