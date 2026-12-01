# 终端语义着色真机验收（M2007J1SC / Android 17）

- **日期**：2026-12-01
- **设备**：Xiaomi M2007J1SC（`lineage_cas`），Android 17 / API 37，arm64-v8a，adb `4bf97d61`
- **构建**：`dotnet build src/DshMobile.Android -c Debug -r android-arm64 -p:EmbedAssembliesIntoApk=true`，0 错误（Debug + 嵌入程序集，134 MB APK；`-p:EmbedAssembliesIntoApk` 是 Debug 能启动的前提，见 [ADR-0040](../../ADR/0040-multi-source-routing-and-startup-probing.md) 真机记录）
- **安装**：`adb install -r -d` 覆盖 2026-11-30 的 Release 包（同一签名证书），**应用数据保留**（运行层、凭据、工作区未重装）
- **入口**：`am start -n io.github.maiji1990.dshmobile/crc6429e47dd6be5fe13e.TerminalActivity`（Debug 包非导出 Activity，root adb 可直达；等价于「更多 → 功能 → 终端」）
- **证据**：`artifacts/device-shots/term-highlight-2026-12-01/`（16 张截图 + 3 份 uiautomator dump）
- **结论**：**通过**（除下表「未覆盖」项）

## 1. 验收矩阵

| # | 用例 | 操作 | 期望 | 结果 | 截图 |
|---|---|---|---|---|---|
| T1 | 命令/高危旗标/路径 | 输入 `rm -rf /tmp/nonexistent`（不回车） | `rm` 绿粗、`-rf` 红粗、路径蓝下划线 | **通过**：像素采样 `rm`=(93,202,59) 绿、`-rf`=(188,39,26) 红、路径=(111,148,230) 蓝下划线 | `07-rm-clean.png`、`07-zoom.png` |
| T2 | 未知命令标红 | 先按额外键 `-` 再输入 `rm -rf ...`，得 `-rm` | `-rm` 红（不在 $PATH）、`-rf` 青（普通短选项） | **通过**：`-rm` 红、`-rf` 青、下一行 `bash: -rm: command not found` 不上色 | `06-rm-highlight.png`、`07-zoom.png` |
| T3 | 输出规则 | `echo ERROR 192.168.1.1 https://example.com` | ERROR 红粗、IP 亮青、URL 青下划线 | **通过** | `08-output-highlight.png` |
| T4 | 已有 ANSI 颜色零覆盖 | `ls --color=always /` | 目录蓝粗、符号链接青，不被叠加层改写 | **通过**：`apex/bin/boot` 蓝、`lib/media/opt` 青 | `09-ls-color.png` |
| T5 | 备用屏整屏跳过 | 同一文件先 `less /tmp/t.txt`（备用屏）再 `cat`（主屏） | less 内**全白**，cat 输出**着色** | **通过**（A/B 同文件同文本） | `12-less-altscreen.png` vs `13-cat-main-screen.png` |
| T6 | 主题自适应 | 外观与字号 → 浅色 / OLED / 深色 | 同一 ANSI 索引在三套主题下都清晰 | **通过**：浅色下 ERROR 深红、URL 蓝、IP 青；OLED 纯黑底同样可读 | `14-theme-light.png`、`15-theme-oled.png` |
| T7 | 开关 | 关闭「语义着色（命令与输出）」后再输入 | 新输入行全白（仅 shell 自带绿色提示符） | **通过**；重新开启后恢复 | `11-highlight-off.png` |
| T8 | 子命令 Chroma | `apt install cowsay`（不回车） | `apt` 绿、`install` 青粗、`cowsay` 默认色 | **通过** | `16-apt-subcommand.png` |
| T9 | 软换行输入 | `echo ERROR 192.168.1.1 https://ex` 折行到 `ample.com` | 跨行 URL 连续着色、输入行整体按逻辑行扫描 | **通过**：折行两段 URL 均为蓝下划线 | `08-output-highlight.png` |
| T10 | 提示符列不被改写 | 所有输入行 | 提示符保持 shell 自己的绿色/蓝色 | **通过**：`root@localhost` 绿、`~` 蓝，未被叠加层覆盖 | 全部截图 |

## 2. 未覆盖（如实标注）

- **中文宽字符输入**：本机 IME 为 LatinIME，`adb shell input text` 丢弃非 ASCII（与 2026-11-30 记录一致），未在真机上复验 CJK + ERROR 混排的列映射；该路径由 `ChromaOutputHighlighterTests.WideCharacters_KeepTheMatchOnItsRealColumns` 与 `TerminalHighlightEngineTests.WideCharacters_MapToTheRightColumns` 锁定。
- **远程 SSH 降级**（无 OSC 133 → 不做输入高亮）：需远程主机，未测。
- **`vim`**：以 `less` 验证备用屏（同为 smcup/rmcup 路径）；`vim` 未单独跑。
- **$PATH 索引耗时**：未在真机上计时（设计目标 <15 ms）。
- **1.3x 字号 / TalkBack / 锁屏后台**：沿用既有终端验收缺口。

## 3. 观察与说明

1. **`top` 没有使用备用屏**：本 guest 的 `top` 直接画在主屏（退出后其内容留在 scrollback），因此备用屏门禁用 `less` 取证；两种程序走的是同一个 `1049h/1049l` 判定，`less` 的 A/B 已足够。
2. **历史命令保留输入高亮**：已提交的输入行仍是 `Zone=Input`，滚动回看时继续按 shell 语法着色（`16-apt-subcommand.png` 可见多条历史）。
3. **提示符颜色**：托管 rc 的 PS1 绿色用户名 + 蓝色 `\w` 未受 OSC 133 标记影响（标记在 `\[ \]` 内，不占宽度）。
4. **无崩溃**：`logcat` 全程无 `FATAL EXCEPTION` / `ANR in`，应用日志无 error/exception。

## 4. 复现步骤

```powershell
adb install -r -d src/DshMobile.Android/bin/Debug/net11.0-android/android-arm64/io.github.maiji1990.dshmobile-Signed.apk
adb shell am start -n io.github.maiji1990.dshmobile/crc6429e47dd6be5fe13e.TerminalActivity
adb shell input tap 540 1200          # 画布取焦（IME 弹出）
adb shell input text 'rm%s-rf%s/tmp/nonexistent'
adb shell screencap -p /sdcard/t.png; adb pull /sdcard/t.png .
```

> 注：`input text` 的 `%s` 表示空格；`>`、引号等需为设备 shell 加引号（`adb shell "input text '... > file'"`）。
