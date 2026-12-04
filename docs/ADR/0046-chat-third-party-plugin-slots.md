# ADR-0046：对话界面第三方插件受控原生扩展槽（Chat Plugin Slots）

- **状态**：已接受，阶段 1–2（含溢出入口闭环与全仓 4 个托管测试套件）已完成（实验性、默认开启，可由开发者选项手动关闭）。**2026-12-03 [ADR-0048](0048-native-plugin-panel-general-availability.md) 把开关从共用的 `exp_plugin_sdui_enabled` 独立为 `chat_plugin_slots_enabled`（`UiPrefs.ChatPluginSlotsEnabled`）。****部分已验（真机，Xiaomi M2007J1SC / LineageOS / Android 17）：T1 / T2a / T2b / T2c / T4 通过**——默认关闭零回归、冷启动直入对话页自动加载真实 `chatSlots`、胶囊显示真实 RPC 格式化值、`ExtraInitialTab` 落到非首 Tab、`slash_command` 只填充不发送、关闭开关回退且无崩溃。**T3（`+N 更多` 溢出弹窗）、时间线工具富卡片、远程 SSH 隔离、深色/横屏/大字体/断网陈旧态及 Honor PTP-AN10 未真机验收**（2026-12-02；报告：[2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)）。**2026-12-03 补充修订（默认开启 + 内置只读回退，Xiaomi M2007J1SC / Android 17 真机 R1–R4 已验）**：① `chat_plugin_slots_enabled` **默认改为开启**；`UiPrefs.ChatPluginSlotsEnabled` 读取时若发现旧键 `exp_plugin_sdui_enabled` 只做删除清理、**不再迁移其旧关闭态**，避免升级用户被历史关闭状态长期压制。开发者选项仍保留手动关闭，关闭后清空快照、行为与 T1/T4 一致。② 新增 `BuiltinPluginSduiCatalog` 作为**受控只读回退**：仅对宿主已知的 `dsh-opencode-go`，在无 Live 文档、无版本化缓存、无包内 `dshmobile.sdui.json` 时于内存中构造一份最小文档（用量/模型两页签、2 状态胶囊、2 托盘动作、不声明显式工具渲染器）。它绝不写入 `sdui-cache/`、不冒充作者清单、不触发 describe/派生/安装探测，且仍先过 `PluginSduiValidator`（含 C1–C8 与 `chatSlots` 约束）；包内清单格式/大小非法时继续 fail-closed，**不**用内置文档掩盖作者错误。③ 托管与真机验证（2026-12-03）：全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（增量构建）；四套件 `Core 309`、`Runtime 1171`（`1168` 通过 / `3` 既有环境跳过）、`Application 208`、`Agent 564` **全部 0 失败**；`node tooling/run-node-tests.mjs tests/guest` **74 通过 / 0 失败**；真机（`4bf97d61`，报告：[2026-12-03-M2007J1SC-A17-sdui-ime-and-chat-slots.md](../migration/parity/2026-12-03-M2007J1SC-A17-sdui-ime-and-chat-slots.md)）通过 R1 默认开启 + `dsh-opencode-go` 内置回退显示（零 `plugin_inventory` 循环）、R2 托盘直达 Live 面板「模型」页签、R3 `PluginSduiFormDialog` 真实 IME 弹出（`mInputShown=true`、无 `ALT_FOCUSABLE_IM`）、R4 开发者开关关闭回退与恢复且 0 崩溃；未覆盖：实网带百分比数值胶囊、配置单字段弹窗、T3 溢出弹窗、工具富卡片、远程 SSH 与 Honor PTP-AN10。
- **关联**：[ADR-0033](0033-native-agent-client.md)（纯原生客户端、全仓零业务 WebView）、[ADR-0034](0034-plugin-detail-settings-and-webui-compat.md)（`dsh.client` 页面扩展、官方 `settings/*` 与完整 WebUI 兼容模式）、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)（浏览器兜底）、[ADR-0037](0037-experimental-native-plugin-sdui.md)（SDUI 文档、全 XML 静态槽位与安全红线）、[ADR-0038](0038-llm-free-sdui-derivation.md)（零模型派生、Tier 分级、缓存与失败话术）、[ADR-0043](0043-ondemand-query-for-tier-two-endpoints.md)（手动源、`autoLoad` 与 fail-closed 校验）、[ADR-0021](0021-product-ui-material3.md)（Material 3）
- **依据**：`PluginSduiModels.SduiChatSlotsSpec` / `SduiChatStatusPillSpec` / `SduiChatComposerActionSpec` / `SduiChatToolRendererSpec`、`PluginSduiJsonContext`（源生成、camelCase）、`PluginSduiValidator`（C1–C8 与 `MaxChat*` 常量）、`ChatPluginSlotService`、`ChatPluginPanelEntry` / `ChatPluginSlotsSnapshot.PanelEntries`（溢出面板入口快照）、`ChatFragment.ShowPluginPanelPicker`（`+N 更多` 弹窗）、`PluginSduiStore.LoadAsync`、`PluginSduiEvaluator`（`ResolvePath` / `FormatValue` / `EvaluateCondition` / `MaterializeTemplate`）、`IPluginExtensionGateway.InvokePluginRpcAsync`、`PluginRpcEndpointValidator`、`SecretRedactor`、`fragment_chat.xml`、`item_chat_tool_call.xml`、`Stream6000`（`TranscriptPerfGateTests`）、`PluginsViewModel.AllEntries`、`PluginSduiStore.HasCachedDocuments()`、`AgentConnectionScope.RefreshChatPluginSlotsCoreAsync` / `RefreshLocalPluginInventoryOnceAsync`（真机 Bug 1–3 修复）；真机报告：[2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)
- **实施路径**：
  - **阶段 1（已完成）**：ADR 与本文件登记；模型与 `PluginSduiJsonContext`；Validator C1–C8；`ChatPluginSlotService` 聚合/刷新/工具卡片；托管测试与构建门禁。**不接聊天 UI**，开关关闭时产品行为不变。
  - **阶段 2（已完成，阶段 3 部分执行）**：`fragment_chat.xml` 预置静态胶囊槽（3+1，`chat_plugin_pills_bar` / `chat_plugin_pill_0..2` / `chat_plugin_pill_more`）与快捷托盘动作槽（4，`chat_tray_plugin_row` / `chat_tray_plugin_action_0..3`）、时间线工具卡布局 `item_chat_plugin_tool_card.xml`；`ChatFragment` 与 `ChatTimelineAdapter` 只做索引绑定与可见性切换，零动态造控件；`ChatPluginSlots.StateChanged` 切回主线程收敛 UI，`OnResume` 触发受开关与冷却约束的懒刷新。精确行为：`PluginSduiActivity.ExtraInitialTab` **仅在首次文档加载时应用一次**（`Interlocked` 保证），之后完全尊重用户手动切换；`slash_command` 仅将命令文本填入输入框、请求焦点并把光标置末尾，**不自动发送**；远程 SSH 会话（`_isRemote == true`）严格隔离，**不订阅、不刷新、不展示**本地第三方插件槽位与工具富卡片；`ChatTimelineProjector.Project` 仅对 `Phase == ToolPhase.Completed && !IsError` 的工具调用生成 `PluginToolCardTimelineItem`，并紧跟对应 `ToolGroupTimelineItem` 之后。**溢出入口闭环**：快照新增不可变 `PanelEntries`（`ChatPluginPanelEntry`），按 `PackageName` 的 `StringComparer.Ordinal` 确定性顺序聚合**全部未被隐藏**的状态胶囊（含超出 `MaxDisplayedStatusPills` 被截断的第 4+ 项）与快捷托盘动作引用到的插件，按 `(PackageName, PluginVersion)` 去重（胶囊优先提供标签/页签；`VisibleWhen == false` 的隐藏胶囊不进入入口，但其插件若还有其它可见胶囊或托盘动作则保留），点击 `+N 更多` 时优先消费该列表，可直接选择并打开任意溢出插件面板。**真机部分验收（2026-12-02）**：T1/T2a/T2b/T2c/T4 通过，T3（`+N 更多` 溢出弹窗）、工具富卡片等未覆盖，详见[真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)。

