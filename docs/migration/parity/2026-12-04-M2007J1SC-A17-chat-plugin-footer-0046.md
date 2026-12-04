# 真机记录：ADR-0046 底栏单胶囊 + 原生详情弹层 + 开关回退（V1–V4，2026-12-04）

- 日期：2026-12-04
- 设备：Xiaomi `M2007J1SC` / LineageOS（`lineage_cas`）/ Android 17（API 37）/ `arm64-v8a` / 非 root（`userdebug`，`ro.debuggable=0`），序列号 `4bf97d61`
- 旁装包：`io.github.maiji1990.dshmobile.perf`（`adb install -r` 覆盖安装，**未执行 `pm clear`**；正式包 `io.github.maiji1990.dshmobile` 未触碰）
- 实测 APK：`src/DshMobile.Android/bin/Debug/net11.0-android/io.github.maiji1990.dshmobile.perf-Signed.apk`
  - 大小：`134,355,544` 字节
  - SHA-256（视觉打磨后复测版）：`A6EFD2AF5B44E2331791A626BB7185984062D0107F37799384B63FFAF1FF3D05`（`2026-12-04 10:21:34`）
  - 前次基线 SHA-256（**视觉打磨前**版本，V1/V2/V4 初次取证所用）：`FD7E5BF155A233FBE85BE905600A898E0083B114DD7D6FAADBE740008B5149C7`；两版字节大小相同，仅内容不同
- 目标插件：`dsh-opencode-go@0.5.3`
  - 设备上 `files/user-data/.dsh/dshmobile/sdui-cache/dsh-opencode-go@0.5.3.json`（4,379 字节）为 `source: "derived-dts"` 文档，**不含 `chatSlots`**
  - 因此运行时按既有规则回退到 `BuiltinPluginSduiCatalog` 的**只读内存文档**（不写 `sdui-cache/`）；界面文案 `OpenCode Go` 即来自内置文档，而非缓存文档的 `title`
- 证据目录：`artifacts/screenshots/verify-2026-12-04-chat-plugin-footer/`

## 0. 结论速览

| 用例 | 结论 | 关键证据 |
|---|---|---|
| V1 底栏单胶囊布局 | **通过** | 顶部 `chat_plugin_pills_bar` / `chat_plugin_pill_0` 计数均为 **0**；底栏 `chat_plugin_status_pill` `[635,2210][920,2304]`、`chat_plugin_status_dot` `[657,2247][676,2266]`、`chat_plugin_status_text` `[693,2235][898,2279]`（`"OpenCode Go"`）可见；与 `chat_plus_btn` `[33,2202][143,2312]`、`chat_model_pill` `[154,2210][505,2304]`（`"deepseek-flash"`）、`chat_send_btn` `[937,2202][1047,2312]` **水平递增、零重叠、未越界**，`chat_send_btn` 未被挤出或压扁；展开 `+` 托盘后**不存在** `chat_tray_plugin_row`，仅剩「相册图片」「斜杠命令」 |
| V2 原生详情弹层 `ChatPluginQuickSheet` | **通过** | 点击底栏胶囊展开弹层 `[0,1353][1080,2340]`：标题 `OpenCode Go`、副标题 `dsh-opencode-go · v0.5.3`、状态圆点、刷新/完整面板按钮、快捷动作条（「OpenCode 用量」「OpenCode 模型」）、内部页签条（「账号」「✓ 用量」「模型」，默认选中 `用量`）与 SDUI 区块（`用量暂不可用`）均正常渲染；点刷新进入加载态后恢复可点；点「模型」页签**在弹层内**切换并渲染 10 个真实模型卡（`glm-5.4` 等）；点右上角完整面板跳转 `PluginSduiActivity`（`原生面板`） |
| V3 多插件（`+N` / 顶部切换条 / `slash_command` 多源） | **未覆盖** | 只读探测 `files/user-data/.dsh/dshmobile/sdui-cache/` **仅存** `dsh-opencode-go@0.5.3.json` 且不含 `chatSlots`；对 `runtime-current/dsh/node_modules` 与 `profiles/web/node_modules` 全量 `find -name "*sdui*.json"` 结果为 **0**；`BuiltinPluginSduiCatalog` 仅登记 `dsh-opencode-go`。故单插件生效（`TotalPluginCount=1`、`OtherPluginCount=0`），不装第二方带 `chatSlots` 插件或注入夹具就无法构造多插件场景 |
| V4 开关关闭回退 + 恢复 + 崩溃扫描 | **通过** | 开发者选项关闭「对话页插件槽」（`checked=false`）后返回聊天页，`chat_plugin_status_pill` 消失；重新开启（`checked=true`）返回聊天页后恢复；`v4-logcat.txt`（2,892,312 字节）中 `UnhandledException` / `NullReferenceException` / `CalledFromWrongThreadException` / `ANR`（区分大小写，并额外核对 `ANR in`、`Application Not Responding`）均为 **0**；`FATAL EXCEPTION` 共 5 次，**全部来自外部并发 `uiautomator` 抢占 `UiAutomationService`**（`IllegalStateException: UiAutomationService ... already registered!`），本应用（`io.github.maiji1990.dshmobile*`）崩溃数为 **0** |

