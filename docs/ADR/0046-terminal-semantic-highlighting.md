# ADR-0046：终端语义着色——OSC 133 分区 + 纯只读渲染叠加层

- **状态**：已接受（2026-12-01）。代码与桌面单测完成；**真机已验证**（M2007J1SC / Android 17，见 [真机记录](../migration/parity/2026-12-01-M2007J1SC-A17-terminal-semantic-highlighting.md)），未覆盖项在该记录第 2 节如实列出。
- **关联**：[ADR-0041](0041-native-terminal-termux-port.md)（原生终端移植）、[ADR-0021](0021-product-ui-material3.md)（Material 3 界面）、[ADR-0007](0007-source-ownership-csharp-first.md)（C#-first）。
- **输入 / 参考**：fast-syntax-highlighting（词法状态机 + 位置敏感命令槽 + 子命令 chroma）与 hSaria/ChromaTerm（无色输出规则着色 + TUI 避让）的**思路**；两者均为 MIT，本仓库**未复制其代码**，为按本文约束的重新实现，不产生新的上游登记项。
- **约束**：AGENTS 规则 1–12；零 PRoot 额外开销；不伪造成功；真机未验证前不宣称通过。

---

## 背景

原生终端（ADR-0041）已经能正确渲染 ANSI 颜色，但两类信息仍然“无色”：

1. **用户正在输入的命令**：shell 不会给命令行上色，拼错的命令、危险的 `rm -rf`、`git push --force` 与普通参数长得一样。
2. **没有颜色的命令输出**：`dmesg`、`journalctl`、构建日志、`ping` 之类输出是纯文本，`ERROR` 与 `OK` 混在几百行里。

桌面终端的两种做法都不适合直接搬进 PRoot：

| 方案 | 为什么不用 |
|---|---|
| ble.sh / fast-syntax-highlighting 脚本 | 在 guest 里跑完整 shell 脚本解释器，PRoot 下每次击键都有脚本解析延迟；还要求用户改 `~/.bashrc`。 |
| 在 PTY 字节流进入 `TerminalEmulator` 前改写字节 | 会破坏控制序列、光标位置与宽字符边界，等于重写 VT 解析器。 |
| 直接写 `TerminalBuffer` 的 `TextStyle` | 污染 VT100 语义：`Reflow`、选区、复制、`GetSelectedText` 都会看到“假颜色”，且 resize 后无法恢复。 |

## 决策

### 1. 分区靠 shell 自己宣布：OSC 133

托管 rc（`TerminalRcAssets`）在 `PS1` / `PS0` / `PROMPT_COMMAND` 里发射 OSC 133：

- `133;A` 提示符开始，`133;B` 输入开始（在 PS1 末尾，光标所在列即输入起点）；
- `133;C` 命令被接受（PS0，Bash 4.4+ 原生，不需要 `DEBUG` trap）；
- `133;D;<exit>` 命令结束并带回退出码（`PROMPT_COMMAND` 前置函数，`return "$rc"` 保留退出状态）。

这套标记与 VS Code / Ghostty / WezTerm 兼容，guest 侧零依赖、零脚本解释器；PRoot 下没有额外进程或每次击键的脚本开销。

**emulator 只记录元数据**：`TerminalRow.Zone`（`Unknown/Prompt/Input/Output`）与 `InputStartColumn`，不改变任何字节、字符或 `TextStyle`。软换行时新行继承 `Input`（`InputStartColumn = 0`），`Reflow` 按逻辑行重新计算输入起点，`Rebuild`（备用屏）复制元数据。

### 2. 高亮是只读叠加层，位于 `CopyViewport()` 与 `Renderer.Draw()` 之间

```text
PTY ──▶ TerminalEmulator / TerminalBuffer（原样：字符 + TextStyle + 行元数据）
          │  CopyViewport()（会话锁内快照，附带 Zone / InputStartColumn / RowId / Revision）
          ▼
     TerminalHighlightEngine（DshMobile.Core，纯托管、零 Android 引用、按行缓存）
          ├─ 备用屏（vim/htop/tmux/less/nano）──▶ 全量跳过
          ├─ Zone = Input ──▶ ShellInputHighlighter（词法 + Chroma）
          └─ Zone = Output / Unknown ──▶ ChromaOutputHighlighter（ChromaTerm 规则）
          ▼
     TerminalRenderer.Draw(..., overlay)（复用既有 ANSI 0–15 渲染管线）
```

叠加层只产出 **ANSI 0–15 索引 + 粗体/下划线/斜体掩码**，因此深色 / 浅色 / OLED 与未来主题自动适配，不需要写死 RGB。

### 3. 输出着色（ChromaTerm 的克制）

- **四道门禁**：① 备用屏整屏跳过；② 只画“默认前景 + 默认背景 + 非反色”的单元格，且整段命中必须全部未被占用（`ls --color`、`grep --color`、`git` 的颜色永远优先）；③ 全部正则使用 `RegexOptions.NonBacktracking`（有限自动机、无 look-around / 反向引用），超过 512 字符的行直接跳过；④ 只在 `Output` / `Unknown` 行运行，不碰 `Prompt` 与 `Input`。
- **低噪规则集**（优先级从高到低）：URL、严重错误词、警告词、成功/就绪词、调试词、UUID、IPv4（含 CIDR / 端口）、时间戳、Unix 权限串、带单位数值。孤立的数字与普通英文单词永不上色。
- **宽字符对齐**：正则命中的字符下标先经 `RowTextMap` 的 `char → column` 映射，再写样式；宽字符还会延伸到它的续列，避免“半格”断层。