---

## 背景

### 官方 `dsh.client` 对话扩展是 React DOM

上游插件的页面扩展（`dsh.client`）通过官方 WebApp 的 `modules` / `slots` 向对话界面注入 React 组件、DOM 节点与插件自带 CSS。它依赖浏览器运行时、官方前端包与任意插件代码，**无法在零 WebView、零 JS 引擎的原生客户端里执行**。

ADR-0034 / 0036 已给出“要保真就走浏览器”的出口；但对“只想在聊天页看到一行额度、点一下打开插件面板”的高频诉求，为此重启 DSH 并离开 App 明显过重。

### 纯原生客户端的三条硬约束

1. **零 WebView / 零 JS 引擎**（`NoBusinessWebViewGateTests`）：不能加载插件前端，也不能执行插件提供的脚本或表达式。
2. **全 XML 静态 UI**（`XmlFirstUiGateTests`）：宿主只认识预置布局与受控字段，不按插件文档动态 `inflate` 控件、不解释布局指令。
3. **不拖慢聊天主路径**：`TranscriptReducer` / `CoalescingPublisher` 与 `Stream6000` 计数器门禁锁定了流式渲染的增量边界；对话插件槽不得在 reducer、发布器或每次 token/行更新中同步发起 RPC、解析大 JSON 或改布局。

### 现状缺口

- 原生面板（ADR-0037 / 0038）只在插件详情页打开；聊天页看不到任何第三方状态。
- 想知道额度/配额只能离开会话、进插件页、再开面板；工具调用结果只有统一的原生工具行，无法按工具名展示少量结构化字段。
- 没有“受控的对话扩展”契约：直接开放 React/DOM 触碰红线，完全不做则第三方插件在聊天页永久缺席。

因此需要一层**作者声明、宿主聚合、失败静默**的受控槽位：插件只声明“展示什么、绑定哪个已有数据源、点击去哪里”，宿主只做校验、聚合与静态渲染。

---

## 决策

### 1. 向后兼容扩展 SDUI v1 文档（`PluginSduiDocument.ChatSlots`）

在既有 `dshmobile.sdui.json` 文档根新增**可选**属性 `chatSlots`，`schemaVersion` 仍为 `1`：

- 旧文档、旧缓存、旧派生结果没有该属性时，行为与 SDUI v1 **完全一致**；
- `statusPills` / `composerActions` / `toolRenderers` 三个集合相互独立、均可缺省（等价于空）；
- 不新增 ViewType、不新增模板语法、不改变既有 `sources` / `tabs` / `blocks` 的语义；
- 文档仍视为**不可信第三方输入**：`ChatSlots` 的任何一条不合法都会让整份文档 fail-closed，绝不“只渲染合法的那几个槽”。

示例（节选）：

```jsonc
{
  "schemaVersion": 1,
  "pluginPackage": "dsh-opencode-go",
  "pluginVersion": "0.5.2",
  "title": "OpenCode Go",
  "sources": [{
    "id": "usage",
    "kind": "rpc",
    "endpoint": "opencodeGoUsage/read",
    "autoLoad": true
  }],
  "tabs": [{
    "id": "usage",
    "label": "用量",
    "blocks": [{ "type": "status_banner", "title": "只读用量" }]
  }],
  "chatSlots": {
    "statusPills": [{
      "label": "本周额度",
      "valueBind": "sources.usage.weekly.remainingUsd",
      "format": "microCentsUsd",
      "unit": "USD",
      "tone": "info",
      "toneBind": "sources.usage.weekly.tone",
      "refreshIntervalSec": 120,
      "visibleWhen": { "bind": "sources.usage.weekly.visible", "notEmpty": true },
      "tabId": "usage"
    }],
    "composerActions": [{
      "id": "open-usage",
      "label": "查看用量",
      "kind": "open_panel",
      "tabId": "usage"
    }],
    "toolRenderers": [{
      "toolNamePattern": "opencode_*",
      "title": "OpenCode 工具",
      "items": [
        { "label": "模型", "valueBind": "result.model" },
        { "label": "耗时", "valueBind": "result.durationMs", "format": "number", "unit": "ms" }
      ],
      "percentBind": "result.progress",
      "statusBind": "result.status"
    }]
  }
}
```

#### 1.1 `StatusPill`（状态胶囊）

只读展示，单插件最多 3 个；由聚合层决定最终展示哪 3 个。

| 字段 | 类型 | 约束 |
|---|---|---|
| `label` | string | 去空白后 1..24 字符；禁止控制字符；同一数据源下不得重复 |
| `valueBind` | string | 必须是 `sources.<sourceId>.<path>`；`<sourceId>` 必须存在于本文档 `sources[]`，且 `kind == "rpc"`、`autoLoad == true` |
| `format` | string? | 受控白名单：`plain` / `number` / `microCentsUsd` / `relativeTime` |
| `unit` | string? | 去空白后 ≤16 字符；禁止控制字符；仅拼在数值文本后 |
| `tone` | string? | 受控白名单：`info` / `success` / `warn` / `danger` / `neutral` |
| `toneBind` | string? | 必须是同一数据源下的 `sources.<sourceId>.<path>`；取值命中白名单才生效，否则回落 `tone` / `info` |
| `refreshIntervalSec` | int? | 可选；存在时**必须 ≥60**；缺省按 **120** 秒处理 |
| `visibleWhen` | object? | 既有 `SduiCondition`；`bind` 必须是同一数据源下的 `sources.<sourceId>.<path>`；为 false 时胶囊隐藏 |
| `tabId` | string? | 可选；存在时 ≤64、无控制字符、必须命中本文档 `tabs[].id`；点击后打开插件面板并切到该 Tab |