运行时日志（两次开关切换前后一致）：

```
chat_plugin_slots.descriptors plugins=126 pills=2 actions=2 renderers=0
```

`plugins=126` 为通过 `Enabled: true` 且 `IsTrimmedByNativeMode: false` 过滤的条目数；`pills=2` 是**同一插件内**的两个状态胶囊，不是两个插件。

## 1. 底栏控件精确 `bounds`（`1080×2340` 竖屏）

| 控件 | `resource-id` | `bounds` | 备注 |
|---|---|---|---|
| `+` 按钮 | `chat_plus_btn` | `[33,2202][143,2312]` | 宽 110，完整可点 |
| 模型胶囊 | `chat_model_pill` | `[154,2210][505,2304]` | 文本 `deepseek-flash` |
| 插件状态胶囊 | `chat_plugin_status_pill` | `[635,2210][920,2304]` | `clickable=true`，`content-desc=OpenCode Go` |
| 状态圆点 | `chat_plugin_status_dot` | `[657,2247][676,2266]` | 19×19 |
| 状态文本 | `chat_plugin_status_text` | `[693,2235][898,2279]` | `"OpenCode Go"` |
| 发送按钮 | `chat_send_btn` | `[937,2202][1047,2312]` | 宽 110，未被挤出/压扁 |

水平顺序 `33 → 154 → 635 → 937`（左边界）严格递增，四者两两无重叠，右边界 `1047 ≤ 1080`，全部落在屏内。胶囊与模型胶囊之间保留 `130 px` 间隔，与发送按钮之间保留 `17 px` 间隔。

## 2. 证据文件索引

- V1：`v1-chat-footer.png`、`v1-chat-footer.xml`、`v1-chat-tray.png`、`v1-chat-tray.xml`、`v1-main.xml`
- V2：`v2-sheet-open.png`、`v2-sheet-open.xml`、`v2-sheet-refreshed.png`、`v2-sheet-refreshed.xml`、`v2-sheet-tab-switch.png`、`v2-sheet-tab-switch.xml`、`v2-full-panel.png`、`v2-full-panel.xml`
- V2 运行日志：`v1v2-logcat.txt`
- V2 视觉打磨复拍（2026-12-04，SHA `A6EFD2…3D05` 版本）：`v2-sheet-open-polished.png`、`v2-sheet-open-polished.xml`、`v2-sheet-tab-switch-polished.png`、`v2-sheet-tab-switch-polished.xml`
- V3：无新增证据；只读探测结论见 §0 与 §3（`sdui-cache` 仅 1 个文件、全机 0 个 `*sdui*.json`、`BuiltinPluginSduiCatalog` 仅 1 个包名）
- V4：`v4-chat-off.png`、`v4-chat-off.xml`、`v4-chat-restored.png`、`v4-chat-restored.xml`、`v4-logcat.txt`、`v4-now.png`、`v4-now.xml`
- 辅助：`probe-state.xml`（V1 前的页面状态留档）