### 4. 输入着色（fast-syntax-highlighting 的模型）

单遍 O(n) 词法：引号状态（单引号不解析变量、双引号解析变量、ANSI-C 引号、反引号整体按变量色）、转义、注释、运算符（含 `&&`、`||`、`;;`、`>>` 等双字符）、变量与参数展开、命令替换。

**位置敏感命令槽**：命令位置标志在 `|`、`||`、`&&`、`;`、`&`、`(`、命令替换之后复位；`FOO=bar` 与前置修饰命令（`sudo`/`env`/`time`/`exec`/`nohup`/`command`/`builtin`/`nice`/`timeout`/`xargs` 等）保持命令槽打开，并按各自的“取值选项 / 位置参数”表跳过参数，所以 `sudo -u root git status` 里的 `git` 仍被识别为主命令并触发 git chroma。子命令与高危旗标由纯数据表驱动（`git`、`apt`、`dotnet`、`npm`、`rm`、`kill`、`docker`、`systemctl`）。

**不伪造错误**：只有在拿到 guest 的 PATH 可执行文件索引时，命令槽里的未知命令才标红；索引为空（远程 SSH、运行层未安装、扫描未完成）时命令槽统一按中性有效命令渲染。索引由 `GuestCommandIndex` 在宿主侧扫描 PRoot rootfs 的 `/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin`，一次、后台、只读。

### 5. 缓存与性能

`TerminalRow` 增加 `RowId`（进程内唯一）与 `Revision`（每次写单元格 / 改换行 / 改分区自增）。引擎以 `(RowId, Revision, Zone, InputStartColumn, 代次)` 为键缓存 `long[]`：光标闪烁、滚动回看、手势拖动时 100% 命中，不跑正则；选项或 PATH 索引变化时 `Invalidate()` 换代。当前输入行每次重算（O(n) 词法，微秒级），因为它本来就在变。

### 6. 开关与降级

「外观与字号」新增「语义着色（命令与输出）」开关（默认开启，`UiPrefs.TerminalSemanticHighlight`）。关闭只是不生成叠加层，缓冲区与渲染管线不变。

降级路径明确：无 OSC 133（未托管 rc 的远程 SSH）→ 不做输入高亮，分区全为 `Unknown`，输出规则照常；无 PATH 索引 → 不标红；备用屏 → 全部跳过。

## 后果

- 正面：主题自适应、`Reflow` / 选区 / 复制 100% 不受影响、输入零额外延迟、词法与规则可在桌面 xUnit 全部锁定。
- 代价：每行多 2 个字段（`Zone`、`InputStartColumn`）与一次 `Revision` 自增；PS1 依赖托管 rc，用户 `~/.bashrc` 覆盖 PS1 时 A/B 标记消失（C/D 仍工作，属预期降级）。
- 已知限制（如实记录）：① systemd 的 OSC 3008 集成（`/etc/profile.d/80-systemd-osc-context.sh`）会在每个提示符重写 `PS1`，此时 A/B 标记丢失、输入高亮退回“未知分区”；自建运行层默认不含该集成，真机需确认。② 反引号命令替换整体按变量色，不递归词法。③ 未做括号补全、别名展开与算术 for 循环上下文。
- **真机（2026-12-01）已验**：`rm -rf` 标红与路径色、未知命令红、输出规则、`ls --color` 零覆盖、`less` 备用屏跳过（与 `cat` 同文件 A/B）、深 / 浅 / OLED 三主题、开关、`apt install` 子命令、软换行 URL。**未做**：CJK 宽字符真机（adb 输入限制）、远程 SSH 降级、`vim`、PATH 索引耗时、1.3x 字号与 TalkBack。

## 验收

- **桌面**：`tests/DshMobile.Core.Tests/Terminal` 新增 `TerminalOsc133Tests`、`ChromaOutputHighlighterTests`、`ShellInputHighlighterTests`、`TerminalHighlightEngineTests`；`DshMobile.Runtime.Tests` 新增 `GuestCommandIndexTests` 与托管 rc 的 OSC 133 内容 / Linux bash 冒烟；`DshMobile.Application.Tests` 新增 `CopyViewport` 分区与备用屏断言。
- **APK**：`dotnet build src/DshMobile.Android` 0 错误。
- **真机（已执行，2026-12-01 M2007J1SC / Android 17）**：提示符列不被改写、`rm -rf` 标红、未知命令标红、`ls --color` 不被覆盖、`less` 备用屏跳过、浅色 / OLED 主题可读、开关即时生效、`apt install` 子命令色、软换行 URL 连续着色——全部通过；证据见 [真机记录](../migration/parity/2026-12-01-M2007J1SC-A17-terminal-semantic-highlighting.md)。
