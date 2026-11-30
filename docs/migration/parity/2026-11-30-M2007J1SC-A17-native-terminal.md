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

## 2. 未验证（不得视为通过）

| 项 | 原因 |
|---|---|
| 中文 IME 组合输入（Gboard/搜狗） | 本机只装了 AOSP LatinIME 与语音 IME，**无中文输入法**；`adb shell input text` 无法注入非 ASCII |
| 中文/emoji 终端渲染截图 | 本机无中文 IME；`adb shell input text` 会丢弃 `(` `)` 引号 `|` 与非 ASCII（已实测 `(65)`/`中文` 均未到达 PTY），无法构造输出 |
| Ctrl-D（退出 shell） | 仅验证了 Ctrl-C；Ctrl-D 未测 |
| TERM-D04 TUI 重排（`top`） | 未执行 |
| TERM-D06 OSC 52、锁屏、D09 TalkBack/1.3x、字号菜单生效 | OSC 52 需 guest 发 OSC（adb 不能注入引号/括号/管道构造 python 命令）；锁屏未测（需解锁凭据）；TalkBack/1.3x 未测；**溢出菜单在隐藏键盘后可打开**（`term-menu4.png`），但菜单项点击在 adb 注入下不稳定（一次落到「键栏」而非「字号」），字号持久化仍未确认 |
| S2 帧时间/分配 | `dumpsys gfxinfo` 在终端页返回 0 帧（统计口径不适用），未取得有效数据，需要改为 `FrameMetrics`/Perfetto 后再测 |

## 3. 结论

- Core/Runtime/Application/Android 四层链路在真机打通：PTY → 有界通道 → emulator → Canvas 渲染 → IME/键栏输入 → resize。
- P0 终端的「能开、能输入、能执行、能旋转、能承接 100 MB 级输出」已验证；**TUI、中文 IME、选择/剪贴板与后台生命周期仍未验证**，按 AGENTS 规则 9 不勾通过。