## 3. V3 未覆盖的完整原因（可复核）

只读探测命令与结论：

1. `run-as io.github.maiji1990.dshmobile.perf ls -la files/user-data/.dsh/dshmobile/sdui-cache`
   → 仅 `dsh-opencode-go@0.5.3.json`（4,379 字节，`2026-12-02 10:41`）。
2. `cat` 该文件 → `pluginVersion: "0.5.3"`、`source: "derived-dts"`、`deriverVersion: 4`，**无 `chatSlots` 字段**。
3. `find .../runtime-current/dsh/node_modules .../profiles/web/node_modules -name "*sdui*.json"` → **0 个结果**，即无任何包自带 `dshmobile.sdui.json`。
4. `cordis.patch.yml` 插入的 `@dshmobile/sdui-describe@0.1.0`、`@dshmobile/sdui-adapters@0.1.0` 为 host-only 插件，同样不带 SDUI 文档；`@deepseek-ai/*` 内置包版本统一 `0.2.3-alpha.3`，也均无 SDUI 文档。
5. `BuiltinPluginSduiCatalog.TryCreateDocument` 只对 `dsh-opencode-go` 返回文档（常量 `OpenCodeGoPackage`），其余包名一律 `null`。
6. 代码路径：`PluginSduiStore.TryGetCacheFilePath` 的文件名为 `<sanitize(pkg)>@<sanitize(NormalizeVersion(ver))>.json`；`NormalizeVersion(null)` 得到 `"unknown"`，但 `LoadAsync` 在 `Version` 为空时**根本不进入缓存分支**（`requestedVersion is null` 直接跳过），只读包内清单，且不会写回缓存。

因此在**不安装第二方带 `chatSlots` 插件、不人工注入夹具污染真实 `sdui-cache/`** 的前提下，多插件 `+N` 角标、顶部插件切换条与多源 `slash_command` 无法在真机上构造出有判别力的场景。托管层 `ChatPluginSlotServiceTests` 已全量覆盖这些分支，待后续具备第二方插件或专用夹具时复测。

## 4. 未覆盖范围（如实标注，AGENTS 规则 9）

- **V3 多插件**：如 §3 所述，缺第二方带 `chatSlots` 的插件；`+N` 角标、顶部 8 枚插件切换 Chip + 第 9 个走 `MaterialAlertDialogBuilder` 的列表、跨插件 `slash_command` 均未真机执行。
- **带百分比数字的实网胶囊值**：设备当前未配置 OpenCode Go 真实账号/API Key，弹层内显示 `用量暂不可用`，未伪造数值；实网 RPC 返回百分比后的格式化展示未在本轮触发。
- **极端窄屏 / 横屏 / 深色 / 大字体**：`360dp` 窄屏下的模型胶囊与摘要宽度平衡、横屏、深色主题、系统大字体均未真机验证。
- **时间线工具富卡片**：未配置 LLM 凭据，未真实触发工具调用，`item_chat_plugin_tool_card.xml` 仅由托管测试覆盖。
- **远程 SSH 隔离**：`_isRemote == true` 时不订阅/不刷新/不展示插件槽的隔离行为未在本轮构造远程会话验证。
- **Honor PTP-AN10**：另一台目标机型未参与本轮验收。
- **进程重建与断网陈旧态**：未构造进程被杀重建、飞行模式/断网下“保持旧值并标陈旧、无高频重试”的场景。

## 5. 与 ADR-0046 / 旧报告的关系

- 本报告补齐了 ADR-0046「修订：底栏单胶囊 + 方式 1 原生详情弹层」在真机侧的 V1/V2/V4 验证证据；2026-12-03 报告（R1–R4）继续作为修订前基线保留。
- ADR-0046「修订：底栏单胶囊 + 方式 1 原生详情弹层（2026-12-03，未真机复测）」一节保留原样作为历史记录，验证状态见 ADR 末尾 2026-12-04 条目。

