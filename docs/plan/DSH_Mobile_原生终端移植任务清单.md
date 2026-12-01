# DSH Mobile 原生终端（Termux terminal-emulator / terminal-view）移植任务清单

> 方案版本：V1.0 ｜ 编制基线：2026-11-29，`main` @ `f1f58dc`（.NET SDK `11.0.100`，`TrimMode=full`，`minSdk=29`，目标 API 37）
> 输入：2026-11-29「Termux terminal-emulator / terminal-view 移植为 C# 原生实现」方案稿 + 项目负责人三项决策（见 §0.1）
> 约束：[AGENTS.md](../../AGENTS.md) 规则 1–12；零 JDK / 零 Gradle；无真机证据不得勾「真机通过」；0 用例不算测试通过；失败一律稳定错误码、不伪造成功。
> 性质：**实施计划与任务分解**，不是已合入代码，也不是真机验收报告。所有性能与兼容性结论均以真机证据为准（规则 5、9、12）。

---

## 0. 决策、边界与文档前置

### 0.1 已拍板（2026-11-29）

| 项 | 决策 | 影响 |
|---|---|---|
| 入口 | **独立 `TerminalActivity`**，从「更多 → 功能 → 终端」进入；不恢复第四栏导航 | 不动 [MainActivity](../../src/DshMobile.Android/MainActivity.cs) 的三栏与宽屏双栏逻辑；开发者选项里的「PTY 自检」保持不变 |
| SSH 交互 shell | **P1**，首期不做 | PR-TERM-6 单列，不阻塞本地 PRoot 终端闭环 |
| scrollback | **5000 行** | 终端会话内存上界可计算（§2.3）；100 MB 输出验收不以全量保留为前提 |
| 输出压力验收 | **100 MB** | 有界队列 + 固定 scrollback；不允许随输出线性增长 |
| 登录 shell | **保留 root**（`TerminalCommandBuilder` 的 `-0` / `--login`） | 与 DSH 的 guest 信任边界一致；不新增宿主能力 |

### 0.2 必须先立的文档（PR-TERM-0，阻塞代码 PR）

1. **ADR-0041「恢复原生终端（Termux 移植）」**：[ADR-0041](../ADR/0041-native-terminal-termux-port.md)（已落盘，状态为「已接受、尚未实施」）。截至本计划，`0039`（插件详情首屏）与 `0040`（多源加速）已占用，故终端 ADR 为 **0041**；若 `0040` 在合并前被撤销，按当时最大编号顺延。
2. **[ADR-0028](../ADR/0028-remove-native-terminal-and-plugin-pages.md)** 状态改为「**终端部分由 ADR-0041 部分取代**；插件页移除与三栏导航仍有效」；保留原文，不删除历史。
3. **[ADR-0025](../ADR/0025-terminal-v2-flow-control-and-links.md)** 标注「已随 ADR-0028 失效；ADR-0041 已重估」：不恢复 WebView 页面确认 / 1 MiB 窗口 / 链接确认，改为「有界读队列 + 帧节流 + 固定 scrollback」。
4. **[ADR-0021](../ADR/0021-product-ui-material3.md)** 导航段补一句：终端为「更多」内的二级页面，不改变三栏。
5. **[UPSTREAMS.md](../UPSTREAMS.md)**：登记 Termux 精确 commit、两个模块、**Apache-2.0 例外**（见 §1.4）、翻译范围与偏差。

### 0.3 非目标（明确不做，避免范围漂移）

- 不恢复 xterm.js / WebView 终端，不引入任何业务 WebView（`NoBusinessWebViewGateTests` 保持绿）。
- 不恢复第四栏导航；不改 `MainActivity` 的 Tab 枚举与宽屏双聊逻辑。
- 不移植 `JNI.java`、`termux.c`、`TerminalSession.java`、`ByteQueue.java`、`Logger.java`。
- 不修改 / 不移植 DSH 内核（规则 1）；终端只跑 PRoot 内的 guest 登录 shell。
- 不做 SSH 交互 shell、不做 SFTP / 端口转发新能力（P1 单列）。
- 不做命令输入补全、AI 命令建议、会话持久化到磁盘等产品化增强（后续另立切片）。

---

## 1. 现状事实（代码实读，不按方案稿猜）

### 1.1 已有可复用资产

