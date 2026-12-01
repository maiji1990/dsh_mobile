# 2026-11-30 · M2007J1SC / Android 17 · 原生终端 P0 真机记录（PR-TERM-4/5）

> 设备：Xiaomi M2007J1SC（LineageOS `lineage_cas`），Android 17 / API 37，arm64，非 root，adb `4bf97d61`。
> 构建：Debug `io.github.maiji1990.dshmobile.perf`（`EmbedAssembliesIntoApk=true`）与 Release `io.github.maiji1990.dshmobile`。
> Release APK SHA-256：`BDB578F1B5C9A9CE28356C97414DEBDBCC97167EF68AA42830B166E5B679071F`（`TrimMode=full`，零业务 WebView 门禁绿）。
> 运行层：本机既有 Debian rootfs（`0.2.2-rc.5`），PRoot + 自有 PTY。

## 1. 已验证（截图见 `images/2026-11-30-terminal/`）

| 项 | 结果 | 证据 |
|---|---|---|
| 入口与返回 | 更多 → 功能 → 终端 打开独立 `TerminalActivity`，返回回到「更多」，三栏不变 | `term-first-open.png`、`term-release.png` |
| 登录 shell | 提示符 `root@localhost:~#`；`whoami` → `root` | `term-whoami-stty.png` |
| 输入链路 | Gboard 弹出并可输入；`echo hi` → `hi`；Release 构建同样可用 | `term-echo.png`、`term-release-echo.png` |
| 颜色与换行 | `ls --color=always /` 彩色目录；长命令行按 80 列自动换行 | `term-stress.png` |
| 窗口尺寸 | `stty size` → `25 54`，与键盘弹出后的可视网格一致 | `term-whoami-stty.png` |
| 旋转 | 横屏后同一会话、同一屏幕内容保留，键栏显示全部键，列数随宽度重算 | `term-landscape.png` |
| 吞吐 | `time dd if=/dev/zero of=/dev/null bs=1M count=100` → 104857600 B / 0.017 s ≈ **13.9 GB/s**，UI 未冻结 | `term-stress.png` |
| S1（`[Register]` 自定义 View + `TrimMode=full`） | Release 构建：终端页本身由 XML 实例化并正常渲染；开发者选项「终端渲染自检」logcat `I DshTerminalSpike: OK DshMobile.App.Terminal.TerminalSpikeView`（Release pid 27657，21:17:26） | 上述截图 + logcat |
| 崩溃 | 全流程 logcat 无 `FATAL EXCEPTION` / 应用异常 | — |


## 1b. 补充验证（同日第二轮：选择/主题/TUI/Ctrl-C）

| 项 | 结果 | 证据 |
|---|---|---|
| TUI 重排 | `top` 全屏输出按当前网格重排，列对齐正确 | `term-top.png` |
| Ctrl-C | `sleep 100` 运行中，键栏 CTRL 双击锁定 + 输入 `c` → `^C`，提示符返回 | `term-ctrlc.png` |
| 选择与复制 | 长按出现选区高亮 + 两个圆形手柄 + ActionMode「复制/粘贴」；复制后再粘贴，内容进入提示符且**未自动执行** | `term-selection.png`、`term-selection-paste.png` |
| 配色 | 菜单「配色」循环：深色 → 浅色（白底黑字）→ OLED（纯黑），ANSI 颜色保持 | `term-theme-light.png`、`term-theme-oled.png` |
| 键栏显隐 | 菜单「键栏」隐藏后终端占满高度（行数增加），再切回显示 | `term-keys-hidden.png` |
| 后台恢复 | HOME 后从最近任务返回，同一会话内容（python `1+1`→`2`）与键栏保留 | `term-resumed.png` |


## 1c. 中文 IME（CyIME 1.15.108）