## 6. 视觉打磨复测（2026-12-04，复拍）

在 V1/V2/V4 初次取证之后，又做了一轮纯视觉打磨并重新出包，使用新 APK（`134,355,544` 字节，SHA-256 `A6EFD2AF5B44E2331791A626BB7185984062D0107F37799384B63FFAF1FF3D05`）以 `adb install -r` 覆盖安装（未 `pm clear`）后复拍。

### 6.1 变更点

1. **过滤与内部页签重复的 `open_panel` 动作**：弹层头部下方的动作条整条移除，不再渲染与内部页签语义重复的「OpenCode 用量」「OpenCode 模型」入口。
2. **Chip 高度收敛至 `32dp`**：三个内部页签 Chip 实测高度 **88 px**（该机型密度下约 32dp），较打磨前更紧凑。
3. **页签条上下间距微调**：页签条与头部、SDUI 内容区之间的垂直留白做了收紧，弹层半展开态下可视内容更多。

### 6.2 复拍校验（XML 实测）

弹层展开后（`v2-sheet-open-polished.xml`）：

| 节点 | 结果 |
|---|---|
| `sheet_plugin_progress` | **absent**（加载完成） |
| `sheet_plugin_recycler` | **PRESENT** `[0,1856][1080,2132]` |
| `sheet_plugin_actions_scroll` | **absent** |
| `sheet_plugin_action_0` / `_1` / `_2` / `_3` | **全部 absent** |
| `sheet_plugin_header` / `_title` / `_subtitle` / `_status_dot` | 存在 |
| `sheet_plugin_refresh_btn` / `sheet_plugin_open_full_btn` | 存在 |
| `sheet_plugin_tab_scroll` / `_tab_chips` / `_tab_chip_0..2` | 存在 |

文本：`OpenCode Go | dsh-opencode-go · v0.5.3 | 账号 | 用量 | 模型 | 用量暂不可用 | 用量服务未激活或未返回可识别结果；稍后重试即可。`

即结构收敛为「头部 + 页签条 + SDUI 卡片」三段，动作行确已不再出现在视图树中。

切到「模型」页签后（`v2-sheet-tab-switch-polished.xml`）：

- `sheet_plugin_tab_chip_2` `checked=true`，`chip_0/1 checked=false`，弹层自动展开为 `[0,476][1080,2296]`（Chip 上移至 `y=360`，高度仍 88 px）；
- `sheet_plugin_progress`、`sheet_plugin_actions_scroll` 继续 absent；
- `sheet_plugin_recycler` 渲染出 **9 个模型卡**（`glm-5.4`、`minimax-m4`、`beam-contributor`、`step-5`、`hy4-flash`、`deepseek-v4.1-flash`、`deepseek-v4-pro`、`glm-5.3` 等）。

### 6.3 复拍证据

| 文件 | 字节 |
|---|---|
| `v2-sheet-open-polished.png` | 121,836 |
| `v2-sheet-open-polished.xml` | 12,287 |
| `v2-sheet-tab-switch-polished.png` | 180,851 |
| `v2-sheet-tab-switch-polished.xml` | 36,477 |

### 6.4 复测时的构建与测试

- 全仓增量构建 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false`：**0 错误 / 6 警告**（均为既有 `CS4014`，新增代码零新增警告），耗时 `00:02:34.22`。
- `tests/DshMobile.Agent.Tests`：**572/572 全通过**。

### 6.5 如实说明

- 打磨后的「展开态」截图 `v2-sheet-open-polished.png` 里 recycler 仍为半展开高度 `[0,1856][1080,2132]`，而「模型」页签截图弹层已撑到 `[0,476][1080,2296]`；两张图**不是同一高度状态**，若需严格同高对比需先固定 sheet 高度再复拍。
- 本轮仍只使用 `dsh-opencode-go` 单插件，V3 多插件结论不变（见 §3、§4）。