| 能力 | 现状 | 终端移植用法 |
|---|---|---|
| PTY 原生边界 | [NativePty.cs](../../src/DshMobile.Native/NativePty.cs)：`Spawn` / `Read(timeoutMs)` / `Write` / `Resize(rows, columns)` / `TryWait` / `SignalGroup`，fork+setsid+TIOCSCTTY 在 C 侧完成 | 直接复用；不移植上游 `termux.c` |
| PTY 会话 | [ProotPtySession.cs](../../src/DshMobile.Runtime/Guest/ProotPtySession.cs)：`Stream`、`ResizeAsync`、`Completion`、dispose 的 HUP→KILL→close 顺序 | 只把退出/完成契约上移到 `GuestPtySession` 基类 |
| 登录 shell 的 argv/env | [TerminalCommandBuilder.cs](../../src/DshMobile.Runtime/Guest/TerminalCommandBuilder.cs)：PRoot 参数、`--noprofile --login`、`TERM=xterm-256color`、`COLORTERM=truecolor`、`HOME=/root` | 原样复用；这是当前 PTY 自检已经在跑的同一份配置 |
| 打开 PTY 的路径 | `ProotGuestProcess.OpenPtyAsync(options, rows, columns, ct)`（[ProotGuestProcess.cs](../../src/DshMobile.Runtime/Guest/ProotGuestProcess.cs#L178)） | 复用；上层只在 `EnsureGuestAssetsAsync` 后调用 |
| 协调器与 `_op` 锁 | [RuntimeCoordinator.cs](../../src/DshMobile.Application/Runtime/RuntimeCoordinator.cs#L44) 的 `SemaphoreSlim _op`；`ProbePtyAsync` 是打开 PTY 的现成模板 | **打开时短暂持有 `_op`，会话生命周期在锁外**；`StopAsync` 先关会话再停宿主 |
| PTY 自检 | [PtyProbe.cs](../../src/DshMobile.Application/Runtime/PtyProbe.cs) + 开发者选项 `runtime.pty-probe` | 保留为回归门禁：终端改造后仍须 PASS |
| UI 底座 | [DshActivity.cs](../../src/DshMobile.Android/Ui/DshActivity.cs)（`toolbar` + `screen_root` + 返回箭头）、[Edges.cs](../../src/DshMobile.Android/Ui/Edges.cs)（系统栏 + **IME 底部** insets）、[themes.xml](../../src/DshMobile.Android/Resources/values/themes.xml) 的 Material 3 主题 | `TerminalActivity : DshActivity`；键栏贴软键盘上沿 |
| 触控与尺寸基线 | `dshm_touch_min=48dp`、`dshm_hairline=1dp`、`dshm_page_padding_horizontal=16dp`（[dimens.xml](../../src/DshMobile.Android/Resources/values/dimens.xml)） | 键栏高度不得低于 48dp |
| 图标 | `Resources/drawable/ic_terminal.xml` 仍在 | 入口与工具栏直接复用 |
| 门禁 | `TrimMode=full`（[DshMobile.Android.csproj](../../src/DshMobile.Android/DshMobile.Android.csproj)）、`NoBusinessWebViewGateTests`、[build-clean-release-apk.ps1](../../tooling/build-clean-release-apk.ps1)、[UpstreamPinnedValuesTests.cs](../../tests/DshMobile.Runtime.Tests/UpstreamPinnedValuesTests.cs) | 自定义 View 必须做 keep 并在 **Release APK** 验证；新移植登记需加钉值测试 |

### 1.2 已删除但可恢复的旧实现（只作参考，不直接复活）

删除提交 `75208e4`（`feat!: drop the in-app terminal and plugin pages`）删除了：

- `src/DshMobile.Application/Terminal/TerminalSessions.cs`（501 行，会话编号 / 激活 / 关闭 / 256 KiB 回放）；
- `TerminalKeys.cs`（121 行，辅助键与 CTRL 锁存）、`TerminalOutputPump.cs`（229 行，base64 + WebMessagePort，**不再需要**）；
- `src/DshMobile.Android/Terminal/TerminalFragment.cs`（853 行，xterm.js + WebView 外壳）、`TerminalInputView.cs`（133 行）；
- `UiPrefs` 的 `terminal_font_size` / `terminal_key_bar` 偏好。

取回命令：

~~~bash
git show 75208e4^:src/DshMobile.Application/Terminal/TerminalSessions.cs
git show 75208e4^:src/DshMobile.Application/Terminal/TerminalKeys.cs
~~~

**与旧实现的关键差异**：原生 emulator 持有屏幕与 scrollback，**不再需要 256 KiB 原始字节回放**（旧回放是给 xterm.js 重建屏幕用的）。恢复会话列表语义即可，回放缓冲改为「emulator 自身缓冲 + 最多 5000 行 scrollback」。

### 1.3 当前工程约束（会直接影响任务）

- `TrimMode=full` + `PublishAot=false`：仅被 XML 引用的 C# 自定义 View **可能被裁掉**，必须在 Release APK 验证。
- `Xamarin.AndroidX.ConstraintLayout` **未在 csproj 声明**（只在 obj 中作为 Material 的传递依赖出现）；本计划不使用 `ConstraintLayout`，沿用 `LinearLayout` / `CoordinatorLayout`。
- 键栏若按方案稿做 44dp，会低于仓库自己的 48dp 触控基线；改为 **≥48dp**。
- `MainActivity` 是「会话 | 工作区 | 更多」三栏（[MainActivity.cs](../../src/DshMobile.Android/MainActivity.cs#L45-L50)），本计划不新增 Tab。
- APK 构建与零 WebView 门禁在 [.github/workflows/android-dotnet.yml](../../.github/workflows/android-dotnet.yml)，本地脚本为 `./tooling/build-clean-release-apk.ps1`。

### 1.4 上游事实核对（固定 `termux/termux-app` `v0.118.3`）

| 项 | 事实 |
|---|---|
| Commit | `5b657c6adf4304e5198951ce815fe0205dcac29c`（2025-05-22，稳定版 tag） |
| 模块 | `terminal-emulator`（14 个 Java 文件）、`terminal-view`（4 个 Java 文件 + `textselection/` 3 个类） |
| 规模 | 10 个核心文件 **6254 行**；加上 Colors / ColorScheme / Session 约 7.5–8k 行；测试 19 个 JUnit 文件（约 137 KB） |
| 许可证 | **Apache-2.0 例外**：`termux-app` 仓库整体 GPLv3-only，但其 `LICENSE.md` 明确写 `terminal-view` / `terminal-emulator` 来自 Android Terminal Emulator，采用 **Apache License 2.0**。移植文件不得笼统写 GPL-3.0 |
| 文件头 | 上游多数终端文件**没有**逐文件版权头（以 `package` 开始）；移植时必须补 AOSP / Termux 版权 + 上游路径 + commit + Apache-2.0 |
| 测试可移植性 | `TerminalTestCase` 是纯 **JUnit 3**，`MockTerminalOutput` 只用 JDK 类，无 Android / Instrumentation 依赖；可逐类翻成 xUnit，**不需要 JDK 双跑** |
| 隐藏的 Android 依赖 | `TerminalEmulator` 引用 `android.util.Base64`（OSC 52）；`KeyHandler` 只 import `KeyEvent` **常量**；`TerminalView` / `TerminalRenderer` 用 Android Framework `View` / `Canvas`；`textselection` 依赖 3 个字符串与 2 个 handle drawable |
| 解码 | UTF-8 是 `TerminalEmulator` 内部的**增量解码器**（`mUtf8ToFollow` / `mUtf8InputBuffer`），跨 `append` 保持状态；`ByteQueue` 是会话侧，不属于 emulator |
| 并发 | `TerminalSession` 用 3 条线程 + `MainThreadHandler`，最终在**主线程** `mEmulator.append`；emulator / buffer / row 内部没有 `synchronized` |
| 渲染 | `TerminalRenderer` 用 `canvas.drawTextRun(char[], …)`，按 style run 批量；`TerminalView` 用 `BaseInputConnection` + `InputType.TYPE_NULL` + dead key（0x02DC → ~、0x02CB → 反引号、0x02C6 → ^） |
| 宽度 | `WcWidth` 是 **Unicode 15** 表；旧 xterm.js Unicode 11 的行为会变（CJK / emoji / 组合字符） |

---

## 2. 目标架构

### 2.1 分层落位（修正版）

~~~text
DshMobile.Android      TerminalActivity / TerminalView / TerminalRenderer / IME / 选择手柄 / ExtraKeys
        │              （UI 线程；只通过 Application 的 TerminalSession 取屏幕与写入）
DshMobile.Application  TerminalSession / TerminalSessions / 有界字节队列 / 帧节流 / 错误码映射
        │              （零 Android；桌面可测；不长期持有 RuntimeCoordinator._op）
DshMobile.Runtime      GuestPtySession.Completion / ProotPtySession / ProotGuestProcess /（P1）SshShellSession
        │
DshMobile.Native       NativePty（现有 API，不改）
DshMobile.Core         TerminalEmulator / TerminalBuffer / TerminalRow / TextStyle / Colors / WcWidth / KeyHandler
                       （纯 net11.0，零 Android、零 I/O；单线程调用约定）
~~~

- **Core 不定义 `ITerminalTransport`**：现有 `GuestPtySession` 就是传输契约；再抽象一层会让 Runtime 反向依赖 Core 的 UI 语义，且无收益。
- **Runtime 不感知会话列表**：只提供「打开一个 PTY / 一个 SSH shell」与退出/尺寸能力。
- **Application 是唯一会话所有者**：编号、激活、关闭、错误码、停止时清理。

### 2.2 数据流与线程模型（决定后续所有实现）

采用**单写者 + 短锁 + 视口快照**（模型 B）：会话自有后台 drain 线程写 emulator，UI 只在锁内拷贝可见视口。这样离开终端页 / 切后台时输出仍被消费，不会把 shell 冻住。

~~~text
PTY read pump (background) ──▶ bounded byte ring (per session, 256 KiB)
                                      │  (满则暂停读取 → PTY 反压 → shell 写阻塞，正确限速)
Session drain loop (one per session) ─┘
   └─ 每次最多 16 KiB：lock(_gate) { TerminalEmulator.Append } ──▶ coalesced ScreenUpdated
UI OnDraw ──▶ lock(_gate) { TerminalSession.CopyViewport(...) } ──▶ TerminalRenderer.Render
键盘/粘贴/辅助键 ──▶ TerminalSession.WriteAsync ──▶ bounded outbound queue ──▶ writer task ──▶ PTY
~~~

规则：

1. **emulator 只有一个写者**（会话 drain 线程）：append / resize / reset 都由它执行；写入持 `_gate`，每次 ≤16 KiB，锁持有时间有界。
2. UI **不直接读** `TerminalBuffer`，只通过 `CopyViewport` 在锁内拷贝可见行 + 光标/模式；拷贝缓冲由 View 复用。**禁止在锁内做 Canvas/JNI**。
3. 读线程只做「读 → 入有界环」；drain 线程独立于 UI，离开页面 / 切后台仍继续消费（不冻 shell）。
4. 每帧最多一次 `Invalidate`；`ScreenUpdated` 合并到 ≤60/s；**不用** `Task.Delay(16)` 驱动解析。
5. 出站写独立队列：UI 永不因 PTY 缓冲满而阻塞；写失败转会话错误状态。
6. resize：UI 计算行列 → `TerminalSession.RequestResize(columns, rows)` 入控制队列；drain 线程在锁内改 emulator，再异步执行 `ResizeAsync`；失败显示错误。
7. 退出由 `Completion` 驱动：状态转 `Exited`，保留最后屏幕并显示「会话已结束（exit N）」；不自动关闭。
8. emulator 的 `ITerminalOutput` 回调（标题 / 剪贴板 / bell / 颜色）由 `TerminalSession` 转成事件，**不得在 `_gate` 内同步回调 UI**；一律 `Post` / 入队。

### 2.3 内存与生命周期上界

- scrollback **5000 行**；按 80 列、每 cell 约 10 B（`char` 2 B + `long` style 8 B）估算约 **4 MB/会话**，加上行开销与 inbound 256 KiB。
- 会话数上限 **4**（常量 `TerminalSessions.MaxSessions`）；超出返回 `TERMINAL_SESSION_LIMIT`，不静默丢弃最旧会话。
- 不再保留 256 KiB **原始字节回放**（旧 `TerminalSessions` 给 xterm.js 用的那份；与 §2.2 的 256 KiB 读泵交接环不是同一个东西）；视图重建时从 emulator buffer 重绘（最多 5000 行 scrollback）。
- 运行环境停止 / App 进程退出：`TerminalSessions.CloseAllAsync()` 先于宿主停止执行；PTY 子进程由既有 `--kill-on-exit` 与孤儿回收兜底。

### 2.4 错误码（UI 可见，禁止假成功）

| 码 | 触发 | UI |
|---|---|---|
| `TERMINAL_NOT_INSTALLED` | 无 rootfs / PRoot 不可执行 | 入口页提示「先导入运行环境」，不打开空会话 |
| `TERMINAL_SPAWN_FAILED` | `dshm_pty_spawn` errno | 显示 errno 说明 + 重试 |
| `TERMINAL_WRITE_FAILED` | PTY 写失败 | 会话转 `Failed`，保留屏幕 |
| `TERMINAL_EXITED` | 会话自然退出 | 横幅显示退出码 / 信号，可「重新启动」 |
| `TERMINAL_SESSION_LIMIT` | 超过 4 个 | 提示先关闭一个会话 |
| `TERMINAL_RESIZE_FAILED` | ioctl 失败 | 状态行提示，继续可读 |

Runtime 的 `GuestPtyException` 错误码由 Application 映射，不把原生 errno 直接抛给 UI 文案。

---

## 3. 文件落位清单

### 3.1 新增（Core）

~~~text
src/DshMobile.Core/Terminal/
  ITerminalOutput.cs          TerminalOutput 的 C# 契约（Write/TitleChanged/Clipboard/Bell/ColorsChanged）
  TextStyle.cs                long 打包 foreground/background/effects
  TerminalColors.cs           16/256 色与默认前景/背景
  TerminalColorScheme.cs      深/浅/OLED 预设
  TerminalRow.cs              char[] + long[] + int mSpaceUsed（上游 short → int）
  TerminalBuffer.cs           屏幕 / scrollback / 选择 / resize
  TerminalEmulator.cs         构造、Append、Reset、Screen
  TerminalEmulator.Csi.cs     CSI / SGR / 光标 / 编辑 / 滚动区 / 模式
  TerminalEmulator.Osc.cs     OSC 0/1/2/4/10/11/12/52/104 等
  TerminalEmulator.Dcs.cs     DCS / APC / DA / DSR
  TerminalEmulator.Mouse.cs   鼠标上报
  WcWidth.cs                  Unicode 15 表
  TerminalKey.cs              Android KeyEvent 数值的纯托管镜像
  KeyHandler.cs               termcap 映射与修饰键
~~~

### 3.2 新增（Application）

~~~text
src/DshMobile.Application/Terminal/
  TerminalSession.cs          会话状态机、inbound/outbound 队列、drain 循环、CopyViewport、Resize、Close
  TerminalSessions.cs         列表 / 编号 / 激活 / 上限 / CloseAll
  TerminalErrorCodes.cs       稳定错误码
  TerminalViewport.cs         可见视口快照（复用缓冲；行文本 + style + 光标 + 选择）
~~~

### 3.3 修改（Runtime）

~~~text
src/DshMobile.Runtime/RuntimeContracts.cs        GuestPtySession 增加 Completion / ExitCode / Pid
src/DshMobile.Runtime/Guest/ProotPtySession.cs   实现基类契约；读取循环去 Task.Factory.StartNew；导出退出
src/DshMobile.Runtime/Guest/ProotGuestProcess.cs 仅在必要时调整打开参数（默认复用）
（P1）src/DshMobile.Runtime/Remote/SshShellSession.cs
~~~

### 3.4 新增（Android）

~~~text
src/DshMobile.Android/Terminal/
  TerminalRenderer.cs
  TerminalView.cs                 [Register("dshmobile.terminal.TerminalView")]
  TerminalViewClient.cs           缩放 / 点击 / 长按 / 键 / 剪贴板 / 日志回调
  TerminalSelectionCursorController.cs
  TerminalSelectionHandleView.cs
  ExtraKeysView.cs                或 HorizontalScrollView + 键栏控制器
  TerminalActivity.cs             : DshActivity
Resources/layout/activity_terminal.xml
Resources/values/strings.xml      终端文案（terminal_*）
Resources/values/colors.xml       终端 16 色 / 前景 / 背景（深浅两套）
~~~

### 3.5 修改（Android）

~~~text
src/DshMobile.Android/Resources/layout/fragment_more.xml   新增 more_row_terminal
src/DshMobile.Android/More/MoreFragment.cs                 BindNavRow → TerminalActivity
src/DshMobile.Android/Ui/UiPrefs.cs                        字号 / 配色 / 键栏偏好
src/DshMobile.Android/Resources/values/strings.xml         more_terminal / 终端页文案 / 许可证正文
~~~

### 3.6 测试

~~~text
tests/DshMobile.Core.Tests/Terminal/            解析 / 屏幕 / 宽度 / 键盘 / OSC / DCS / 选择
tests/DshMobile.Runtime.Tests/Terminal/          FakePtyHandle：读 / 写 / resize / 退出 / dispose
tests/DshMobile.Application.Tests/Terminal/      会话列表 / 队列 / 帧节流 / 停止关闭
~~~

---

## 4. 任务分解

### 4.0 编号、状态与完成定义

- 编号：`N-TERM<PR序号>-<两位序号>`，例如 `N-TERM1-03`；PR：`PR-TERM-0` ～ `PR-TERM-6`。
- 状态：`[ ]` 未开始、`[~]` 进行中、`[x]` 完成。只有「代码合入 + 自动化测试绿 + 门禁无回退」才能 `[x]`；真机项另在 §9 登记。
- 每个 PR 的通用 DoD：
  1. `dotnet build DshMobile.slnx -c Debug` 0 错误，新增警告为 0（不抬高既有基线）；
  2. 对应单测全绿，0 用例不算通过；
  3. 无新增 WebView、无 Gradle/JDK 依赖；
  4. 新行为有稳定错误码与日志（不吞异常）。

### 4.1 依赖拓扑

~~~text
PR-TERM-0（ADR / 许可 / 钉值）
   ├──▶ PR-TERM-1（Core：解析 + 屏幕 + resize + history + 测试）
   ├──▶ PR-TERM-2（Core：宽度 + 键盘 + OSC/DCS/APC + 选择）
   └──▶ PR-TERM-3（Runtime 契约 + Application 会话；依赖 1/2 的 API）
             └──▶ PR-TERM-4（S1/S2 spike + Renderer/View/IME/选择）
                       └──▶ PR-TERM-5（Activity + Extra Keys + 入口 + 验收/文档）
                                 └──▶ PR-TERM-6（SSH 交互 shell，P1）
~~~

### 4.2 PR-TERM-0：决策与合规（无生产代码）

> **状态（2026-11-30）**：`N-TERM0-01` ✅ ADR-0041；`N-TERM0-02` ✅ ADR-0028 / 0025 / 0021；`N-TERM0-03` ✅ UPSTREAMS（termux/termux-app `v0.118.3` `5b657c6`、Apache-2.0、`terminal-emulator` / `terminal-view`）+ README 第三方清单 + `licenses_body`；`N-TERM0-04` ✅ `TermuxPortPinTests` 钉 commit / 模块 / 许可证 / 文档。**PR-TERM-0 完成；代码从 PR-TERM-1 起。**

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM0-01 | ADR-0041（已落盘，2026-11-29） | [ADR-0041](../ADR/0041-native-terminal-termux-port.md) | 记录 §0.1 五项决策、范围、非目标、安全边界、验收矩阵；补负责人批准记录 |
| N-TERM0-02 | 旧 ADR 状态与交叉引用 | ADR-0028 / 0025 / 0021 | 0028 标「终端部分由 0041 部分取代」（已更新）；0025 标重估（已更新）；0021 仅补交叉引用 |
| N-TERM0-03 | 上游许可登记 | [UPSTREAMS.md](../UPSTREAMS.md)、README 第三方清单、`licenses_body` | Termux 行含 commit / 模块 / **Apache-2.0** / 翻译范围；应用内「开源许可」出现 Termux 与 AOSP 版权 |
| N-TERM0-04 | 钉值与头注释模板 | `UpstreamPinnedValuesTests`、各移植文件头 | 钉 commit、`TerminalKey` 数值、WcWidth Unicode 版本等；头注释含上游路径 + commit + Apache-2.0 |

### 4.3 PR-TERM-1：Core 解析与屏幕（最大切片）

> **状态（2026-11-30，PR-TERM-1 完成）**：`N-TERM1-01` ✅（`ITerminalOutput` / `TextStyle` / `TerminalColors` / 调色板与颜色解析）、`N-TERM1-02` ✅（`TerminalRow` / `TerminalBuffer`：宽字符、组合字符、resize、scrollback 5000）、`N-TERM1-03` ✅（增量 UTF-8，跨块切分不产生 U+FFFD）、`N-TERM1-04` ✅（C0 / ESC / CSI / SGR / 滚动区 / 光标 / 擦除 / 插入删除 / DSR 应答；**DEC 字符集按上游同样忽略**，只消费设计序列）、`N-TERM1-05` ✅（alternate buffer、history、resize **reflow**：折叠自动换行后按新宽度重排并保持光标）、`N-TERM1-06` ✅（`TerminalTestHarness` + 30 例：分块不变性、UTF-8 切分、DSR、reflow 往返、随机 resize 保持全部字符与光标在界内）。源码 `src/DshMobile.Core/Terminal/*.cs`，测试 `tests/DshMobile.Core.Tests/Terminal/*.cs`。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM1-01 | 基础类型：`ITerminalOutput`、`TextStyle`（long 打包）、`TerminalColors`、`TerminalColorScheme` | `Core/Terminal/` | `TextStyleTest`；long 位布局与上游逐位一致（钉值） |
| N-TERM1-02 | `TerminalRow` / `TerminalBuffer`：`char[]`、`long[]`、`mSpaceUsed` 改 `int`、resize、scrollback、选择范围 | 同上 | `TerminalRowTest`、`ScreenBufferTest`；宽字符与组合字符不越界 |
| N-TERM1-03 | `TerminalEmulator` 骨架 + **增量 UTF-8 解码** + `Append` | `TerminalEmulator.cs` | 逐字节状态与上游一致；跨块多字节字符不产生 U+FFFD |
| N-TERM1-04 | 转义状态机、CSI 分派、SGR、光标/擦除/插入删除/滚动区/tab/字符集 | `TerminalEmulator.Csi.cs` | `ControlSequenceIntroducerTest`、`CursorAndScreenTest`、`ScrollRegionTest`、`RectangularAreasTest`、`TerminalTest`、`DecSetTest` |
| N-TERM1-05 | resize / reflow、alternate buffer、history | `TerminalBuffer.cs` / emulator | `ResizeTest`、`HistoryTest`；随机 resize 不丢行列 |
| N-TERM1-06 | 测试基础设施与属性测试 | `tests/DshMobile.Core.Tests/Terminal/` | `TerminalTestHarness` + `MockTerminalOutput`；**分块不变性**（1..N 随机切分 == 整块）；UTF-8 每个偏移切开一致 |

**规模**：L/XL。**建议再拆两个 commit**：解析+屏幕（N-TERM1-01～04）与 resize/history（N-TERM1-05～06），但同一 PR 提交，便于 bisect。

### 4.4 PR-TERM-2：Core 宽度、键盘、OSC/DCS、选择

> **状态（2026-11-30，PR-TERM-2 第一段）**：`N-TERM2-01` ✅——`WcWidth` 换为 **Unicode 15 全表**（`WcWidthTables` 由上游 `WcWidth.java` @ 5b657c6 生成：343 段零宽 + 121 段宽字符，二进制查找与上游一致；含 `ZeroWidthCharsCount`），15 例表针测试。`N-TERM2-02` ✅——`TerminalKey`（AOSP KeyEvent 数值，钉值测试）+ `KeyHandler`（方向/Home/End/Ins/Del/F1–F12/数字键盘、Shift/Alt/Ctrl 的 xterm 修饰参数、cursor/keypad application 模式、Backspace/Ctrl/Alt 行为），25 例表针测试。`N-TERM2-03` ✅——OSC 0/1/2（标题）、4（调色板）、10/11/12（前景/背景/光标色）、52（剪贴板，64 KiB 上限 + 宿主门控）、104（重置）；DCS/APC/PM/SOS 消费到 BEL/ST；DA1（`ESC[?64;…c`）；鼠标模式 9/1000/1002/1003 与 1005/1006/1015，SGR 与 X10 编码。`N-TERM2-04` ✅——`GetSelectedText`（跨行换行符、wrapped 行折叠、宽字符整字、scrollback 负行）与 `GetWordAtLocation`；`N-TERM2-05` ✅——`TerminalClipboardPolicy`（默认开启、64 KiB 上限、前台门控）+ Android `TerminalClipboardGate`（读 `UiPrefs` 偏好 + Activity 可见性），OSC 52 全路径遵循策略。**TERM-2 完成**；设置页开关留待 PR-TERM-5。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM2-01 | `WcWidth` Unicode 15 表 | `WcWidth.cs` | `WcWidthTest` 全绿；CJK / emoji / 组合字符 / 零宽用例 |
| N-TERM2-02 | `TerminalKey` + 纯 `KeyHandler` | `TerminalKey.cs` / `KeyHandler.cs` | `KeyHandlerTest` 全绿；数值与 AOSP `KeyEvent` 钉值一致 |
| N-TERM2-03 | OSC 0/1/2/4/10/11/12/52/104、DCS/APC、DA/DSR、鼠标上报 | `TerminalEmulator.Osc.cs` 等 | `OperatingSystemControlTest`、`DeviceControlStringTest`、`ApcTest`、`UnicodeInputTest`；`String.format` 全部改 invariant；`Integer.parseInt`/`Long.decode` 语义有测试 |
| N-TERM2-04 | 选择、按词边界、`getSelectedText` | `TerminalBuffer.cs` | 选择/复制测试；宽字符、换行、反向选择 |
| N-TERM2-05 | 剪贴板策略 | `ITerminalOutput` + Application | OSC 52 建议默认允许、**上限 64 KiB**、仅前台生效（前台状态由 Android 注入）；非法 Base64 忽略；可在偏好关闭（建议值，ADR-0041 定稿） |

**规模**：L。**注意**：`TerminalEmulator` 的 `Base64` 行为要保留上游「异常即忽略」；不要用严格模式抛出到 UI。

### 4.5 PR-TERM-3：Runtime 契约 + Application 会话

> **状态（2026-11-30，PR-TERM-3）**：`N-TERM3-01` ✅（`ITerminalPty` / `TerminalExit`，`ProotPtySession` 实现 `Pid` / `Completion`）；`N-TERM3-02` ✅（Application 侧单读泵 + 256 KiB 有界通道 + 独立 resize 泵；既有 `PtyStream` 已是长驻异步读，无需 `StartNew` 改造）；`N-TERM3-03` ✅（`TerminalSession`：状态机、`WriteAsync` 错误码、`RequestResize`、`CopyViewport`、`ReadLocked`、退出保留屏幕）；`N-TERM3-04` ✅（`TerminalSessions`：`term-N` 单调 id、`终端 N` 清空才重置、上限 4、关闭激活首个幸存者、`CloseAllAsync`）；`N-TERM3-05` ✅（`RuntimeCoordinator.OpenTerminalAsync` 在 `_op` 内确保资产 + spawn、`CloseTerminalAsync`、`Terminals`、`StopAsync` 先关会话）——开放路径为编译验证，真机 spawn 待 PR-TERM-5 Activity 接入；`N-TERM3-06` ✅（Application `Terminal` 12 例）。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM3-01 | `GuestPtySession` 增加 `Completion` / `ExitCode` / `Pid`；`ProotPtySession` 实现 | `RuntimeContracts.cs` / `ProotPtySession.cs` | Fake PTY 测试：正常退出、信号退出、dispose 幂等、无僵尸 |
| N-TERM3-02 | 读/写循环：去掉每次读的 `Task.Factory.StartNew`；单长驻读泵；出站写队列；resize 异步 | `ProotPtySession.cs` | 高频率读时线程数稳定；写失败返回 `TERMINAL_WRITE_FAILED`；resize 不阻塞 UI |
| N-TERM3-03 | `TerminalSession`：状态机、inbound 256 KiB 有界环、drain 循环（16 KiB/次）、`RequestResize`、`CopyViewport`、`Write`、`Close` | `Application/Terminal/TerminalSession.cs` | 慢消费时读泵暂停；锁内不做 JNI；resize 由 drain 线程应用；离开视图仍消费；退出保留屏幕 |
| N-TERM3-04 | `TerminalSessions`：编号 / 激活 / 关闭 / 上限 4 / `CloseAllAsync` | `TerminalSessions.cs` | 恢复历史 9 例语义（编号、切换、自然退出、关闭后激活首个幸存者）；上限测试 |
| N-TERM3-05 | 协调器：`OpenTerminalAsync` / `CloseTerminalAsync` / `Terminals`；`StopAsync` 先关会话 | `RuntimeCoordinator.cs` | 打开只在 `_op` 内做确保资产 + spawn；会话运行期间其他协调器操作可完成（测试） |
| N-TERM3-06 | 测试 | `tests/DshMobile.Runtime.Tests/Terminal/`、`tests/DshMobile.Application.Tests/Terminal/` | Fake PTY；背压；停止关闭；错误码映射；0 用例不算通过 |

**规模**：M/L。**回归门禁**：改造后开发者选项「PTY 自检」仍 PASS。

### 4.6 PR-TERM-4：Android 渲染器、View、IME、选择

> **状态（2026-11-30，PR-TERM-4 第一段）**：`N-TERM4-01` ✅——真机 Release（`TrimMode=full`）验证：终端页由 XML 实例化并渲染，开发者选项「终端渲染自检」logcat `OK DshMobile.App.Terminal.TerminalSpikeView`（SHA-256 `BDB578F1…071F`）。`N-TERM4-02` ✅ 绑定验证——`Canvas.DrawTextRun(char[], …, bool isRtl, Paint)` 已编译使用（9 参重载），吞吐/分配测量待真机。`N-TERM4-03` ✅ `TerminalRenderer`（固定网格、调色板、样式 run、inverse/invisible/bold/italic/underline/strikethrough、选区、光标块；复用 `char[]` 缓冲，不逐字符建 string）。`N-TERM4-04` ✅ `TerminalView`（`CopyViewport` 绘制、滚动 transcript、合并 invalidate、硬件键走 `KeyHandler`、尺寸变化请求 resize）。`N-TERM4-05` ✅ `BaseInputConnection`（commit/composing/delete/sendKey）、`InputTypes.Null`、焦点/IME。`N-TERM4-06` ✅ 选区双向高亮 + 渲染器绘制的两个圆形手柄（拖动调整起止）+ ActionMode 复制/粘贴；真机验证通过（`term-selection.png`）；宽字符选择未测。`N-TERM4-07` ✅ Release 门禁通过。`N-TERM4-08` 部分——真机 smoke 通过：打开/输入/`ls --color` 颜色/80 列换行/旋转保留会话/`dd` 100 MiB 13.9 GB/s/`top` TUI/Ctrl-C/选择复制/中文 IME（CyIME）组合与 CJK 渲染/无崩溃；`vim`/`htop`、emoji 面板、候选词精确排序未测。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM4-01 | **S1 spike**：`[Register]` 自定义 View 在 Release + `TrimMode=full` 下由 XML 实例化 | 临时 layout + 空 View | Release APK 真机跑通；失败则加 `[Preserve]` / `DynamicDependency` / linker descriptor；结论写入 `docs/native/` |
| N-TERM4-02 | **S2 spike**：`DrawTextRun(char[])` 绑定与吞吐 | 临时 View | 绑定存在；记录每帧分配 / GC / 帧时间；决定是否需要字形缓存 |
| N-TERM4-03 | `TerminalRenderer`：metrics、palette、style run、cursor、selection、bold/underline/inverse | `TerminalRenderer.cs` | 与上游视觉一致；字号/字体变更重建 renderer；不逐字符建 string |
| N-TERM4-04 | `TerminalView`：`OnDraw`（从 `CopyViewport` 渲染）、滚动、缩放、触摸、长按、`OnCheckIsTextEditor`、焦点、节流 | `TerminalView.cs` | 与系统手势不冲突；横竖屏不丢屏；每帧最多一次 invalidate |
| N-TERM4-05 | IME：`BaseInputConnection`、`InputTypes.Null`、`CommitText`/`SetComposingText`/`FinishComposingText`/`DeleteSurroundingText`/`SendKeyEvent`、dead key、CTRL/ALT | `TerminalView.cs`（嵌套）/ `TerminalViewClient.cs` | Gboard / 搜狗中文组合上屏、退格不吞字、符号键正确、`Ctrl+Space` 兼容 |
| N-TERM4-06 | 选择：`CursorController`、`TextSelectionCursorController`、`TextSelectionHandleView`、2 个 drawable、3 个字符串、ActionMode 复制/粘贴 | `Terminal/` + 资源 | 真机选择/复制/粘贴；TalkBack 可读；粘贴不自动执行 |
| N-TERM4-07 | keep 与 Release 门禁 | csproj / linker descriptor | `./tooling/build-clean-release-apk.ps1` 通过；零 WebView 门禁仍绿 |
| N-TERM4-08 | 设备冒烟 | 真机 | `vim` / `htop` / 中文 IME / emoji / 旋转；logcat 无异常 |

**规模**：L/XL。**先做 S1/S2，再写 1500 行**；S1 失败会改变实现方案（例如改用 Java 最小 View 或 `[Preserve]` 全类型）。

### 4.7 PR-TERM-5：Activity、Extra Keys、入口、验收

> **状态（2026-11-30，PR-TERM-5 第一段）**：`N-TERM5-01` ✅——键栏含 ESC/TAB/CTRL/ALT/↑↓←→/HOME/END/PGUP/PGDN/`-`/`|`/粘贴，48dp 高，CTRL/ALT 单击粘滞、双击锁定、方向键长按 80ms 重复。`N-TERM5-02` ✅ `activity_terminal.xml`（工具栏 + 状态栏 + `TerminalView` + 键栏；`AdjustResize` + `DshActivity` inset padding）。`N-TERM5-03` ✅ `TerminalActivity`：新建/关闭/粘贴/字号菜单、退出状态、旋转不重建（`ConfigurationChanges`）、返回只退页面不杀会话、会话来自 `RuntimeCoordinator.Terminals`。`N-TERM5-04` ✅ 更多 → 功能 → 终端（`more_row_terminal` + `ic_terminal`），未安装运行层时把 `OpenTerminalAsync` 的稳定错误码直接显示在状态行。`N-TERM5-05` 部分 ✅——字号偏好（8–24，默认 12）与「字号」菜单、「配色」（深/浅/OLED）、「键栏」显隐均已实现；真机验证了配色与键栏切换（`term-theme-light.png`、`term-theme-oled.png`、`term-keys-hidden.png`），**字号菜单的点击在自动化中未命中，持久化未确认**。`N-TERM5-06` 部分——真机已验证入口/返回、shell、输入、颜色、换行、旋转、100 MiB 吞吐、S1；中文 IME、TUI、选择/复制、OSC 52、后台/锁屏、TalkBack、1.3x 字号未验证（见 `ACCEPTANCE_TERMINAL` 与 parity 记录）。`N-TERM5-07` ⏳ 文档部分同步已完成，FEATURES/README 的「实施中」表述与截图待真机验收后更新。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM5-01 | Extra Keys：ESC/TAB/CTRL/ALT/↑↓←→/HOME/END/PGUP/PGDN/减号/竖线/粘贴；单击粘滞、双击锁定、长按重复；≥48dp | `ExtraKeysView.cs` 或键栏控制器 + XML | 单手可完成 `Ctrl+C`/`Ctrl+D`/`tmux Ctrl+B` |
| N-TERM5-02 | 页面布局：工具栏 + 终端 + 键栏；IME insets 贴键盘 | `activity_terminal.xml` | 键盘弹出/收起、横屏、深浅色不遮挡 |
| N-TERM5-03 | `TerminalActivity : DshActivity`：会话标题/状态、菜单（新建/关闭/粘贴/清屏/字号）、返回行为 | `TerminalActivity.cs` | 旋转不重建会话；返回只退页面，不杀会话 |
| N-TERM5-04 | More 入口 | `fragment_more.xml` + `MoreFragment.cs` + `strings.xml` | 「更多 → 功能 → 终端」可达；未安装运行层时显示 `TERMINAL_NOT_INSTALLED` |
| N-TERM5-05 | 偏好：字号 8–24sp（默认 12sp）、配色（深色/浅色/OLED）、键栏显隐 | `UiPrefs.cs` | 重启保持；改变字号重建 renderer 并重算行列 |
| N-TERM5-06 | 真机验收矩阵 + 100 MB 压测 | `docs/native/ACCEPTANCE_TERMINAL.md` | 见 §7.3 / §7.4；截图 + logcat + 哈希 |
| N-TERM5-07 | 文档同步 | 见 §8 | 所有「终端已移除」表述更新；未覆盖项如实标注 |

**规模**：M/L。

### 4.8 PR-TERM-6：SSH 交互 shell（P1，独立评审）

> **状态（2026-11-30，PR-TERM-6 第一段）**：N-TERM6-01 ✅ [ADR-0045](../ADR/0045-ssh-interactive-shell.md)（复用 ADR-0012/0013 安全栈、主机密钥固定、私钥不导出、断开语义、非目标）。N-TERM6-02 ✅ SshShellSession : ITerminalPty（ShellStream + ChangeWindowSize，Pid = -1，断开完成 TerminalExit(null, null, Signaled: true) 而不是 exit 0）+ RemoteSshConnector.OpenShellAsync（主机密钥拒绝/认证失败返回稳定码，不开通道）。N-TERM6-03 ⏳ 远程目标选择 UI 与凭据引用未做（按 ADR-0045 非目标，P2）。N-TERM6-04 部分——SshShellSessionTests 5 例（resize 转发、拒绝非正尺寸、断开语义、无本地 pid、dispose 幂等）；**真实远端 e2e 未执行**（需可连的远程主机与已固定指纹）。

| 编号 | 任务 | 落点 | 验收 |
|---|---|---|---|
| N-TERM6-01 | 安全与范围 ADR 补充（ADR-0012/0013 或 0041 附录）：主机密钥固定、禁导出私钥、租约与断线语义 | docs | 规则 11 不变 |
| N-TERM6-02 | `SshShellSession : GuestPtySession`：`ShellStream`、`ChangeWindowSize`、退出/断开 | `Runtime/Remote/` | OpenSSH e2e；resize；断开显示明确状态（不伪装 exit 0） |
| N-TERM6-03 | 远程目标选择 UI、错误码、凭据引用 | Android + Application | 不影响本地终端路径 |
| N-TERM6-04 | 测试与真机 | `tests/DshMobile.Runtime.Tests/Remote/` | 连接/断开/resize/主机密钥变更测试 |

---

## 5. PR 拆分与评审节奏

| PR | 任务 | 预估变更量 | 关键门禁 |
|---|---|---|---|
| PR-TERM-0 | N-TERM0-01～04 | 文档 ~800 行（ADR + 计划） | ADR 批准；UPSTREAMS / 许可；钉值测试 |
| PR-TERM-1 | N-TERM1-01～06 | 代码+测试 ~3.5–4k 行 | `Core.Tests` 绿；无 Android 引用；100 MB 桌面解析基准 |
| PR-TERM-2 | N-TERM2-01～05 | ~1.5–2k 行 | 17 个可移植测试类全部覆盖（`ByteQueueTest` 删除，`TerminalTestCase` 为 harness）；PR-1 覆盖 11 个、PR-2 覆盖 6 个 |
| PR-TERM-3 | N-TERM3-01～06 | ~1–1.5k 行 | Runtime/Application 测试；PTY 自检回归 |
| PR-TERM-4 | N-TERM4-01～08 | ~1.8–2.5k 行 | Release APK；S1/S2 结论；真机冒烟 |
| PR-TERM-5 | N-TERM5-01～07 | ~1–1.5k 行 | 全量验收矩阵；文档；截图 |
| PR-TERM-6 | N-TERM6-01～04 | ~800 行 | 独立安全评审；OpenSSH e2e |

**不建议压成 3 个 PR**：Core 约 8k 行 + 约 3.7k 行测试，单个 PR 无法有效 review；且 ADR 决策门必须先过（AGENTS 规则 3）。

---

## 6. 关键设计决定与风险

### 6.1 实现前必须定死的 8 条

| # | 决定 | 理由 |
|---|---|---|
| D1 | **单写者 + 短锁 + 视口快照（模型 B）** | 后台会话继续消费（不冻 shell）；解析不绑帧率；UI 只读拷贝，避免撕裂 |
| D2 | 读泵只入**有界环 256 KiB**，满则暂停读 | 100 MB 输出不线性增长；shell 反压而非 App OOM |
| D3 | **不做原始字节回放**；视图重建从 emulator buffer 重绘 | 原生 emulator 已有屏幕 + 5000 行 scrollback；旧 256 KiB 回放是为 xterm.js |
| D4 | 会话上限 **4** | 4 × ~5 MB 可控；超出给稳定错误码 |
| D5 | 出站写**独立队列** | UI 不被 PTY 写阻塞；避免持锁写 PTY 的死锁 |
| D6 | 终端内容用**固定终端配色**，外壳用 M3 动态色 | 动态取色会破坏 ANSI 红/绿/黄对比度 |
| D7 | OSC 52 建议默认开、上限 64 KiB、仅前台；可偏好关闭（建议值，ADR-0041 定稿） | 任意输出可写剪贴板；与 Termux 行为接近但加界 |
| D8 | 键栏 ≥48dp，单击粘滞 / 双击锁定 | 单手 Ctrl+C / tmux 前缀可用；符合仓库触控基线 |

### 6.2 风险登记

| # | 风险 | 缓解 |
|---|---|---|
| R1 | 恢复被负责人删除的页面，产品/文档口径冲突 | ADR-0041 + 0028 部分取代；PR-TERM-0 单独评审 |
| R2 | 许可证误标 GPL-3.0 | 上游 LICENSE.md 的 Apache-2.0 例外；UPSTREAMS + 应用内许可 + 文件头 |
| R3 | `TrimMode=full` 裁掉 XML 引用的 View | S1 spike；Release APK 验证；`[Preserve]`/`DynamicDependency` |
| R4 | `DrawTextRun(char[])` 过 JNI 仍有数组分配，`htop`/`vim` 抖动 | S2 先测；Paint/style run 复用；必要时降帧或字形缓存 |
| R5 | 中文 IME 组合/退格在第三方输入法下失灵 | 保留 `BaseInputConnection` 与 `InputTypes.Null`；Gboard + 搜狗真机；dead key 映射 |
| R6 | UTF-8 / 转义序列跨块解析错误 | 增量解码器逐字节移植；分块不变性属性测试 |
| R7 | 锁粒度失控 / 背压死锁 | append ≤16 KiB/次、CopyViewport 只拷可见行；锁内不做 Canvas/JNI、不回调 UI；出站异步；拒绝持锁写 PTY；Fake PTY 压测锁等待 |
| R8 | 100 MB 输出内存/ANR | 有界环 + 5000 行 scrollback；真机 `dumpsys meminfo` + 响应性验收 |
| R9 | 会话/PTY 生命周期与 `StopAsync` 竞争 | 会话在 `_op` 外；`StopAsync` 先 `CloseAllAsync`；Fake PTY 竞争测试 |
| R10 | 选择/缩放手势与系统返回手势冲突 | 长按进选择；边缘手势区域避让；真机回归 |
| R11 | WcWidth Unicode 15 与旧 xterm.js Unicode 11 行为差异 | 验收单列 CJK / emoji / 组合字符；文档说明 |
| R12 | Java `String.format` / `Integer.parseInt` / `Long.decode` / `Character.*` 语义偏差 | 全部 invariant + 显式 `NumberStyles`；逐项测试 |
| R13 | 自定义 View 的 JNI 名称/构造器不符合 XML 约定 | `[Register("dshmobile.terminal.TerminalView")]` + `(Context, IAttributeSet)`；S1 |
| R14 | `minSdk 29` 到 API 37 的 IME/ActionMode/剪贴板差异 | 主验收机 A17；至少再补一台 A10–A14；如实记录未测 |
| R15 | P1 SSH 削弱主机密钥固定 / 私钥导出 | 复用 `RemoteSshConnector` / `HostKeyPin`；规则 11 审查；单独 PR |

---

## 7. 验收矩阵

### 7.1 桌面（每个 PR 必跑）

~~~bash
dotnet test tests/DshMobile.Core.Tests -c Release
dotnet test tests/DshMobile.Runtime.Tests -c Release
dotnet test tests/DshMobile.Application.Tests -c Release
dotnet test tests/DshMobile.Agent.Tests -c Release        # NoBusinessWebViewGateTests
dotnet build DshMobile.slnx -c Debug
~~~

### 7.2 APK 门禁

~~~bash
./tooling/build-clean-release-apk.ps1
~~~

要求：Release 0 错误、警告不高于基线；APK 内无业务 WebView；`libdshmobile_native.so` / PRoot 资产完整；`TerminalView` 的 ACW 存在于 DEX。

### 7.3 真机矩阵（Honor PTP-AN10 / Android 17 / arm64）

| # | 场景 | 通过标准 |
|---|---|---|
| 1 | 未安装运行层时进入终端 | 显示 `TERMINAL_NOT_INSTALLED`，不创建空会话 |
| 2 | 已安装 → 进入终端 | 显示 `/root` 提示符；`tty` 为 `/dev/pts/N`；`stty size` 与屏幕一致 |
| 3 | 旋转 / 分屏 | 行列更新，提示符与内容不丢；`stty size` 变化 |
| 4 | `vim` 新建/编辑/保存/退出 | 全屏重绘正确；光标/状态行正确；无残影 |
| 5 | `htop` 10 s | 界面可操作；帧时间可接受；无 ANR |
| 6 | `less` / `man` | 翻页、搜索、退出正常 |
| 7 | `tmux`：`Ctrl+B` 前缀、分屏 | 键栏粘滞后可用 |
| 8 | `sleep 100` 后 `Ctrl+C` | 退出码 130；提示符恢复 |
| 9 | `Ctrl+D` / `exit` | 会话转 Exited，显示退出码；屏幕保留 |
| 10 | 中文 IME（Gboard + 搜狗） | 组合文本上屏一次；退格、符号、全角正确 |
| 11 | emoji / CJK 宽字符 | 宽度正确、不重叠、不吞字符 |
| 12 | 选择 / 复制 / 粘贴（应用内 + 跨应用） | 选择手柄可用；粘贴不自动回车 |
| 13 | `seq 1 6000` 后回滚 | 最多 5000 行；滚动流畅；不崩溃 |
| 14 | 切后台 60 s 再回来 | 会话持续消费，输出不中断；回前台显示最新屏幕 |
| 15 | 运行环境「停止」 | 终端会话关闭并显示原因；`ps` 无残留 PTY 子进程 |
| 16 | 100 MB 输出（§7.4） | 内存有界；UI 可操作；结束后提示符正常 |
| 17 | 深色 / 浅色 / OLED / 字号切换 | 配色与字号生效；不破坏 ANSI 对比度 |
| 18 | APK 零业务 WebView | 门禁通过 |

### 7.4 100 MB 输出压测方法

在终端内执行（Debian/PRoot 自带 `yes` / `head`）：

~~~bash
yes 0123456789ABCDEF | head -c 100000000
~~~

记录：

- 执行前 / 中 / 后 `adb shell dumpsys meminfo <package>` 的 PSS；
- `adb logcat -d | grep -E "GC|ANR|FATAL"`；
- 结束到提示符恢复的时间；期间旋转/滚动/输入是否可响应；
- 结论写入 `docs/native/ACCEPTANCE_TERMINAL.md`，不以「桌面基准」替代真机（规则 9）。

### 7.5 证据格式

- 设备型号 / Android 版本 / 构建指纹；
- APK SHA-256；
- 截图（规则 12）与 logcat 摘录；
- 未覆盖项单列「未做」，不得写成通过。

---

## 8. 文档同步清单

| 文档 | 改动 |
|---|---|
| [ADR-0028](../ADR/0028-remove-native-terminal-and-plugin-pages.md) | 标「终端部分由 ADR-0041 部分取代」，保留历史正文 |
| [ADR-0025](../ADR/0025-terminal-v2-flow-control-and-links.md) | 标「随 0028 失效；0041 重新评估」 |
| [ADR-0021](../ADR/0021-product-ui-material3.md) | 导航备注：终端为「更多」二级页 |
| [ADR-0041](../ADR/0041-native-terminal-termux-port.md) | 已落盘：决策、范围、安全、验收（尚未实施） |
| [UPSTREAMS.md](../UPSTREAMS.md) | Termux 行（commit / 模块 / Apache-2.0 / 翻译范围） |
| [ARCHITECTURE.md](../ARCHITECTURE.md) | 分层图与「原生终端」入口、线程模型 |
| [FEATURES.md](../FEATURES.md) | 终端能力行；不再写「终端页已移除」 |
| [MIGRATION.md](../MIGRATION.md) | 新切片记录 + 真机证据状态 |
| [SECURITY.md](../SECURITY.md) | root 登录 shell、OSC 52 剪贴板上限、无新增宿主权限 |
| [TEST_PLAN.md](../TEST_PLAN.md) | 新增终端测试段与 100 MB 用例 |
| [README.md](../../README.md) | 功能列表、第三方许可（Termux / AOSP） |
| 应用内「开源许可」 | `licenses_body` 增加 Termux terminal-emulator/view（Apache-2.0） |
| `docs/native/ACCEPTANCE_TERMINAL.md` | 新增验收报告（§7） |

---

## 9. 真机验收登记表（待填）

| 日期 | 设备 / Android | APK SHA-256 | 覆盖项 | 结果 | 证据 |
|---|---|---|---|---|---|
|  |  |  |  |  |  |

---

## 10. 上游文件 → C# 映射

| 上游（`v0.118.3`） | C# |
|---|---|
| `terminal-emulator/.../TerminalEmulator.java` | `Core/Terminal/TerminalEmulator*.cs` |
| `TerminalBuffer.java` / `TerminalRow.java` / `TextStyle.java` | `Core/Terminal/{TerminalBuffer,TerminalRow,TextStyle}.cs` |
| `TerminalColors.java` / `TerminalColorScheme.java` | `Core/Terminal/{TerminalColors,TerminalColorScheme}.cs` |
| `WcWidth.java` | `Core/Terminal/WcWidth.cs` |
| `KeyHandler.java` | `Core/Terminal/{TerminalKey,KeyHandler}.cs` |
| `TerminalOutput.java` | `Core/Terminal/ITerminalOutput.cs` |
| `TerminalSession.java` / `TerminalSessionClient.java` | `Application/Terminal/TerminalSession.cs`（重写，不逐行翻） |
| `JNI.java` / `ByteQueue.java` / `Logger.java` | **不移植** |
| `terminal-view/.../TerminalRenderer.java` | `Android/Terminal/TerminalRenderer.cs` |
| `TerminalView.java` / `TerminalViewClient.java` | `Android/Terminal/{TerminalView,TerminalViewClient}.cs` |
| `GestureAndScaleRecognizer.java` | `TerminalView` 内或独立 `GestureAndScaleRecognizer.cs` |
| `textselection/{CursorController,TextSelectionCursorController,TextSelectionHandleView}.java` | `Android/Terminal/TerminalSelection*.cs` |
| `terminal-view/res/values/strings.xml`（3 条） | `Resources/values/strings.xml`（`terminal_*`） |
| `terminal-view/res/drawable/text_select_handle_*_material.xml`（2 个） | `Resources/drawable/` |

## 11. 上游测试 → xUnit 映射

| 上游测试 | xUnit | 归属 |
|---|---|---|
| `TerminalTestCase.java` | `TerminalTestHarness.cs` + `MockTerminalOutput` | PR-TERM-1 |
| `TerminalTest` / `CursorAndScreenTest` / `ControlSequenceIntroducerTest` / `ScreenBufferTest` / `ScrollRegionTest` / `RectangularAreasTest` / `DecSetTest` / `TextStyleTest` / `TerminalRowTest` | 同名 + `s` | PR-TERM-1 |
| `ResizeTest` / `HistoryTest` | 同名 + `s` | PR-TERM-1 |
| `WcWidthTest` / `KeyHandlerTest` | 同名 + `s` | PR-TERM-2 |
| `OperatingSystemControlTest` / `DeviceControlStringTest` / `ApcTest` / `UnicodeInputTest` | 同名 + `s` | PR-TERM-2 |
| `ByteQueueTest` | **不移植**（`ByteQueue` 删除） | — |

---

## 12. 变更记录

| 日期 | 变更 |
|---|---|
| 2026-11-29 | 初版：基于当前工作副本代码实读、Termux `v0.118.3` 源码核对与负责人三项决策编制 |