- **不引入 `sourceId` 字段**：数据源一律从 `valueBind` 前缀解析，避免同一胶囊出现两个互相矛盾的数据源声明。
- `ToneBind` / `VisibleWhen.bind` 只能在同一数据源内取值，**禁止跨源拼装**。
- 胶囊取值在运行时经 `PluginSduiEvaluator.FormatValue` 格式化后，仍要过 `SecretRedactor.RedactAndTruncate` 并限长 64 字符。

#### 1.2 `ComposerActions`（快捷托盘动作）

单插件最多 2 个；全局最多展示 4 个。只允许两种不会把任意 RPC/写操作暴露给聊天页的动作。

| 字段 | 类型 | 约束 |
|---|---|---|
| `id` | string | 去空白后 1..32；仅 `[A-Za-z0-9_.-]` 且首字符为字母/数字；单插件内唯一 |
| `label` | string | 去空白后 1..20；禁止控制字符 |
| `kind` | string | 仅 `open_panel` / `slash_command` |
| `command` | string? | `slash_command` 必填：以 `/` 开头、至少 2 字符、≤120、禁止控制字符；`open_panel` 必须为空 |
| `tabId` | string? | 仅 `open_panel` 可选；存在时 ≤64、无控制字符、必须命中 `tabs[].id`；`slash_command` 禁止携带 |

- `open_panel` 打开的是**本插件自己的**原生面板（ADR-0037），不打开浏览器、不打开任意 URL。
- `slash_command` 只把命令文本送入既有原生斜杠命令入口；命令是否存在、是否可执行由该入口按既有规则再校验，插件不能借此调用任意 RPC。
- 托盘按钮文案、图标一律由宿主静态资源提供，**不接受插件图标/颜色/布局**。

#### 1.3 `ToolRenderers`（时间线工具富卡片）

单插件最多 4 个；按工具名把结果 JSON 对象中的少量字段映射为静态行、进度与状态文本。**不改变工具调用的执行与审批**，只影响已产生结果的时间线展示。

| 字段 | 类型 | 约束 |
|---|---|---|
| `toolNamePattern` | string | 去空白后 1..80；禁止空白/控制字符；仅精确工具名或**单一尾部** `前缀*`（前缀至少 1 字符、星号在末尾且唯一）；**拒绝纯 `*`**；同一文档内不得重复 |
| `title` | string | 去空白后 1..40；禁止控制字符 |
| `items` | array | 1..6 个 `SduiMetricOrKvItem`；每项 `label` 1..24、`unit` ≤16、`format` 白名单；**所有 `valueBind` 必须是 `result.*`** |
| `percentBind` | string? | 可选；存在时必须是 `result.*`；数值/数字字符串按 0..100 夹取后展示 |
| `statusBind` | string? | 可选；存在时必须是 `result.*`；格式化后限长 40 |

- 匹配优先级：**精确名优先于前缀**；多个前缀同时命中时取最长前缀；仍相同则按包名字典序（见决策 3）。
- 绑定根仅 `result`，不读取 `sources` / `ui` / `form`，避免工具卡片间接读取配置或界面状态。
- 富卡片只在**结果已经是 JSON 对象**时生效；非 JSON、非对象、无任何有效行/百分比/状态时返回空，宿主静默回退原工具行。

### 2. fail-closed 校验规则（C1–C8）

以下规则由 `PluginSduiValidator` 在文档载入/派生后执行。**只在文档显式声明 `chatSlots` 时进入**；任意一条不满足即整份文档无效（不会渲染半个槽位），错误走既有 `plugin_sdui.derive_invalid` 展示。

| 编号 | 规则 |
|---|---|
| **C1** | **结构与单插件预算**：`statusPills ≤3`、`composerActions ≤2`、`toolRenderers ≤4`，且三项总数 ≤9；三个集合允许缺省（等价于空），但集合内出现 `null` 元素即拒绝。旧文档没有 `ChatSlots` 时不执行 C1–C8。 |
| **C2** | **状态胶囊数据源引用**：`valueBind` 必须是至少三段的 `sources.<id>.<path>`；`<id>` 必须命中 `sources[]`，且该源 `kind == "rpc"`、`autoLoad == true`。`toneBind` 与 `visibleWhen.bind` 若存在，必须与 `valueBind` 引用**同一数据源**。引用不存在源、`kind = settings`、`autoLoad = false` 的手动源或 `result.*` 一律拒绝。 |
| **C3** | **状态胶囊展示字段**：`label` 去空白后 1..24、禁止控制字符；`format` 命中 `plain/number/microCentsUsd/relativeTime`；`unit` 去空白后 ≤16、禁止控制字符；`tone` 命中 `info/success/warn/danger/neutral`；`refreshIntervalSec` 若存在必须 ≥60（缺省由聚合层按 120 处理）；`tabId` 去空白后 ≤64、无控制字符且必须命中 `tabs[].id`。 |
| **C4** | **快捷动作数量、ID 与 `Kind`**：单插件 ≤2；`id` 去空白后 1..32、匹配 `^[A-Za-z0-9][A-Za-z0-9_.-]*$`、单插件内唯一；`label` 去空白后 1..20、无控制字符；`kind` 只允许 `open_panel` / `slash_command`，其他值一律拒绝。 |
| **C5** | **`slash_command` / `open_panel` 字段互斥**：`open_panel` 的 `command` 必须为空，`tabId` 可选但必须命中 `tabs[].id`；`slash_command` 必须提供 `command`（以 `/` 开头、至少 2 字符、≤120、无控制字符），且 **禁止** `tabId`。 |
| **C6** | **工具渲染器数量与 `ToolNamePattern`**：单插件 ≤4；模式去空白后 1..80、无空白/控制字符，仅精确名或单一尾部 `前缀*`（前缀非空），纯 `*`、`*前缀`、中间/多个星号一律拒绝；同一文档内模式不得重复；`title` 去空白后 1..40、无控制字符；`items` 数量必须为 1..6。 |
| **C7** | **工具渲染器 `Items` 与 `result.*`**：`items` 内不得有空元素；每项 `label` 去空白后 1..24、无控制字符，`unit` 去空白后 ≤16、无控制字符，`format` 命中白名单；每项 `valueBind` 必须是带路径的 `result.*`（不能只有 `result`）。 |
| **C8** | **可选绑定、唯一性与总体 fail-closed**：`percentBind` / `statusBind` 若存在必须是 `result.*`；同一插件内 `(状态胶囊数据源, label)` 不得重复；动作 `id` 与工具模式在 C4/C6 已要求唯一；三项总数 ≤9；所有声明字段的长度、字符与绑定路径必须可证明合法。任何无法证明合法的字段、重复项或越界项都拒绝整份文档，不做“跳过该项、保留其余”。 |

补充：