按用户要求安装 [CyIME](https://github.com/Cyletix/CyIME) `1.15.108-arm64-v8a`（`com.cyletix.cyime`，`ime enable/set` 成功，词库首次加载约 25 s）。

| 项 | 结果 | 证据 |
|---|---|---|
| IME 组合 | 26 键拼音键盘可用，输入后出现候选栏（如 `jiu'q'o` → 就去哦/就我/救我/酒窝/酒气） | `cyime-nihao2.png` |
| 中文上屏 | 候选提交的中文（如 `IT界`）到达 PTY 并回显 | `term-selection-cjk-paste.png` |
| 中文渲染 | 终端正文字体渲染 CJK 正常，宽字符占两列 | 同上 |
| 宽字符选择/复制 | 长按选区覆盖含 CJK 的多行文本，双手柄 + ActionMode；复制后粘贴回提示符，中文保持完整且不自动执行 | `term-selection-cjk.png`、`term-selection-cjk-paste.png` |

**限制（如实记录）**：adb 无法可靠点中软键盘的候选词条，自动化提交的是一次混合文本（`IT界jiuqo`），不是人工选词的「你好」；因此证明的是「IME 组合 → 中文提交 → 终端渲染/选择」链路，而非特定词的候选排序。


## 1d. 界面重构（V2 Graphite 对齐）

针对真机「画面乱」的六类根因做了重构（代码见 PR #129）：

| 根因 | 修复 | 证据 |
|---|---|---|
| 快捷键栏厚重胶囊 | 38dp 扁平键帽（透明底 + 6dp 圆角 + 等宽 12sp），1dp 分隔线，补 `/`，粘贴移到顶栏 | `term-new-layout.png` |
| 修饰键无状态 | CTRL/ALT 三态：透明 → `colorSecondaryContainer`（粘滞）→ `colorPrimary`（锁定）；发送后自动复位（未锁定） | 同上 |
| 画布零边距/字符错位/光标遮字 | View 8dp/4dp padding + 画布平移；行高 ×1.15；非 ASCII/宽字符按列锚点绘制；光标改半透明块 + 2dp 强调竖线 | `term-light-19sp.png` |
| 顶栏无会话切换 | 48dp 顶栏：会话胶囊（状态点 + 终端 N + 下拉）→ 底部会话表（切换/新建）；右侧常驻「新建」「粘贴」 | `term-sessions-sheet.png` |
| IME insets / resize 抖动 | 与 ChatActivity 相同的 `WindowInsetsCompat` IME 监听；resize 120 ms 防抖 | 同上 |
| 输入法拼音灌字 | `SetComposingText` 只缓存候选，`CommitText`/`FinishComposingText` 才发 PTY | `term-composing.png`（终端提示符保持空白）→ `term-commit-chinese.png`（仅提交「你哦」） |

其它：配色改 Graphite（Dark `#121417/#E2E6EC`，Light `#F7F8FA/#1F2328`，OLED `#000000/#D4D8DF`）；选区和手柄跟随主题强调色；「外观与字号」底部抽屉（主题单选 + 字号滑块 8–24sp）取代盲循环菜单；双指捏合 1sp 步进（10–22sp）并持久化。

**验证**：`ls -la /` 中英混排、宽字符与换行对齐（`term-alignment.png`）；浅色 + 19sp 立即生效并持久化（`run-as` 读到 `terminal_theme=light`、`terminal_text_size_sp=19`）；CyIME 组词阶段提示符保持空、提交后仅出现中文。


## 1e. 颜色诊断与渲染修复

**环境确认（真机）**：`printenv TERM COLORTERM` → `xterm-256color` / `truecolor`；`tput colors` → `256`；`tput setaf 1`+RED、`setaf 2`+GREEN 在修复前即为红/绿。**提示符与普通输出无色是 Debian 默认 `/root/.bashrc`／`ls` 未开色，不是渲染通路问题**。

**修复的渲染 Bug（真机前后对比）**：

| Bug | 修复 | 证据 |
|---|---|---|
| `DrawBackgrounds`/`ApplyTextPaint` 调用 `Resolve` 时把另一主题色传成了同一个值 → 反色失效 | 所有调用点同时传 `themeForeground` + `themeBackground`；`Resolve` 改实例方法 | `term-color-before.png`（反色带错乱）→ `term-color-after.png`（白底深字反色带正确） |
| 浅色主题 ANSI 0–15 沿用暗底色表，亮黄/亮青在浅灰底发虚 | 新增 GitHub Light 风格的 `LightAnsi16`，仅浅色主题的前 16 索引映射；256 色/真彩不变 | `term-light-ansi2.png`（深红/深绿/深黄/亮蓝均清晰） |
| `Dispose()` 漏释放 `_cursorBar` | 补上 | 代码 |
| 顶栏标题与胶囊重复（`终端 · 终端 1`） | `SetScreen` 后清空 Toolbar 标题，只留胶囊 | `term-color-after.png` 顶栏 |
| 深色画布被亮色键栏夹住、键名对比不足 | `ApplyChrome(theme)` 同步键栏/分隔线底色，并按画布亮度切换键名颜色 | `term-color-after.png`（深色键栏）、`term-light-ansi2.png`（浅色键栏） |

**未处理**：Debian 沙箱的 `PS1`/别名配色属于运行层镜像配置，不在本仓库代码内；如需彩色提示符与 `ls`/`grep` 默认色，应在 runtime layer 增加 `/etc/profile.d/dsh-terminal-color.sh`（本次未改运行层）。


## 1f. 托管终端 rc（彩色提示符 + 别名）

**实现**：新增 `DshMobile.Runtime.Terminal`：
- `TerminalRcAssets`：把 `dsh-terminal.bashrc` 原子托管到 `GuestCacheDir`（guest `/opt/dshmobile-cache`），UTF-8 无 BOM、纯 LF、内容幂等、目录级锁防并发、目标为符号链接时拒绝（`TERMINAL_RC_SYMLINK_REFUSED`）；脚本顺序 `/etc/profile` → `/etc/bash.bashrc` → 彩色 PS1/dircolors/别名 → `$HOME/.bashrc`（用户配置最后生效）。
- `TerminalShellCommand`：有效 guest 路径时返回 `/bin/bash --rcfile <path> -i`（bash 带 `-l` 会忽略 rcfile）；无效路径回退 `/bin/bash -l`；同时提供 `TERM/COLORTERM/CLICOLOR` 环境构建。
- `TerminalCommandBuilder.LoginShell(guestRcPath)` 与 `ProotGuestProcess.OpenPtyAsync(..., guestRcPath)` 接入；`RuntimeCoordinator.OpenTerminalAsync` 先 staging 再 spawn，失败只记录诊断并回退旧登录 argv（共享向量 `TerminalCommandParityTests` 保持绿）。
- 键栏对比度补齐：`ApplyChrome(theme)` 缓存 `_chromeForeground`，`ApplyModifierVisual` 未锁定态使用该色、锁定态用 primary/onPrimary，切换主题后重刷 CTRL/ALT。

**真机验证**：
| 项 | 结果 | 证据 |
|---|---|---|
| rc 落盘 | `files/guest-cache/dsh-terminal.bashrc`（556+ 字节，含 `LS_COLORS` 回退） | `run-as ls` |
| 彩色提示符 | `root@localhost` 绿色、`~` 蓝色，`#` 默认色 | `term-colored-prompt.png` |
| 别名 | `type -a ls` → `ls is aliased to 'ls --color=auto'` | `term-colored-ls2.png` |
| LS_COLORS | `printenv LS_COLORS` 含 `di=01;34` 等完整 dircolors 输出 | `term-lscolors.png` |

**未解决（如实记录）**：同一会话里 `ls /` 与 `ls --color=always /` 仍显示为纯色，`tput setaf 4`/`setab 4`/`setaf 3` 也未出现颜色，而提示符的绿色与早前 `setaf 1/2/12` 可正常着色——怀疑是特定 ANSI 索引或 `tput` 输出路径的解析问题，尚未定位；下一步在渲染器里加样式探针/单测覆盖 `01;34`、`38;5;4`、`setab` 后再修。

## 2. 未验证（不得视为通过）

| 项 | 原因 |
|---|---|
| 中文 IME 候选词精确选择 | CyIME 已装并可组合/提交（见 1c），但 adb 盲点候选栏不稳定，未复现「你好」等指定词 |
| 中文/emoji 终端渲染截图 | 本机无中文 IME；`adb shell input text` 会丢弃 `(` `)` 引号 `|` 与非 ASCII（已实测 `(65)`/`中文` 均未到达 PTY），无法构造输出 |
| Ctrl-D（退出 shell） | 仅验证了 Ctrl-C；Ctrl-D 未测 |
| TERM-D04 TUI 重排（`top`） | 未执行 |
| TERM-D06 OSC 52、锁屏、D09 TalkBack/1.3x、字号菜单生效 | OSC 52 需 guest 发 OSC（adb 不能注入引号/括号/管道构造 python 命令）；锁屏未测（需解锁凭据）；TalkBack/1.3x 未测；**溢出菜单在隐藏键盘后可打开**（`term-menu4.png`），但菜单项点击在 adb 注入下不稳定（一次落到「键栏」而非「字号」），字号持久化仍未确认 |
| S2 帧时间/分配 | `dumpsys gfxinfo` 在终端页返回 0 帧（统计口径不适用），未取得有效数据，需要改为 `FrameMetrics`/Perfetto 后再测 |

## 3. 结论

- Core/Runtime/Application/Android 四层链路在真机打通：PTY → 有界通道 → emulator → Canvas 渲染 → IME/键栏输入 → resize。
- P0 终端的「能开、能输入、能执行、能旋转、能承接 100 MB 级输出」已验证；**TUI、中文 IME、选择/剪贴板与后台生命周期仍未验证**，按 AGENTS 规则 9 不勾通过。
