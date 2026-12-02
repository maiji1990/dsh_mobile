# 真机记录：对话界面第三方插件受控扩展槽（ADR-0046）

- 日期：2026-12-02
- 设备：Xiaomi `M2007J1SC` / LineageOS / Android 17（API 37）/ arm64-v8a / 非 root，序列号 `4bf97d61`
- 构建：Debug 旁装包，`-p:ApplicationId=io.github.maiji1990.dshmobile.perf -p:EmbedAssembliesIntoApk=true -p:RuntimeIdentifiers=android-arm64`
  - `versionName` `0.1.0`（`versionCode` 10000），APK：`src/DshMobile.Android/bin/Debug/net11.0-android/io.github.maiji1990.dshmobile.perf-Signed.apk`（`71,791,923` 字节，构建于 `2026-12-02 07:33:19`，设备 `lastUpdateTime=2026-12-02 07:33:34`；后续 `DshMobile.slnx` 回归构建会刷新 `bin/Debug/net11.0-android/` 默认包产物），本机实测 SHA-256 `e2559d028b7653bec6459c615301887b0dea9f352499f3aaa6cb39851e27fab0`；原记录中的 `android-arm64/…perf-Signed.apk`（`b953426c…`）系 `07:23` 修复 Bug 3 之前的旧产物，已由本条取代
- 运行层：`dsh 0.2.2-rc.5`（本地宿主 Ready，`127.0.0.1:3080`）
- 插件：`dsh-opencode-go` v0.5.3（设备唯一有版本号的已安装第三方插件）
- 开关：设置 → 开发者选项（关于页连点 7 次解锁）→「实验功能：第三方插件原生面板（SDUI）」（键 `exp_plugin_sdui_enabled`，默认关闭）
- 注入测试夹具说明：测试期间向 `files/user-data/.dsh/dshmobile/sdui-cache/dsh-opencode-go@0.5.3.json` 注入带 `chatSlots` 的缓存文档；测试结束已删除该注入文件，原 `dsh-opencode-go@0.5.2.json` 经校验 MD5 `79957f338de8f3f9e1d6cca6941eadf7` 完整保留。

## 1. T1 默认关闭态零回归（`exp_plugin_sdui_enabled = false`）

- `01-chat-default-off.png`、`01b-chat-default-off-tray.png`：聊天页与展开托盘的外观与未接入槽位前一致。
- `uiautomator dump` 检索 `chat_plugin_pills_bar` / `chat_plugin_pill_` / `chat_tray_plugin_row` / `chat_tray_plugin_action_`，出现次数全部为 **0**。
- 托盘仅「相册图片 / 斜杠命令」，无任何第三方插件行。

## 2. 实测发现并修复的 3 个真机 Bug

三个问题均为本轮真机实测先发现，随后改代码、过托管单测并重新编装 APK 复测通过。

1. **Bug 1（搜索/筛选清空插件槽）**：`AgentConnectionScope.RefreshChatPluginSlotsCoreAsync` 误读 UI 筛选后的列表 `Plugins.State.Entries`；当插件目录搜索/筛选结果为 0 条时，对话页插件槽被误清空。修复：新增 `PluginsViewModel.AllEntries`（全量、不受搜索/筛选影响的快照）并改用全量列表；新增单测 `AllEntries_RemainsUnfiltered_WhenSearchAndFilterModeHideEveryVisibleEntry`，并在真机以搜索态复测（槽位保持）。
2. **Bug 2（冷启动直入对话页拿不到缓存）**：`AgentConnectionScope.RefreshLocalPluginInventoryOnceAsync` 固定传 `includeCliPackages: false`，冷启动直入对话页时 `PluginEntryView.Version == null`，无法命中 `sdui-cache/` 的版本化文档。修复：新增 `PluginSduiStore.HasCachedDocuments()`（2 例单测），并按需补拉版本后再刷新槽位。
3. **Bug 3（冷启动不触发补拉）**：`PluginsViewModel.NotifyHostStarted()` 未刷新 `CanListPlugins`，且 `CanRefreshLocalPluginInventory` 提前以 `state.CanListPlugins == false` 拦截，导致主机 Ready 后、用户进入插件页之前永不触发补拉。修复：`NotifyHostStarted()` 同步刷新 `CanListPlugins`，刷新条件改为仅排除 `plugins.unsupported`。

## 3. T2 开启态 + 真实插件 `chatSlots`（冷启动直入对话复测通过）

### 3.1 T2a 顶部胶囊（冷启动，未开插件页）

- 冷启动 `07:34:31` 直入对话页，未打开插件页；宿主自动触发 `plugin_inventory`，分段耗时 `gateway 212 ms` → `bundles 294 ms` → `cli 3123 ms` → `settings 65 ms`，**total `3694 ms`**。
- 随后日志：`chat_plugin_slots.descriptors plugins=105 pills=1 actions=2 renderers=1`（`07:34:54.100`）。
- 顶栏 `chat_plugin_pill_0` 显示真实 RPC 格式化值 **`模型陈旧 · false`**（来自注入文档的 `format` / 数据源绑定，非占位文本）。
- 证据：`02-chat-pills-visible.png`、`02-chat-pills-visible.xml`、`02-coldstart-logcat.txt`。

### 3.2 T2b 胶囊点击 + `ExtraInitialTab`

- 点击 `chat_plugin_pill_0` 跳入 `PluginSduiActivity`。
- 第 2 个页签 `opencodeGoModels` 处于 `checked=true`（非首 Tab `opencodeGoUsage`），说明 `ExtraInitialTab` 直达生效，且并非“总是落到第一个页签”。
- 面板渲染真实 `Models` 列表内容。
- 证据：`03-sdui-initial-tab.png`、`03-sdui-initial-tab.xml`。