1. **旧文档零影响**：没有 `chatSlots` 时不执行 C1–C8，旧缓存（含 `deriverVersion` 缺失）照常可用。
2. **整份拒绝**：`ChatSlots` 的局部错误会连带禁用该插件的原生面板，这是刻意的 fail-closed——作者修文档，而不是让宿主猜测意图。
3. **重复与冲突**：胶囊按 `(sourceId, label)` 去重、动作 `id` 插件内唯一、工具模式文档内唯一；跨插件冲突由聚合层按确定性顺序裁剪，不在校验器里静默合并。
4. **数值边界**：长度按 `Trim()` 后计算；`refreshIntervalSec` 不接受 0/负数；百分比只接受数字或可解析的数字字符串，其余静默无进度条。

### 3. 托管层聚合协调器 `ChatPluginSlotService`

新增 `DshMobile.Agent.Sdui.ChatPluginSlotService`，作为聊天页与插件文档之间的**唯一聚合层**；聊天 UI 不直接读插件包、不直接调 RPC。

#### 3.1 输入与来源边界

- 输入是 `PluginEntryView` 列表；只消费 `Enabled`、非 `IsTrimmedByNativeMode`、包名通过 `PluginPackageValidator` 的插件，按**包名字典序 + 文档内声明顺序**确定性排序。
- 已启用条目缺少版本号、且 `sdui-cache/` 已有缓存时，先补拉一次本地清单拿真实版本（版本为空会导致缓存键 `sdui-cache/<pkg>@<ver>.json` 匹配失败）；补拉失败静默，交由既有诊断展示（2026-12-03 补充）。
- 文档优先来自 `PluginSduiStore.LoadAsync`：即**已落盘的版本化缓存**或**包内置 `dshmobile.sdui.json`**。
- **受控内置回退（2026-12-03 补充）**：两者都缺失、且诊断不是包内清单格式/大小非法时，`ChatPluginSlotService` 回退 `BuiltinPluginSduiCatalog`——目前仅对宿主内置登记的 `dsh-opencode-go` 返回一份**内存只读文档**。内置文档不落盘、不伪造作者声明、不触发任何 describe/派生/试跑；回退结果同样再跑一次 `PluginSduiValidator`，校验失败或未声明 `chatSlots` 时仍不展示。
- **绝不在聊天页触发 `describe`、派生、试跑或安装探测**。缓存缺失/过期时该插件静默不参与（宿主内置目录已登记的包除外，见上条），直到用户在插件详情页生成文档；聊天页不因“没文档”发起任何网络或模型调用。
- 读到的文档即使 Store 已校验，仍按不可信输入**再跑一次 `PluginSduiValidator.Validate`**；失败只跳过该插件。

#### 3.2 全局配额与确定性

| 常量 | 值 | 说明 |
|---|---|---|
| `MaxDisplayedStatusPills` | 3 | 顶栏最多展示 3 个胶囊；未隐藏但超出 3 个的候选计入 `OverflowPillCount`，UI 显示“+N”，点击弹出快照 `PanelEntries`（按包名确定性排序、按 `(PackageName, PluginVersion)` 去重、含全部未隐藏胶囊与托盘动作入口） |
| `MaxComposerActions` | 4 | 托盘最多 4 个动作，按确定性顺序取前 4 |
| `DefaultPillRefreshIntervalSec` | 120 | 文档未写 `refreshIntervalSec` 时的冷却 |
| `MaxPillValueLength` | 64 | 胶囊展示值上限 |
| `MaxToolOutputCharacters` | 256 KiB | 超过即不解析，直接回退原工具行 |

- 胶囊候选与动作均按上述排序裁剪；不因插件“更重要”而插队，也不读取插件自报优先级。
- 溢出入口只聚合快照 `PanelEntries` 中已有的面板跳转（包名、版本、标签、可选 Tab），不读取额外字段、不动态查询插件，避免把聊天顶栏做成第二个插件页；`PanelEntries` 覆盖全部未隐藏胶囊（含第 4+ 溢出项）与托盘动作引用到的插件。

#### 3.3 刷新、超时与失败语义

- `RefreshDescriptorsAsync` 在聊天页可见、插件清单变化或用户手动刷新时调用；内部串行化，重复调用不会并发扫描插件包。
- `RefreshStatusPillsAsync` 只刷新**到期**胶囊（至多 3 个），冷却为 `max(60, refreshIntervalSec ?? 120)` 秒；`force` 仅用于用户显式刷新。
- **单源 RPC 超时 4 秒**；全局并发上限 **2**（`SemaphoreSlim(2,2)`）；不在服务内注册定时器，不后台轮询不可见页面。
- 失败语义：超时、网络错误、非 OK、空值一律**静默**——保留上一次值并标 `IsStale`，无历史值时展示空值；不弹 Toast、不写错误横幅、不向聊天主流程抛异常。
- `visibleWhen` 为 false 时标记隐藏并跳过展示，隐藏项既不占展示槽、也不计入 `OverflowPillCount`；后续可见候选补位，条件恢复为 true 后重新参与刷新。
- 开关关闭（含读取开关抛异常）时，服务在下一次读取/刷新中清空候选、运行时值与工具渲染器，发布 `Disabled` 快照；阶段 2 已实现：`ChatFragment` 订阅 `StateChanged`，开关由开切关时重绘时间线以回退富卡片，并在 `OnResume` 触发受冷却约束的懒刷新，避免保留旧 UI。开关只在运行时读取，**不落盘、不改变权限/审批**。

#### 3.4 时间线工具富卡片

- `TryRenderToolCard(toolName, rawOutput)` 是**纯内存、无 I/O、无 RPC** 的同步方法，可在时间线绑定阶段调用；未启用、无匹配渲染器、输出为空或超过 256 KiB 时立即返回 `null`。
- 仅接受 **JSON 对象**根；解析失败、根不是对象、或没有任何有效行/百分比/状态文本时返回 `null`，宿主**静默回退原工具行**，不显示“渲染失败”。
- 每个展示值都经 `SecretRedactor.RedactAndTruncate`；行标签也脱敏；原始输出与解析结果**不写日志、不进快照**。
- 匹配规则见 1.3（精确优先、最长前缀、确定性次序）；同一工具只产出一种卡片。
- 阶段 2 已接入时间线：`ChatTimelineProjector.Project` 仅在显式传入 `tryRenderToolCard` 时，对同一工具分组内 `Phase == Completed && !IsError` 的调用追加 `PluginToolCardTimelineItem`；`ChatTimelineAdapter` 复用 `item_chat_plugin_tool_card.xml` 的静态 6 行 / 进度 / 状态槽位绑定，失败或未完成调用不生成卡片。

#### 3.5 快照与线程

- 对外只暴露不可变 `ChatPluginSlotsSnapshot`（`Enabled`、`Pills`、`OverflowPillCount`、`ComposerActions`、单调 `Revision`、`PanelEntries`）；读取无锁，订阅方按引用/值比较。
- `PanelEntries` 为 `IReadOnlyList<ChatPluginPanelEntry>?`：启用快照按 `PackageName`（`StringComparer.Ordinal`）确定性升序、同包再按 `PluginVersion` 升序，按 `(PackageName, PluginVersion)` 去重；`Disabled` 与关闭态为长度 0 的空数组。`SnapshotsEquivalent` 一并比较该列表，避免内容不变时的重复通知。
- `StateChanged` 可能在后台线程触发；宿主自行切主线程，订阅方异常被隔离，不影响聊天。
- 快照只含已脱敏、已限长的展示文本，仅存内存，**不落盘、不进会话日志**。

### 4. 全 XML 静态槽位

聊天页不按文档创建任何控件；阶段 2 已在布局中**预置固定数量的空槽**，由 `ChatFragment` / `ChatTimelineAdapter` 按索引绑定、按可见性隐藏：

- `fragment_chat.xml`：在 `chat_top_banners` 下方预置横向 `chat_plugin_pills_bar`，包含 **3 个胶囊槽**（`chat_plugin_pill_0..2`）**+ 1 个溢出槽**（`chat_plugin_pill_more`，“+N”），默认 `GONE`；在 `chat_composer_tray` 内预置 `chat_tray_plugin_row` 与 **4 个托盘动作槽**（`chat_tray_plugin_action_0..3`，Material 3 OutlinedButton，默认 `GONE`），与既有“图片/斜杠”按钮同排或换行，不动态添加按钮。
- 时间线：新增 `item_chat_plugin_tool_card.xml`，预置 **6 行键值**、1 个 `LinearProgressIndicator`、1 个状态文本；行/进度/状态默认 `GONE`，按渲染结果逐项显示，未使用槽位保持隐藏。
- 胶囊点击与动作点击只做两件事：打开本插件面板（`PluginSduiActivity.ExtraInitialTab` 可直达指定 Tab）或把斜杠命令填入输入框并聚焦；**不执行插件自定义回调、不自动发送命令**。
- 溢出胶囊“+N”点击弹出快照 `PanelEntries` 列表（含被截断的第 4+ 个插件，按包名确定性排序并去重），选择后直达对应插件面板；不新增跨插件编排能力。
- 零 `inflate`、零 `RecyclerView` 嵌套、零动态主题/图标；颜色只用 Material 3 语义色（`tone` 映射到既有 color role）。

### 5. 开关与生命周期

- 复用 `UiPrefs.ExperimentalPluginSduiEnabled`（键 `exp_plugin_sdui_enabled`，默认 `false`），不新增第二个实验开关。
- 关闭时：聊天页不显示胶囊/动作/富卡片，服务清空快照；已生成缓存与插件文档**保留**，与 ADR-0037 一致。
- 打开时：聊天页首次可见才懒加载文档与到期胶囊（`OnResume` 触发一次受冷却约束的刷新）；冷启动不阻塞首帧，不等待任何插件 RPC。
- 远程 SSH 会话（`_isRemote`）**隔离不展示**本地插件槽：不订阅 `StateChanged`、不显示胶囊/动作、不投影富卡片，也不触发本地插件槽刷新。

---

## 安全与红线

1. **零业务 WebView / 零 JS**：`ChatSlots` 不包含、也不接受 HTML、脚本、CSS、Canvas 指令；宿主不执行插件代码，不做通用表达式求值。
2. **文档不可信**：C1–C8 全量校验 + 服务侧二次校验；任一失败整份拒绝；坏文档只影响该插件，不影响聊天与其它插件。
3. **RPC 白名单**：胶囊数据源仍走 `PluginRpcEndpointValidator`，两段式、非核心保留命名空间；`sduiDescribe` / `settings` / `session` 等不可达。服务不调用 `describe`、不派生、不试跑。
4. **不产生写操作**：托盘动作只有 `open_panel` 与 `slash_command`；不暴露任意 RPC、表单提交或配置写入；斜杠命令由既有入口再校验。
5. **密钥与隐私**：胶囊值、卡片标题/行/状态全部经 `SecretRedactor` 并限长；原始 RPC 响应、工具输出、解析树不入日志、不入快照、不落盘；日志只记录插件数/槽位数等计数。
6. **聊天主路径隔离**：聚合与刷新是异步、可取消、失败静默的旁路；工具卡片是纯内存同步解析且有大输入上限；reducer、发布器、每次 token 更新都不新增 RPC/解析/布局工作，`Stream6000` 计数器门禁不放宽。
7. **配额即防滥用**：单插件 3/2/4、全局 3/4 的硬上限，防止单个插件挤占聊天顶栏或把对话页变成插件轮询通道（冷却 ≥60 秒）。
8. **不伪造成功**：面板不存在、Tab 不存在、命令不可用时按既有入口如实报错；不展示假的胶囊值，不用缓存值冒充最新值（陈旧态由 UI 标注）。

---

## 后果与权衡

### 正面

- 聊天页获得**零 WebView、零模型**的第三方状态/动作/工具展示；高频信息不必离开会话。
- 完全向后兼容：旧文档、旧缓存、未声明 `chatSlots` 的插件行为不变。
- 表达力被刻意限制在“只读摘要 + 两个安全动作 + 结果字段映射”，实现与审计成本可控。
- 复用既有 Validator / Evaluator / Store / 网关与 `SecretRedactor`，没有第二套契约或第二套脱敏。
- 失败静默 + 冷却 + 并发上限，使插件故障不会拖慢或打断消息流。

### 负面（如实标注）

1. **表达力有限**：不能复刻插件 Web 端的图表、品牌样式、交互式表单；复杂信息仍要打开原生面板或浏览器。
2. **只覆盖“已有文档”的插件**：没有缓存/包内置清单的插件在聊天页不出现；用户需先在插件详情页生成文档。**2026-12-03 补充**：该限制对 `dsh-opencode-go` 放宽为「宿主内置只读回退」，其余插件仍按原限制——回退是宿主代码里的显式白名单，不是通用兜底，也不改变作者文档的优先级。
3. **全局配额会饿死后面的插件**：按包名字典序裁剪，排序靠后的插件可能长期拿不到胶囊/动作名额。
4. **轮询成本**：最多 3 个源、每源 ≥60 秒一次；虽有限，但仍是后台网络与电量开销，弱网下可能长期陈旧。
5. **协议不区分读写**：`PluginRpcEndpointValidator` 只做命名空间/形状校验，无法判断某个扩展端点是否只读；作者把写端点标成 `autoLoad` 属于文档违约，平台目前只能依赖作者与派生器的“只读”约定。
6. **工具卡片只认 JSON 对象**：文本输出、数组根、嵌套过深或字段缺失时只能回退原工具行；不同插件的字段命名无法统一。
7. **整份拒绝的连带效应**：`chatSlots` 写错会让该插件的原生面板一起失效，作者调试成本上升。
8. **真机覆盖不完整**：T1/T2a/T2b/T2c/T4 已在 Xiaomi M2007J1SC / LineageOS / Android 17 验收（2026-12-02）；T3（`+N 更多` 溢出弹窗）、时间线工具富卡片、远程 SSH 隔离、深色/横屏/大字体/断网陈旧态与 Honor PTP-AN10 仍未真机验收，进程重建后的表现亦未单独复测。