### 3.3 T2c 快捷托盘动作

- 展开托盘显示 `chat_tray_plugin_action_0`（「模型列表」）与 `chat_tray_plugin_action_1`（「帮助命令」）。
- 点「帮助命令」：托盘收起，`chat_input` 填入 `/help` 并聚焦，**未自动发送**（输入框仍保留文本，无发送后消息）。
- 清空输入后点「模型列表」：直接进入 `PluginSduiActivity` 的 `opencodeGoModels` 页签。
- 证据：`04-chat-tray-actions.png` / `.xml`、`05-slash-prefilled.png` / `.xml`、`06-sdui-via-models-action.png` / `.xml`。

## 4. T4 关闭开关回退、崩溃检查与沙箱清理

- 关闭「实验功能：第三方插件原生面板（SDUI）」后回到对话页：`chat_plugin_pills_bar` / `chat_plugin_pill_` / `chat_tray_plugin_row` / `chat_tray_plugin_action_` 计数全部为 **0**，顶栏与托盘行彻底隐藏。
- 证据：`07-chat-disabled-off.png`、`07-chat-disabled-off.xml`、`07-disabled-logcat.txt`。
- `logcat` 全量检索无 `FATAL EXCEPTION` / `UnhandledException`。
- `sdui-cache/` 中的注入文件已删除；原 `dsh-opencode-go@0.5.2.json` 保持完整（MD5 `79957f338de8f3f9e1d6cca6941eadf7`）。

## 5. 托管构建与全套单测复跑（Bug 1–3 修复后最终结果）

- `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false --no-restore`：**0 错误**（98 个既有分析器/可空性警告）。
- 四套件全部 `--no-build`、0 失败：

| 套件 | 通过 | 失败 | 跳过 | 总计 |
|---|---|---|---|---|
| `tests/DshMobile.Core.Tests` | 262 | 0 | 0 | 262 |
| `tests/DshMobile.Runtime.Tests` | 1128 | 0 | 3 | 1131 |
| `tests/DshMobile.Application.Tests` | 189 | 0 | 0 | 189 |
| `tests/DshMobile.Agent.Tests` | 440 | 0 | 0 | 440 |
| **合计** | **2019** | **0** | **3** | **2022** |

`Runtime.Tests` 的 3 个跳过为既有环境用例（`XdgUserDirShimTests`×2、`RemoteSshOpenSshTests`×1），非本次改动。

## 6. 截图与证据清单

目录：`artifacts/screenshots/chat-plugin-slots-2026-12-02/`

| 文件 | 用例 | 内容 |
|---|---|---|
| `01-chat-default-off.png` | T1 | 默认关闭态对话页：无胶囊栏、无插件托盘行 |
| `01b-chat-default-off-tray.png` | T1 | 默认关闭态展开托盘：仅「相册图片 / 斜杠命令」 |
| `02-chat-pills-visible.png` / `.xml` / `02-coldstart-logcat.txt` | T2a | 冷启动直入后顶栏 1 个真实值胶囊；logcat 含 `plugins=105 pills=1 actions=2 renderers=1` 与 `plugin_inventory total=3694` |
| `03-sdui-initial-tab.png` / `.xml` | T2b | 胶囊点击进入面板，`opencodeGoModels` 页签 `checked=true` |
| `04-chat-tray-actions.png` / `.xml` | T2c | 托盘「模型列表 / 帮助命令」两个动作 |
| `05-slash-prefilled.png` / `.xml` | T2c | `/help` 已填入输入框、未发送 |
| `06-sdui-via-models-action.png` / `.xml` | T2c | 「模型列表」直达 `opencodeGoModels` 页签 |
| `07-chat-disabled-off.png` / `.xml` / `07-disabled-logcat.txt` | T4 | 关闭开关回退：槽位计数 0、无崩溃 |

补充证据：`04b-chat-tray-actions-again.xml`、`05b-input-cleared.xml`、`06b-back-to-chat.png` / `.xml`、`tray2.xml`、`round1-logcat.txt`（同轮过程日志）。

## 7. 未覆盖 / 限制（如实标注，AGENTS 规则 9）

- **T3 溢出胶囊 `+N 更多` 弹窗未覆盖**：设备当前仅安装 1 个第三方插件 `dsh-opencode-go@0.5.3`（其余 104 个为宿主/内置 Cordis 入口，无版本号与内置 `dshmobile.sdui.json`），不足 4 个可加载 `chatSlots` 的插件；按红线不额外安装破坏性插件，该路径仅由 `ChatPluginSlotServiceTests` 托管单测覆盖。
- **时间线工具富卡片（`PluginToolCardTimelineItem`）未真机覆盖**：设备未配置 LLM 模型凭据，未真实触发插件工具调用生成时间线结果；仅托管单测覆盖 `TryRenderToolCard`。
- **远程 SSH 会话隔离（`_isRemote == true`）未真机覆盖**。
- **深色模式 / 横屏 / 大字体 / 弱网超时陈旧态未真机覆盖**（`PluginSduiViewModel` 的冷启动空窗与陈旧标注亦未单独复测）。
- **Honor PTP-AN10 未真机覆盖**：本轮证据仅来自 Xiaomi M2007J1SC。
- 注入夹具属于测试手段：实际产品路径要求插件自带 `dshmobile.sdui.json` 或在插件详情页派生缓存；本轮未验证真实插件作者清单的首次派生 → 上屏全链路。