---

## 明确不做

- **不做插件自定义 JS / Canvas / 自绘视图**，不做 HTML/CSS 注入，不做通用表达式或模板语言。
- **不做实时流式改写聊天布局**：不在 token/行更新中重排气泡、插入卡片或改写消息内容；工具卡片只作用于已结算结果。
- **不做未激活插件自动探测**：不在聊天页触发 describe、派生、安装检查或后台扫描；没有文档就不展示（`BuiltinPluginSduiCatalog` 的宿主内置只读回退只覆盖代码内登记的包，不探测、不联网，见 §3.1）。
- **不开放任意 RPC / 写操作 / 表单**：托盘只有 `open_panel` 与 `slash_command` 两种动作；胶囊只读。
- **不做跨插件编排**：不支持一个插件引用另一个插件的源、Tab 或面板，不支持嵌套槽位。
- **不做插件品牌化视觉**：不接受插件图标、颜色、字体、圆角或布局参数；一律 Material 3 语义样式。
- **不做胶囊历史持久化**：重启后从空值开始，首次刷新前显示空/陈旧态；不把展示值写入磁盘。
- **不做聊天页的插件设置编辑**：配置仍走插件详情页 / 面板既有路径。

---

## 验证

### 托管测试与构建门禁（阶段 1–2 证据；阶段 3 真机部分执行）

- **阶段 2–3 构建与门禁实测（2026-12-01，Windows 桌面，完整访问权限）**：`dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **成功：0 错误 / 0 警告，全部 12 个项目**（含 `DshMobile.Android` APK 打包与 4 个托管测试项目；本轮为增量构建，未触发重新编译，因此既有分析器警告未复现，不代表旧警告被修复）。

- **Bug 1–3 修复后最终回归（2026-12-02，Windows 桌面，完整访问权限）**：`dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false --no-restore` **成功：0 错误 / 98 警告**（全量重编，既有分析器/可空性警告复现，无新增错误）。

- **四个托管测试套件（全部 `--no-build`，0 失败）**：

| 套件 | 通过 | 失败 | 跳过 | 总计 |
|---|---|---|---|---|
| `tests/DshMobile.Core.Tests` | 262 | 0 | 0 | 262 |
| `tests/DshMobile.Runtime.Tests` | 1128 | 0 | 3 | 1131 |
| `tests/DshMobile.Application.Tests` | 189 | 0 | 0 | 189 |
| `tests/DshMobile.Agent.Tests` | 440 | 0 | 0 | 440 |
| **合计** | **2019** | **0** | **3** | **2022** |

  `DshMobile.Runtime.Tests` 的 3 个跳过为既有环境用例（`XdgUserDirShimTests`×2、`RemoteSshOpenSshTests`×1），非本次改动。`DshMobile.Agent.Tests` 440 例中，ADR-0046 专项 **49 例**（`ChatPluginSlotServiceTests` 17 例，含 3 例 `PanelEntries` 溢出闭环；`ChatPluginSlotValidatorTests` 32 例），Bug 1–3 回归 **3 例**（`AllEntries_RemainsUnfiltered_WhenSearchAndFilterModeHideEveryVisibleEntry` 1 例、`PluginSduiStore.HasCachedDocuments()` 2 例），门禁用例 `XmlFirstUiGateTests` **3/3**、`NoBusinessWebViewGateTests` **4/4**、`TrimAndSerializationGateTests` **3/3**、`ArchitectureBoundaryTests` **3/3**，`TranscriptPerfGateTests` / `Stream6000` 随全量套件全绿。上述门禁均位于 `DshMobile.Agent.Tests`，无跨项目分布。**真机部分验收：T1/T2a/T2b/T2c/T4 通过；T3、工具富卡片等未覆盖**。

- **沙箱注意（如实记录）**：workspace-write 文件沙箱下，Android SDK 探测 AAPT2 需进程管道，会误报 `XA0111`；测试主机创建命名管道也会被拒绝。上述结果均在 Windows 完整访问权限下取得，属沙箱限制而非代码失败。

- **`ChatTimelineProjector` 测试边界**：该类型位于 `DshMobile.Android`（`internal static`），受 `ArchitectureBoundaryTests` 的跨层约束，桌面纯托管测试项目（`tests/DshMobile.Agent.Tests` 等）不直接引用 `DshMobile.Android`，因此**未新增桌面单测**；其行为由 Android 侧编译与 `XmlFirstUiGateTests` 布局/静态索引门禁间接约束。

- **Validator**：C1–C8 每条至少一正一反；覆盖 3/2/4 与总数 9 的边界、`autoLoad=false`、`kind=settings`、跨源 `toneBind`/`visibleWhen`、`tabId` 不存在、纯 `*`、中间星号、重复模式、`items=0/7`、`result` 根、控制字符、`refreshIntervalSec=59`；旧文档（无 `chatSlots`）全绿。
- **序列化**：`PluginSduiJsonContext` 对 `chatSlots` 的 camelCase 往返与 Full Trim/AOT 源生成注册。
- **Service**：只读已启用且非精简禁用的插件；包名排序与文档内顺序；全局 3/4 裁剪与溢出计数；开关关闭清空；`FakeTimeProvider` 下的 60/120 秒冷却；4 秒超时；并发 ≤2；失败保留旧值并标陈旧、不抛异常；`visibleWhen=false` 隐藏；胶囊/工具值脱敏与限长；非 JSON/非对象/空字段回退 `null`；>256 KiB 跳过；确认**从未**调用派生/describe（用假 Store/假网关断言）。
- **与阶段 1–2 旧记录的关系**：本 ADR 早期记录的 `434/434` 与 `0 错误 / 61 个警告` 已被阶段 3 的 `440/440`（`437` + Bug 1–3 回归 3 例）与全仓 `0 错误 / 98 警告（全量重编）` 取代；旧数字仅保留在 `PLUGIN_UI_STATUS.md` 的历史变更记录中，不再作为当前证据。

### 真机（2026-12-02，部分已验）

- 设备 / 构建 / 运行层 / 插件：Xiaomi M2007J1SC / LineageOS / Android 17（API 37）/ arm64-v8a / 非 root（`4bf97d61`）；Debug 旁装包 `io.github.maiji1990.dshmobile.perf`（`0.1.0` / 10000，arm64，`71,791,923` 字节）；运行层 `dsh 0.2.2-rc.5`（`127.0.0.1:3080`）；`dsh-opencode-go@0.5.3`。完整记录见[真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)。
- **T1 默认关闭零回归（通过；改动前证据，2026-12-03 起开关默认开启，需重新取证）**：`chat_plugin_pills_bar` / `chat_plugin_pill_` / `chat_tray_plugin_row` / `chat_tray_plugin_action_` 的 dump 计数均为 0，托盘仅「相册图片 / 斜杠命令」。
- **T2a 冷启动直入对话页（通过）**：未打开插件页即自动 `plugin_inventory`（total `3694 ms`）→ `chat_plugin_slots.descriptors plugins=105 pills=1 actions=2 renderers=1`；`chat_plugin_pill_0` 显示真实 RPC 格式化值 `模型陈旧 · false`。
- **T2b 胶囊点击 + `ExtraInitialTab`（通过）**：进入 `PluginSduiActivity`，第 2 个页签 `opencodeGoModels` 为 `checked=true`（非首 Tab `opencodeGoUsage`），渲染真实 `Models` 列表。
- **T2c 快捷托盘动作（通过）**：显示「模型列表」「帮助命令」；点「帮助命令」仅将 `/help` 填入输入框、不自动发送；点「模型列表」直达 `opencodeGoModels` 页签。
- **T4 关闭开关回退（通过）**：胶囊栏与托盘行计数归 0；logcat 无 `FATAL EXCEPTION` / `UnhandledException`；注入缓存已删除，原 `dsh-opencode-go@0.5.2.json`（MD5 `79957f338de8f3f9e1d6cca6941eadf7`）完整保留。
- **真机实测发现并修复的 3 个 Bug**（修复后重编 APK 复测通过）：1）误用 UI 筛选后的 `Plugins.State.Entries`，搜索/筛选为 0 条时清空槽位 → 新增 `PluginsViewModel.AllEntries`；2）冷启动固定 `includeCliPackages: false`，`Version == null` 命中不了 `sdui-cache/` → 新增 `PluginSduiStore.HasCachedDocuments()` 并按需补拉；3）`NotifyHostStarted()` 未刷新 `CanListPlugins` 且刷新入口提前拦截 → 改为仅排除 `plugins.unsupported`。
- **未覆盖（如实标注）**：T3（`+N 更多` 溢出弹窗，设备仅 1 个带版本号第三方插件，不足 4 个可加载 `chatSlots`，仅托管测试覆盖）；时间线工具富卡片（未配置 LLM 凭据，未真实触发工具调用）；远程 SSH `_isRemote` 隔离；深色 / 横屏 / 大字体 / 断网陈旧态与进程重建；Honor PTP-AN10。飞行模式/断网下“保持旧值并标陈旧、无弹窗、无崩溃、超过 60 秒不产生高频请求”亦未在本轮构造验证。

---

## 实施切片

1. **阶段 1（已完成）**：
   - 1.1 ADR-0046 与 `PLUGIN_UI_STATUS.md` 登记（本文件）；
   - 1.2 模型 + `PluginSduiJsonContext` + Validator C1–C8；
   - 1.3 `ChatPluginSlotService`（聚合、冷却、并发、失败静默、工具卡片）；
   - 1.4 托管测试与构建门禁（不接 UI）。
2. **阶段 2（已完成，阶段 3 部分执行）**：`fragment_chat.xml` 静态槽位（`chat_plugin_pills_bar` / `chat_plugin_pill_0..2` / `chat_plugin_pill_more`、`chat_tray_plugin_row` / `chat_tray_plugin_action_0..3`）、`item_chat_plugin_tool_card.xml`、`ChatFragment` 绑定与开关接线、`ChatTimelineProjector` / `ChatTimelineAdapter` 富卡片接线；`PluginSduiActivity.ExtraInitialTab` 仅首次文档加载生效一次，之后尊重用户切换；`slash_command` 仅填入输入框并聚焦（光标置末尾），不自动发送；远程 `_isRemote` 严格隔离（不订阅、不刷新、不展示本地插件槽与工具富卡片）；`Project` 仅对 `Phase == Completed && !IsError` 的工具调用生成 `PluginToolCardTimelineItem` 并紧跟对应工具组；仍零动态造控件。**溢出入口闭环已完成**：新增 `ChatPluginPanelEntry` 与 `ChatPluginSlotsSnapshot.PanelEntries`，按包名确定性顺序聚合全部未隐藏胶囊（含第 4+ 溢出项）与托盘动作入口并按 `(PackageName, PluginVersion)` 去重，`+N 更多` 优先消费该列表直达任意溢出插件面板；新增 3 例托管测试并完成全仓 12 项目构建与 4 个托管测试套件验证。**真机部分验收（2026-12-02）**：T1/T2a/T2b/T2c/T4 通过，T3 与工具富卡片等未覆盖（见[真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)）。
3. **阶段 3（部分执行，2026-12-02）**：已在 Xiaomi M2007J1SC / LineageOS / Android 17 完成 T1/T2a/T2b/T2c/T4 与冷启动直入复测，并修复真机发现的 3 个 Bug（`PluginsViewModel.AllEntries`、`PluginSduiStore.HasCachedDocuments()`、`AgentConnectionScope` 冷启动补拉）；T3（`+N 更多` 溢出弹窗）、时间线工具富卡片、远程 SSH 隔离、深色/横屏/断网陈旧态与 Honor PTP-AN10 仍未真机验收。证据已回填本 ADR 与 `PLUGIN_UI_STATUS.md`，报告：[2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md](../migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)。

---

## 未决问题

1. **读写分类**：是否为 `PluginRpcEndpointValidator` 增加“只读方法”元数据，从协议层阻断写端点被 `autoLoad`？当前依赖作者/派生器约定，风险已列入负面。
2. **全局配额公平性**：包名字典序是确定但非公平的；是否需要用户置顶/按最近使用排序？当前不做，避免引入第二套偏好。
3. **胶囊溢出**：已在快照 `PanelEntries` 中补充完整可打开面板列表（含第 4+ 溢出胶囊与托盘动作入口，按包名确定性排序、`(PackageName, PluginVersion)` 去重），`+N 更多` 可直接选择并打开任意溢出插件面板；仍不展开更多动态状态值（不在弹窗内二次 RPC/刷新或展示额外字段）。
4. **工具卡片的非 JSON 输出**：是否允许作者声明纯文本模板？当前只做 JSON 对象字段映射，避免引入模板语言。
5. **斜杠命令的所有权**：命令文本由插件声明、由既有入口执行；是否需要按插件白名单限制可调用命令？当前按既有规则，不在本 ADR 扩大。
6. **横屏/平板布局**：4 个托盘动作在窄屏可能换行或挤压输入区，需阶段 3 真机确认。
7. **冷启动空窗**：服务不持久化，进程重建后到首次刷新之间胶囊为空；是否需要“上次值”磁盘缓存？当前不做（避免把插件数据落盘）。

---

## 修订：底栏单胶囊 + 方式 1 原生详情弹层（2026-12-03，**未真机复测**）

- **形态收敛**：删除顶部 3+1 胶囊条（`chat_plugin_pills_bar` / `chat_plugin_pill_0..2` / `chat_plugin_pill_more`）与输入区插件快捷动作行（`chat_tray_plugin_row` / `chat_tray_plugin_action_0..3`）；输入控制行改为单枚静态 `chat_plugin_status_pill`（状态圆点 + 单行摘要 + 独立 `+N` 角标，`+N` 不参与省略号截断，窄屏下按可用宽度动态平衡模型胶囊与摘要上限）。`+` 按钮恢复为只由原生能力（图片 / 斜杠）控制。
- **主插件选择**：底栏摘要直接复用 `ChatPluginSlotService.BuildFooterSummary(snapshot, preferred)`（`danger` > `warn` > 首选包名 > 首个含胶囊插件 > 首个插件），不新增第二套排序。
- **方式 1 详情弹层**：新增 `ChatPluginQuickSheet`（`BottomSheetDialogFragment`，全静态 `sheet_chat_plugin_quick.xml`），提供插件切换条（8 枚静态 Chip + 第 9+ 个走 `MaterialAlertDialogBuilder` 列表）、当前插件头部（圆点语义色 / 标题 / 包名与版本 / 刷新 / 完整面板）、快捷动作条（`slash_command` 经 FragmentResult 回传，仅填输入框并聚焦、绝不自动发送；`open_panel` 在当前文档有该页签时就地切换，否则跳完整面板）、内部页签条与 SDUI 内容区（`PluginSduiAdapter` + `PluginSduiViewModel`）。
- **加载与释放**：弹层加载顺序与 `PluginSduiActivity` 一致（Live SDUI 3 秒探测 → `PluginSduiStore.LoadAsync` → `BuiltinPluginSduiCatalog` 只读回退）；切换插件或 `OnDestroyView` 时取消 `CancellationTokenSource`、解绑事件、`DisposeAsync` 旧 ViewModel 并释放表单弹窗，避免过期异步回调与泄漏。
- **最近选中插件**：新增 `UiPrefs.ChatPluginLastSelectedPackage` / `SetChatPluginLastSelectedPackage`（键 `chat_plugin_last_selected_pkg`）；`AgentConnectionScope` 将其作为 `RefreshStatusPillsAsync(force, preferredPackageName, ct)` 的首选参数，使排序靠后的常用插件不被全局 3 个刷新预算长期饿死。
- **安全不降级**：配置项的编辑 / 单选 / 重置仍由完整面板的既有实现处理（`SecretInputProtection`、`FLAG_SECURE`、IME 窗口标志修复均保留），弹层不复制简化版；所有新界面仍为全静态 XML，零命令式控件构造（`XmlFirstUiGateTests` 通过）。
- **验证状态（2026-12-03 更新，真机部分已被下方 2026-12-04 条目取代）**：全仓 `dotnet build DshMobile.slnx -c Debug` **0 错误 / 6 个既有 CS4014 警告**（新增代码无新增警告）；托管测试 `Agent 572/572`、`Core 309/309`、`Application 208/208` 全部通过（含 `XmlFirstUiGateTests`、`NoBusinessWebViewGateTests`、`TrimAndSerializationGateTests`、`ArchitectureBoundaryTests`、`ChatPluginSlotServiceTests` 等）。**Android 17 真机仍未复测**：底栏单胶囊、弹层插件切换/快捷动作/页签、360dp 窄屏宽度平衡与输入法行为均待真机确认，未通过前不得表述为已验收。原「未决问题 6（窄屏下 4 个托盘动作挤压输入区）」随托盘行删除而失效，改由上述动态宽度平衡覆盖。
- **验证状态（2026-12-04 更新，均已真机取证）**：上述「底栏单胶囊 + `ChatPluginQuickSheet`」形态已在 Xiaomi M2007J1SC / LineageOS（`lineage_cas`）/ Android 17（API 37）/ `arm64-v8a` / 非 root（序列号 `4bf97d61`，旁装 `io.github.maiji1990.dshmobile.perf`，未 `pm clear`）完成真机验收，报告：[2026-12-04-M2007J1SC-A17-chat-plugin-footer-0046.md](../migration/parity/2026-12-04-M2007J1SC-A17-chat-plugin-footer-0046.md)。① **V1 通过**：顶部 `chat_plugin_pills_bar` / `chat_plugin_pill_0` 计数为 0；底栏 `chat_plugin_status_pill` `[635,2210][920,2304]`、圆点 `[657,2247][676,2266]`、文本 `[693,2235][898,2279]`（`"OpenCode Go"`）与 `chat_plus_btn`、`chat_model_pill`（`"deepseek-flash"`）、`chat_send_btn` 水平递增、零重叠、未越界，`chat_send_btn` 未被挤出；`+` 托盘已无 `chat_tray_plugin_row`。② **V2 通过**：弹层 `[0,1353][1080,2340]` 渲染标题/副标题 `dsh-opencode-go · v0.5.3`/圆点/刷新与完整面板按钮/快捷动作条/内部页签（默认选中「用量」）与 SDUI 区块；刷新进入加载态后恢复；「模型」页签在弹层内切换并渲染 10 个真实模型卡；完整面板跳转 `PluginSduiActivity`。③ **V4 通过**：开发者选项关闭开关（`checked=false`）回聊天页胶囊消失、重开（`checked=true`）恢复；`v4-logcat.txt`（2,892,312 字节）中 `UnhandledException` / `NullReferenceException` / `CalledFromWrongThreadException` / `ANR` 均为 0，`FATAL EXCEPTION` 5 次全部来自外部并发 `uiautomator` 抢占 `UiAutomationService`，本应用崩溃数为 0。④ **V3 多插件仍未覆盖**：只读探测确认 `sdui-cache/` 仅 `dsh-opencode-go@0.5.3.json` 且不含 `chatSlots`，全机无任何包自带 `dshmobile.sdui.json`，`BuiltinPluginSduiCatalog` 仅登记 `dsh-opencode-go`，故单插件生效（`TotalPluginCount=1`、`OtherPluginCount=0`）；`+N` 角标、顶部插件切换条与跨插件 `slash_command` 待具备第二方插件或专用夹具后复测。⑤ **其余未覆盖**：带百分比数字的实网胶囊值（未配置真实账号）、`360dp` 极端窄屏/横屏/深色/大字体、时间线工具富卡片、远程 SSH `_isRemote` 隔离、进程重建与断网陈旧态、Honor PTP-AN10。⑥ **视觉打磨（2026-12-04 复拍）**：已完成视觉打磨（过滤与内部页签重复的 `open_panel` 动作、32dp 紧凑 Chip）并复拍复测通过，`Agent.Tests` 572/572 全通过；复拍证据 `v2-sheet-open-polished.png/.xml`、`v2-sheet-tab-switch-polished.png/.xml`（弹层内 `sheet_plugin_actions_scroll` 与 `sheet_plugin_action_0..3` 均为 absent）。
