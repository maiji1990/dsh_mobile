# 插件界面与配置：现状与困境（PLUGIN_UI_STATUS）

- **状态**：说明性文档（非 ADR）。记录**已实现事实**、**能力边界**与**待决策项**，不替代任何 ADR，也不宣称未验证的能力可用。
- **最后更新**：2026-12-03（对话插件槽默认开启 + `dsh-opencode-go` 内置只读回退与表单输入法修复，**未真机复测**；此前 2026-12-02：S0 / ADR-0047 首轮真机）
- **适用范围**：插件清单 / 详情 / 官方 `settings/*` 实时配置 / 原生 SDUI 面板 / 浏览器完整 WebUI 四条通路，以及它们共享的契约与渲染底座。
- **维护方式**：代码或 ADR 变更时同步更新；状态列只按证据（真机日志、单测、门禁）填写，见 [§7 证据台账](#7-证据台账)。

> 本文所有"可用/已验"均指文中给出的证据；未列证据的路径一律视为**未验证**（AGENTS.md 规则 5 / 9）。

---

## 0. 一页结论

1. **四条通路都在，但没有一条是默认完整的**：详情配置能配不能看结构、SDUI 面板能看不能覆盖纯设置插件、浏览器能 1:1 但默认关闭且要重启。
2. **表达力断层是根因**：插件前端是任意 React，原生只有"Schema 表单 + 契约派生"，中间的结构化字段、主从编辑、草稿保存三件事都缺。
3. **同一张表单曾有两套容器**（详情卡 + 面板自动挂载的设置页签），能力不对等；2026-12-02 P0 已收敛为「详情页单行入口 + 独立全 XML 配置页」，面板仅保留显式声明的 `settings_bridge`（见 [§6](#6-收敛顺序)；**2026-12-02 真机通过 E1a/E1b/E1c**）。
4. **缺的不是部件，是分工**：三条路各自成立，但"哪种插件走哪条、默认给谁"没有定，于是每个 UI 问题都要临时判断。
5. **聊天页的第三方扩展已定契约并完成上屏接线**：[ADR-0046](ADR/0046-chat-third-party-plugin-slots.md) 定义了受控对话槽位（状态胶囊 / 快捷托盘 / 工具富卡片）；阶段 1 落核心引擎与托管测试，阶段 2 完成 XML 静态槽位与聊天接线。**部分已验（真机，Xiaomi M2007J1SC / Android 17）**：T1/T2a/T2b/T2c/T4 通过；T3（`+N 更多` 溢出弹窗）、工具富卡片、远程 SSH、深色/横屏/断网陈旧态与 Honor PTP-AN10 未验。
6. **Live SDUI（ADR-0047）已在真机跑通核心主链**：Live 首屏 `plugin_sdui.live ... stage=ok`、3 页签（账号/用量/模型）、字段级错误回标、`probe_models`、零敏感值外泄、零崩溃、零数据残留均通过；`/accounts/<ref>` 二级路由（`push` / 系统 Back `pop` / 删除账号）因上游适配器拒绝测试账号**未真机覆盖**，仅由 Node + 托管单测覆盖；冲突/超时/弱网/深色/横屏/大字体/进程重建未验（[真机报告](migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)）。

需要负责人拍板的三件事见 [§5](#5-决策缺口待拍板)，建议的收敛顺序见 [§6](#6-收敛顺序)。

---

## 1. 术语与边界

| 术语 | 含义 | 出处 |
|---|---|---|
| L0 / L1 / L2 | 只读清单 / 启停装卸 / 官方 `settings/*` 在线配置 | [ADR-0033](ADR/0033-native-agent-client.md)、[ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) |
| 页面扩展（`dsh.client`） | 插件在浏览器端向官方 WebApp 注入 React/DOM/Slot 扩展 | [ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 背景 3 |
| 原生面板（SDUI） | 由契约派生的声明式文档，用原生 Material 3 控件渲染 | [ADR-0037](ADR/0037-experimental-native-plugin-sdui.md)、[ADR-0038](ADR/0038-llm-free-sdui-derivation.md)、[ADR-0048](ADR/0048-native-plugin-panel-general-availability.md)（转正） |
| 完整 WebUI 兼容模式 | 以 `TrimmedWeb: false` 重启 DSH，释放 `modules`/`ui-*`，使页面扩展在浏览器生效 | [ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 决策 3、[ADR-0036](ADR/0036-in-app-custom-tabs-and-loopback-portal-proxy.md) |
| 作者清单 | 插件包内 `dshmobile.sdui.json`，优先级最高的面板来源 | [ADR-0037](ADR/0037-experimental-native-plugin-sdui.md) 决策 2 |
| 对话插件槽（Chat Slots） | 插件在聊天页声明的只读状态胶囊、快捷托盘动作与时间线工具富卡片，由宿主静态渲染 | [ADR-0046](ADR/0046-chat-third-party-plugin-slots.md) |

**永久边界**：零业务 WebView、零 JS 引擎、纯 XML 声明式 UI、仅消费官方 `settings/*` 契约、不自创 Schema（[ADR-0033](ADR/0033-native-agent-client.md) 决策 2/3、[ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 决策 2、`NoBusinessWebViewGateTests` / `XmlFirstUiGateTests`）。

---

## 2. 四条通路的现状

| 通路 | 入口 | 关键依赖 | 默认 | 代码入口 |
|---|---|---|---|---|
| **清单 / 详情（L0/L1）** | 更多 → 插件 → 列表 / 详情 | 宿主 Ready；CLI 与 `pluginManager/*` | 可用 | [PluginsFragment.cs](../src/DshMobile.Android/Plugins/PluginsFragment.cs)、[PluginDetailFragment.cs](../src/DshMobile.Android/Plugins/PluginDetailFragment.cs) |
| **官方 `settings/*` 实时配置（L2）** | 详情页「实时配置」卡 | 宿主 Ready + 插件暴露命名空间 | 可用 | [PluginDetailViewModel.cs](../src/DshMobile.Agent/Presentation/PluginDetailViewModel.cs)、[PluginConfigAdapter.cs](../src/DshMobile.Android/Plugins/PluginConfigAdapter.cs) |
| **原生面板（SDUI）** | 详情页「原生插件面板」卡 → 面板页 | 插件已安装 + 派生成功（缓存/清单/describe/`.d.ts`） | **默认可用**（[ADR-0048](ADR/0048-native-plugin-panel-general-availability.md)） | [PluginSduiActivity.cs](../src/DshMobile.Android/Plugins/Sdui/PluginSduiActivity.cs)、[PluginSduiViewModel.cs](../src/DshMobile.Agent/Sdui/PluginSduiViewModel.cs) |
| **浏览器完整 WebUI** | 插件页菜单 / 更多页「打开完整 WebUI」 | 用户开启兼容模式 + 重启 DSH + Custom Tabs 浏览器 | **关闭** | [PluginBrowserDialogs.cs](../src/DshMobile.Android/Plugins/PluginBrowserDialogs.cs)、[CustomTabsPortalLauncher.cs](../src/DshMobile.Android/Plugins/CustomTabsPortalLauncher.cs) |

实验通路默认值：完整 WebUI 兼容模式仍默认关闭（[UiPrefs.FullWebUiCompatEnabled](../src/DshMobile.Android/Ui/UiPrefs.cs)）；原生面板已转正默认可用（[ADR-0048](ADR/0048-native-plugin-panel-general-availability.md)）；对话页插件槽（[UiPrefs.ChatPluginSlotsEnabled](../src/DshMobile.Android/Ui/UiPrefs.cs)）**默认开启**，开发者选项可手动关闭，旧实验键 `exp_plugin_sdui_enabled` 只清理、不迁移其关闭态（**2026-12-03 起，未真机复测**）。

### 2.1 共享底座

| 底座 | 内容 | 约束 / 上限 |
|---|---|---|
| 契约 | `settings/describe`（Schemastery `{uid, refs}` 信封）+ 随包 `sdui-describe` host 插件 + 包内 `.d.ts` 受限解析 | 只读、路径边界内、不执行包代码 |
| 配置解析 | [PluginSettingsSchemaParser.cs](../src/DshMobile.Agent/Engines/PluginSettingsSchemaParser.cs)：boolean/number/string/const union → 强类型字段；其余 → `JsonFallback` | 嵌套上限 3 层（[:17](../src/DshMobile.Agent/Engines/PluginSettingsSchemaParser.cs#L17)） |
| 渲染 | 全 XML；SDUI 复用 `item_plugin_config_*` 字段布局与 [PluginConfigFieldView](../src/DshMobile.Agent/Domain/PluginModels.cs#L338) | 零命令式造控件 |
| 面板文档 | 缓存 → 包清单 → describe → `.d.ts`；校验后渲染；宿主内置只读回退 `BuiltinPluginSduiCatalog`（仅 `dsh-opencode-go`，无 Live/缓存/包清单时在内存使用、不落盘、不触发派生） | tabs ≤ 8、blocks ≤ 64、sources ≤ 16、actions ≤ 32（[PluginSduiValidator.cs](../src/DshMobile.Agent/Sdui/PluginSduiValidator.cs#L31-L40)）、缓存文件 ≤ 512 KiB；内置回退同样先过 Validator，包清单格式/大小非法时 fail-closed |
| 数据缓存 | 清单与 `settings/describe` 快照 30 s TTL | [PluginInventoryService.cs](../src/DshMobile.Agent/Engines/PluginInventoryService.cs#L31-L34) |
| 门禁 | `NoBusinessWebViewGateTests`、`XmlFirstUiGateTests`、`PluginsFeature_HasZeroWebViewAndUsesOfficialSettingsOnly` | 全链路不放宽 |

### 2.2 对话插件槽（ADR-0046，**默认开启**，阶段 1–2 已完成，阶段 3 真机部分执行）

| 面 | 现状 | 约束 |
|---|---|---|
| 状态胶囊 | 阶段 1 引擎 + 阶段 2 顶栏静态槽位（3 + 溢出）；**T2a 真机已验（1 个真实 RPC 值胶囊）；T3 溢出未真机验收** | 单插件 ≤3，全局 ≤3 + 溢出计数；只读 `autoLoad` RPC 源；刷新 ≥60 s（缺省 120 s）；溢出点击消费快照 `PanelEntries`（包名确定性排序、`(包名, 版本)` 去重、含第 4+ 溢出项与托盘动作入口）直达任意溢出面板 |
| 快捷托盘动作 | 阶段 1 引擎 + 阶段 2 托盘静态槽位（≤4）；**T2c 真机已验（`slash_command` 不自动发送、`open_panel` 直达页签）** | 单插件 ≤2，全局 ≤4；仅 `open_panel` / `slash_command`；`slash_command` 只填入输入框并聚焦，不自动发送 |
| 工具富卡片 | 阶段 1 引擎 + 阶段 2 时间线静态卡片（**未真机验收**，仅托管测试） | 单插件 ≤4；静态 6 行 KV + 进度；绑定仅 `result.*`；仅 `Completed && !IsError` 生成，非 JSON 静默回退 |
| 聊天 UI（XML 槽位） | **阶段 2 已完成；T1/T2/T4 真机通过** | 全 XML 预置槽位，`ChatFragment` / `ChatTimelineAdapter` 只做索引绑定，零动态造控件；远程会话严格隔离 |
| 开关 | [`UiPrefs.ChatPluginSlotsEnabled`](../src/DshMobile.Android/Ui/UiPrefs.cs)，**默认开启**；开发者选项可手动关闭，切换后立即刷新（`DeveloperActivity` → `RefreshChatPluginSlotsAsync(true)`） | 关闭即清空快照，缓存保留；旧键 `exp_plugin_sdui_enabled` 读取时删除清理、不迁移旧关闭态（2026-12-03，**未真机复测**） |
| 文档来源 | 已启用插件的版本化缓存或包内置 `dshmobile.sdui.json`；两者都缺失时回退 `BuiltinPluginSduiCatalog` 的**只读内置清单**（仅 `dsh-opencode-go`，内存使用、不落盘、不伪造作者声明，仍过 Validator；包清单非法时 fail-closed 不掩盖） | 聊天页不触发 describe / 派生 / 试跑；无版本号且已有缓存时先补拉一次清单（`AgentConnectionScope`） |
| 证据 | **部分已验（真机，Xiaomi M2007J1SC / Android 17）** | [2026-12-02 真机报告](migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)；T1/T2a/T2b/T2c/T4 通过，T3、工具富卡片、远程 SSH、深色/横屏/断网陈旧态与 Honor PTP-AN10 未验；全仓构建 0 错误 / 98 警告（全量重编）；四套件 262 + 1128（3 跳过）+ 189 + 440 全通过（合计 2019 通过 / 0 失败 / 3 跳过）；ADR-0046 专项 49 例 + Bug 1–3 回归 3 例；门禁见 [§7](#7-证据台账) |

代码：[ChatPluginSlotService.cs](../src/DshMobile.Agent/Sdui/ChatPluginSlotService.cs)、[BuiltinPluginSduiCatalog.cs](../src/DshMobile.Agent/Sdui/BuiltinPluginSduiCatalog.cs)、[PluginSduiModels.cs](../src/DshMobile.Agent/Sdui/PluginSduiModels.cs)、[PluginSduiValidator.cs](../src/DshMobile.Agent/Sdui/PluginSduiValidator.cs)、[ChatFragment.cs](../src/DshMobile.Android/Chat/ChatFragment.cs)、[AgentConnectionScope.cs](../src/DshMobile.Android/Bridge/AgentConnectionScope.cs)、[UiPrefs.cs](../src/DshMobile.Android/Ui/UiPrefs.cs)、[ChatTimelineProjector.cs](../src/DshMobile.Android/Chat/ChatTimelineProjector.cs)、[ChatTimelineAdapter.cs](../src/DshMobile.Android/Chat/ChatTimelineAdapter.cs)。

**2026-12-03 补充（默认开启 + 内置只读回退 + 交互修复，均未真机复测）**：

- **开关语义**：`chat_plugin_slots_enabled` 默认 `true`；旧键 `exp_plugin_sdui_enabled` 只在读取时删除清理，不再把历史关闭态迁移到新键（避免升级用户长期看不到槽位）。开发者选项仍可手动关闭。
- **`dsh-opencode-go` 端到端**：`BuiltinPluginSduiCatalog` 提供用量/模型两页签、2 个状态胶囊、2 个托盘动作的最小只读文档；`ChatPluginSlotService` 在无 Live / 无可读缓存 / 无包内清单时回退它，但包清单格式或大小非法时**不**回退（fail-closed）。`PluginSduiActivity` 的 Live 首屏也应用 `ExtraInitialTab`，Live 与缓存都未命中时同样按包名回退内置文档。
- **清单版本**：已启用条目版本为空且 `sdui-cache/` 已有缓存时，`AgentConnectionScope` 先补拉一次清单拿真实版本，避免 `pkg@ver` 缓存键匹配失败。
- **输入与交互**：`ChatFragment` 的「+」按钮改由原生能力或插件托盘动作任一决定，全部不可用时隐藏并收起托盘；`PluginSduiFormDialog` / `PluginSduiActivity` / `PluginConfigActivity` 在弹窗显示后清理 `NotFocusable | AltFocusableIm` 并设 `AdjustResize`，修复部分 ROM 上输入框无法唤起输入法；表单列表关闭条目动画并在无字段错误时跳过整表刷新，保住焦点与光标。
- **证据边界**：托管验证（2026-12-03）全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（增量构建）；四套件 `Core 309`、`Runtime 1171`（`1168` 通过 / `3` 既有环境跳过）、`Application 208`、`Agent 564` **全部 0 失败**；`node tooling/run-node-tests.mjs tests/guest` **74 通过 / 0 失败**。`BuiltinPluginSduiCatalogTests` 覆盖内置文档全量校验（含 C1–C8）、未知包 `null`、版本归一化、实例独立与 `quota_bar` 使用 `Label`；`ChatPluginSlotServiceTests` 内置回退 6 例覆盖真实载荷/失败陈旧/缓存无槽/包内优先/非法清单 fail-closed。**仍未真机复测**；2.2 表中原 T1/T2/T4 证据是**默认关闭时期**的，默认开启后需重新取证。

---

## 3. 覆盖矩阵

按插件形态看四条通路各自能到哪一步：

| 插件形态 | 详情 / 清单 | 配置表单 | SDUI 面板 | 浏览器 1:1 |
|---|---|---|---|---|
| 纯配置（如 `dsh-client-ui-theme`、`dsh-agent-loop`） | ✅ | ✅ | ❌ 无可派生端点，被显式拒绝 | ✅ |
| 契约 + 复杂设置（`dsh-opencode-go`） | ✅ | ⚠️ 结构化设置退化为 JSON 文本框 | ⚠️ 页签按 RPC 命名空间而非产品分组；无主从/草稿 | ✅ |
| 仅页面扩展（`dsh.client`，无端点无设置） | ✅ | — | ❌ | ✅ |
| 普通库（无设置、无端点） | ✅ | — | — | — |
| 非 Bundle 包 | ⚠️ 标注"未自动挂载到 Cordis" | 视设置 | 部分 | 部分 |

⚠️ 的含义是"能打开，但形态与插件作者的设计不一致"，不是"坏了"。

---

## 4. 困境

### D1 表达力断层（根因）

- **现象**：同一页在 Web 里是"页签 + 主从编辑 + 样式预览 + 草稿保存"，原生只有"扁平字段 + 即时热生效"。
- **证据**：`array`/`dict`/`object`/`intersect` → `JsonFallback`（[PluginSettingsSchemaParser.cs:551-556](../src/DshMobile.Agent/Engines/PluginSettingsSchemaParser.cs#L551-L556)）；嵌套上限 3 层；SDUI 页签来自 RPC 命名空间分组（[PluginSduiDeriver.cs:75-150](../src/DshMobile.Agent/Sdui/PluginSduiDeriver.cs#L75-L150)）；保存是逐字段 `settings/mutate`（[PluginSduiViewModel.cs:769-868](../src/DshMobile.Agent/Sdui/PluginSduiViewModel.cs#L769-L868)）。
- **代价**：复杂插件在原生侧"看得见、改不动"；反过来，插件页的草稿语义在原生侧不存在。
- **现有绕过**：只能开兼容模式走浏览器。

### D2 覆盖面悖论

- **现象**：能配的看不到面板，能看面板的配不动。
- **证据**：派生器拒绝造纯设置页（[PluginSduiDeriver.cs:162-165](../src/DshMobile.Agent/Sdui/PluginSduiDeriver.cs#L162-L165)）；配置表单要求扁平 schema。
- **代价**：`ui-theme` 这类纯设置插件永远没有面板；`opencode-go` 这类有端点但无扁平 schema 的插件两落空。

### D3 双容器重复与漂移（P0 已收敛，见 [§6](#6-收敛顺序)，2026-12-02 真机通过 E1c）

- **现象**：详情卡与面板「设置」页签是同一张表单的两个容器。
- **证据**：自动挂载逻辑（[PluginSduiViewModel.cs:1438](../src/DshMobile.Agent/Sdui/PluginSduiViewModel.cs#L1438)）与详情卡（[PluginDetailFragment.cs:970-998](../src/DshMobile.Android/Plugins/PluginDetailFragment.cs#L970-L998)）。
- **不对等点**：面板把可写性硬编码 `true`（[:1487](../src/DshMobile.Agent/Sdui/PluginSduiViewModel.cs#L1487)、[:2117](../src/DshMobile.Agent/Sdui/PluginSduiViewModel.cs#L2117)），命名空间只读时会渲染成可编辑；面板没有「恢复默认（全部、保留密钥）」；卡级徽标/空态/只读横幅只在详情卡。
- **代价**：字段改动要改两处；面板与详情对同一命名空间的呈现可能不一致。

### D4 入口错位与默认值双关

- **现象**：全局开关挂成"每个插件的属性"；两个逃生舱默认都关着。
- **证据**：兼容模式入口共 3 处（插件页菜单两项、详情引导卡、列表卡片提示，[PluginsFragment.cs:246-263](../src/DshMobile.Android/Plugins/PluginsFragment.cs#L246-L263)），且在 `UiPrefs` 是全局键；SDUI 与兼容模式默认 `false`。
- **代价**：默认构建遇到复杂插件无路可走；入口分散导致发现性与信息架构互相拉扯。

### D5 验收债

- **现象**：三张验收面进度不一，且改 UI 会移动验收基线。
- **证据**：见 [§7](#7-证据台账)。
- **代价**：任何"毕业/删除"都要先补证据，而补证据要先有设备与切片，形成顺序依赖。

### D6 上游契约依赖

- **现象**：解析与派生的质量受上游摆布。
- **证据**：Schemastery `{uid, refs}` 信封曾导致全部解析为 0 字段（[ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md](native/ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md) §3.1）；`dsh-opencode-go@0.5.2` 的 SRC codec 不投影 `jsonSchema`，包内也没有 `dshmobile.sdui.json`（[2026-11-29-local-sdui-describe.md](migration/parity/2026-11-29-local-sdui-describe.md)）。
- **代价**：面板质量取决于插件是否导出 typert、是否带 `.d.ts`；作者清单这一层至今没有发布者文档与示例（ADR-0038 §5 未决）。

### D7 首屏与长表单

- **现象**：配置卡排在 README 之前且不限高（[fragment_plugin_detail.xml:565-655](../src/DshMobile.Android/Resources/layout/fragment_plugin_detail.xml#L565-L655)），字段多时把文档挤到很远。
- **代价**：详情页"像表单页"，读文档要长滚动；首屏渲染成本随字段数线性增长（已有 [ADR-0039](ADR/0039-plugin-detail-first-screen-fast-path.md) / [ADR-0042](ADR/0042-async-probe-after-first-frame.md) 的快路径，但没解决布局顺序）。

---

## 5. 决策缺口（待拍板）

| # | 问题 | 备选 | 影响面 |
|---|---|---|---|
| Q1 | `dsh.client` 复杂插件的**默认出口** | A. 浏览器保真（要重启、离开 App）<br>B. 原生够用（有落差）<br>C. 按作者清单分派 | 决定 P1 投入与 P2 方向 |
| Q2 | SDUI 是否**毕业**为默认 | A. 毕业：默认开 + 全插件入口 + 补完未验路径<br>B. 长期实验：原生只保留详情配置 | 决定面板是否值得继续投入 |
| Q3 | **配置的唯一容器** | A. 详情页一行入口 → 配置页（面板页签去重）<br>B. 面板为唯一容器（需先解决 D2） | 决定 P0 删哪一处 |

三者相互锁定：Q1 选 A 则 Q2 可以停在实验态；Q2 选 A 则必须同时解决 D2；Q3 无论怎么选，都要先消除 D3 的双容器。

---

## 6. 收敛顺序

### P0（不改 ADR 决策，纯收敛）— 代码 / 文档 / 托管验证已完成（2026-12-02），**真机已验（2026-12-02，Xiaomi M2007J1SC / Android 17）**

1. **配置容器收敛（已完成）**：详情页「实时配置」卡 → 一行「实时配置 · N 项 · 可热生效/只读」摘要入口 → 独立全 XML 配置页 `PluginConfigActivity`（`activity_plugin_config.xml`，复用现有 Adapter 与字段布局），完整字段编辑与恢复默认表单不再挤占首屏；面板去掉**自动**挂载的设置页签（保留插件清单显式声明的 `settings_bridge`）。
2. **浏览器入口收敛（已完成）**：在「更多」新增二级入口（开关 + 就绪时打开 + 安全说明，`fragment_more.xml` / `MoreFragment`），删除插件页两份菜单项（`plugins_toolbar.xml`），详情卡降级为一行跳转提示；列表卡片提示保留用于发现性。
3. **修面板可写性（已完成）**：`ParseFields` 传 `settings/describe` 的真实 `Writable`，不再硬编码 `true`，与详情页/配置页一致。

- **托管验证（2026-12-02 实测）**：全仓 `DshMobile.slnx`（Debug）**0 错误 / 0 警告**；`DshMobile.Agent.Tests` **440 通过 / 0 失败 / 0 跳过**，其中 `XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3。
- **真机验收：已执行（2026-12-02）**，证据 [2026-12-02 S0 + Live SDUI 真机报告](migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)：E1a 更多页仅 1 个兼容模式开关（关闭态、无直连入口）、E1b 插件页工具栏 3 按钮无重复菜单项、E1c 详情页 `实时配置 · 27 项 · 可热生效` 单行入口 → 独立 `PluginConfigActivity`（首屏 0 `EditText`，字段与「恢复默认」完整）→ Back 返回，均通过。E1 证据采于首轮 `09:44` 旁装 APK，此后仅 SDUI Live 路径改动，S0 页面未再变更。
- **ADR 状态**：[ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 决策 2/3 已同步修订（2026-12-02 P0 收口修订节，含真机验收小节）。

### P1（补表达力，纯增量）

1. **结构化字段**：`array<object>`/`dict` 从 JSON 文本框升级为「列表 + 二级单项编辑」，`dict` 按 key 分组。
2. **草稿语义**：页面级草稿 + 批量 `mutate` 一次提交 + 冲突（`settings/conflict`）重放。

- **验收**：新增黄金向量（结构化 schema → 渲染项）；真机验证含密码掩码与冲突重试。

### P2（产品决策）

1. 写路由 ADR：三条路的分工、默认值、毕业门槛（承接 Q1/Q2）。
2. 推广 `dshmobile.sdui.json`：发布者文档、校验器、示例、golden 测试。
3. 三张验收面复测。

### 明确不做

- 复刻插件的品牌化视觉（额度样式预览、Star 条等）；
- 引入 WebView / JS 引擎 / 通用表达式求值；
- 自创配置 Schema 或引入第三方 Schema 表单引擎。

---

## 7. 证据台账

| 面 | 状态 | 证据 |
|---|---|---|
| 详情页 + 官方配置 + 兼容模式 | **已验（真机）** | [ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md](native/ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md)（2026-11-27，M2007J1SC / Android 17；109 插件；含 P0 Schemastery 修复） |
| SDUI 面板核心路径 | **部分已验（真机）** | [ADR-0038](ADR/0038-llm-free-sdui-derivation.md) 状态行（PTP-AN10 / Android 17；**表单 / 密码掩码 / 飞行模式 / 不支持路径未验**） |
| Live SDUI（ADR-0047 切片 3–4：发现 / render / dispatch / inline、内存路由栈、表单回标、首个 `dsh-opencode-go` 适配器） | **部分已验（真机，Xiaomi M2007J1SC / Android 17）；二级账号路由未覆盖** | 真机证据：[2026-12-02 S0 + Live SDUI 真机报告](migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)：Live 首屏 `plugin_sdui.live pkg=dsh-opencode-go stage=ok ns=dshmobileLiveSdui route=/`、3 页签（账号/用量/模型）且无自动 `settings` 页签、`sdui-cache/dsh-opencode-go@0.5.3.json` 未被改写、字段级 `fieldErrors` 回标且表单不关闭、提交密钥在 XML/logcat 命中 0 次、`probe_models` 点击无崩溃（`replace` 回根路由）、三类崩溃标记各 0、`.dsh` 无 `demo_live_0047` 残留；真机暴露并修复 2 个 Bug（SRC 形参签名 → `gateway/signature-invalid`；`getTraceable` Proxy 下 `#private` → `TypeError`）并加 `plugin_sdui.live` 分阶段日志。**未覆盖**：`/accounts/<ref>` `push` 入栈、系统 Back `pop`、删除账号 `pop_and_refresh`（上游 `opencodeGoAccounts` 拒绝测试账号）、冲突/超时/弱网/深色/横屏/大字体/进程重建。托管（2026-12-02 实测）：全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（均为既有告警）；四套 .NET 测试合计 **2123 通过 / 0 失败 / 3 跳过**（`Core` 262/0/0、`Runtime` 1132/0/3 既有环境/平台条件跳过、`Application` 189/0/0、`Agent` 540/0/0）。专项 `PluginSduiLiveViewModelTests` 13/13（inline 直通、初始化诊断、dispatch 单飞、push/pop/pop_and_refresh、5 层栈限制、conflict 重刷、validation_error 回标、敏感字段不入状态）、`SduiAdaptersPluginInstallerTests` 4/4（安装、幂等、补丁保留、非序列拒绝）；门禁 `XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3、`CancellationAndFailureGateTests` 2/2。Node：两个 Host-only 插件 `node --check` 通过，`node tooling/run-node-tests.mjs tests/guest` **74 通过 / 0 失败**；真机暴露 Bug 后补：`sdui-adapters.test.mjs` Proxy 接收者回归 + 源码无 `#private` 门禁、`probe_models` 不伪造成功、`LiveSduiRenderRequest` / `LiveSduiDispatchRequest` 序列化往返。 |
| 面板按需查询（Tier 2） | 单测 | [ADR-0043](ADR/0043-ondemand-query-for-tier-two-endpoints.md) |
| 对话插件槽（Chat Slots，ADR-0046） | **部分已验（真机，Xiaomi M2007J1SC / Android 17）；2026-12-03 默认开启 + 内置回退改动未验** | [2026-12-02 真机报告](migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)：T1 默认关闭零回归、T2a 冷启动直入真实 `chatSlots`（`plugins=105 pills=1 actions=2 renderers=1`，胶囊值 `模型陈旧 · false`）、T2b `ExtraInitialTab` 落非首 Tab、T2c `slash_command` 不发送 / `open_panel` 直达、T4 关闭回退且 logcat 无崩溃；真机实测发现并修复 3 个 Bug（`PluginsViewModel.AllEntries`、`PluginSduiStore.HasCachedDocuments()`、冷启动补拉条件）。**未覆盖**：T3 `+N` 溢出弹窗、工具富卡片、远程 SSH 隔离、深色/横屏/断网陈旧态、Honor PTP-AN10。2026-12-03 的开关默认开启、`BuiltinPluginSduiCatalog` 内置只读回退、`PluginSduiActivity` Live 初始页签/内存回退、`AgentConnectionScope` 无版本重拉、`ChatFragment` `+` 显隐与表单 IME 修复**已通过托管构建与测试（2026-12-03：构建 0 错误 / 0 警告（增量构建）；四套件 309 + 1171（3 既有跳过）+ 208 + 564 全部 0 失败；Node guest 74 通过），未真机复测**。托管：全仓构建 **0 错误 / 98 警告**（全量重编，2026-12-02），四套件 **262 + 1128（3 跳过）+ 189 + 440 = 2019 通过 / 0 失败 / 3 跳过**，ADR-0046 专项 49 例 + Bug 1–3 回归 3 例；`XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3，`TranscriptPerfGateTests` / `Stream6000` 随全量套件全绿 |
| 兼容模式入口搬迁 / 配置页 / 面板可写性（§6 P0） | **已验（真机，Xiaomi M2007J1SC / Android 17）** | 真机（2026-12-02）：[报告](migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md) E1a（`01-more-webui-compat.*`：更多页仅 1 个兼容模式开关、关闭态、无「打开 WebUI」直连入口）、E1b（`01b-plugins-menu.xml`：插件页工具栏 3 按钮、无重复兼容模式菜单项）、E1c（`02-detail-config-entry.*` 单行 `实时配置 · 27 项 · 可热生效` 且首屏 0 `EditText`；`03-plugin-config-page.*` 字段与「恢复默认」；`03b-back-to-detail.xml` Back 返回）。托管（2026-12-02）：全仓 `DshMobile.slnx`（Debug）**0 错误 / 0 警告**；`DshMobile.Agent.Tests` **440 通过 / 0 失败 / 0 跳过**（`XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3）。证据采于首轮 `09:44` 旁装 APK，此后仅 SDUI Live 路径改动，S0 页面未再变更。 |
| 结构化字段 / 草稿保存 | **未验** | 本文件 §6 P1（尚未实施） |

改 UI 之后，上表"已验"行需按规则 9 复测并追加记录，不得沿用旧证据。

---

## 8. 红线（不随本文件变化）

1. 零业务 WebView、零 JS 引擎（`NoBusinessWebViewGateTests`）。
2. 全 XML 声明式 UI（`XmlFirstUiGateTests`）。
3. 仅消费官方 `settings/*` 契约，密钥单向写入、不回显、不入日志/状态快照。
4. 不重写 DSH 内核；不复制插件品牌资产。
5. 真机证据优先于单测推断；未验证路径如实标注。

---

## 9. 参考

- ADR：[0021](ADR/0021-product-ui-material3.md)（Material 3）、[0028](ADR/0028-remove-native-terminal-and-plugin-pages.md)、[0033](ADR/0033-native-agent-client.md)、[0034](ADR/0034-plugin-detail-settings-and-webui-compat.md)、[0036](ADR/0036-in-app-custom-tabs-and-loopback-portal-proxy.md)、[0037](ADR/0037-experimental-native-plugin-sdui.md)、[0038](ADR/0038-llm-free-sdui-derivation.md)、[0039](ADR/0039-plugin-detail-first-screen-fast-path.md)、[0042](ADR/0042-async-probe-after-first-frame.md)、[0043](ADR/0043-ondemand-query-for-tier-two-endpoints.md)、[0046](ADR/0046-chat-third-party-plugin-slots.md)、[0047](ADR/0047-live-sdui-protocol-and-adapters.md)
- 验收：[ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md](native/ACCEPTANCE_PLUGIN_DETAIL_CONFIG.md)、[2026-11-29-local-sdui-describe.md](migration/parity/2026-11-29-local-sdui-describe.md)、[2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md](migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)（ADR-0046 真机）
- 代码：`src/DshMobile.Agent/Presentation/PluginDetailViewModel.cs`、`src/DshMobile.Agent/Engines/PluginSettingsSchemaParser.cs`、`src/DshMobile.Agent/Sdui/*`（含 `ChatPluginSlotService`）、`src/DshMobile.Android/Plugins/*`

---

## 10. 变更记录

| 日期 | 变更 | 依据 |
|---|---|---|
| 2026-12-01 | 初版：四条通路现状、共享底座、覆盖矩阵、D1–D7 困境、Q1–Q3 待决策、P0–P2 收敛顺序、证据台账 | 代码通读；ADR-0033/0034/0036/0037/0038/0043；`ACCEPTANCE_PLUGIN_DETAIL_CONFIG`；`2026-11-29-local-sdui-describe` |
| 2026-12-01 | 登记 ADR-0046：对话插件受控原生槽位（状态胶囊 / 快捷托盘 / 工具富卡片）；阶段 1–2 代码与托管构建/门禁已完成，**未真机验收** | [ADR-0046](ADR/0046-chat-third-party-plugin-slots.md)；`ChatPluginSlotService`、`PluginSduiValidator` C1–C8 |
| 2026-12-01 | 阶段 2 完成：聊天顶栏 3+1 胶囊、托盘 4 动作与时间线工具富卡片接线；`slash_command` 只填输入框不发送、`ExtraInitialTab` 首次加载生效一次、远程会话隔离；构建 0 错误 / 61 个警告，Agent 434/434 与五类门禁通过；**仍未真机验收** | [ADR-0046](ADR/0046-chat-third-party-plugin-slots.md)；`ChatFragment`、`ChatTimelineProjector`、`ChatTimelineAdapter`、`item_chat_plugin_tool_card.xml` |
| 2026-12-01 | 阶段 3 第 1–3 步：溢出胶囊 `+N 更多` 闭环——新增 `ChatPluginPanelEntry` 与 `ChatPluginSlotsSnapshot.PanelEntries`（按包名确定性排序、`(PackageName, PluginVersion)` 去重、含第 4+ 溢出胶囊与托盘动作入口），`ShowPluginPanelPicker` 优先消费并保留旧快照回退；新增 3 例托管测试；全仓构建 **0 错误 / 0 警告（12 个项目，增量）**，四套件 **262 / 1128（3 跳过）/ 189 / 437** 全部通过（合计 2016 通过、0 失败）；**未真机验收** | [ADR-0046](ADR/0046-chat-third-party-plugin-slots.md)；`ChatPluginSlotService`、`ChatFragment.ShowPluginPanelPicker`、`ChatPluginSlotServiceTests` |
| 2026-12-02 | **P0 收口（切片 1）**：配置容器收敛——详情页保留单行「实时配置 · N 项 · 可热生效/只读」入口，完整字段编辑与恢复默认表单移入独立全 XML 页 `PluginConfigActivity`（`activity_plugin_config.xml`）；SDUI 面板取消自动挂载 `settings_bridge`（保留显式声明）并修复 `Writable` 真实值透传。浏览器入口收敛——兼容模式开关与就绪后打开入口移入「更多」页（`fragment_more.xml` / `MoreFragment`），删除插件页顶栏重复菜单项，详情页引导卡降级为单行跳转提示，列表卡片提示保留。全仓 `DshMobile.slnx`（Debug）**0 错误 / 0 警告**；`DshMobile.Agent.Tests` **440 通过 / 0 失败 / 0 跳过**（四类门禁 3/3、4/4、3/3、3/3）。**当时尚未真机验收**（已由同日 S0 真机实测行补齐，见下）。 | 本文件 §6 P0；[ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 2026-12-02 修订节；`PluginConfigActivity`、`PluginSduiViewModel`、`MoreFragment` |
| 2026-12-02 | **ADR-0046 真机部分验收（Xiaomi M2007J1SC / LineageOS / Android 17）**：T1 关闭态零回归、T2a 冷启动直入真实 `chatSlots`（`plugins=105 pills=1 actions=2 renderers=1`，胶囊值 `模型陈旧 · false`）、T2b `ExtraInitialTab` 落非首 Tab、T2c `slash_command` 仅填充不发送 / `open_panel` 直达、T4 关闭回退且无崩溃；**真机实测发现并修复 3 个 Bug**（`PluginsViewModel.AllEntries`、`PluginSduiStore.HasCachedDocuments()`、`NotifyHostStarted`/刷新条件）；Bug 修复后重编 APK 复测通过；**未覆盖** T3 `+N` 溢出弹窗、工具富卡片、远程 SSH 隔离、深色/横屏/断网陈旧态、Honor PTP-AN10 | [真机报告](migration/parity/2026-12-02-M2007J1SC-A17-chat-plugin-slots-0046.md)；[ADR-0046](ADR/0046-chat-third-party-plugin-slots.md)；全仓构建 **0 错误 / 98 警告**，四套件 **262 / 1128（3 跳过）/ 189 / 440**，合计 **2019 通过 / 0 失败 / 3 跳过** |
| 2026-12-02 | **S0 / S1 / ADR-0047（切片 3–4）登记与实测回填**：S0（配置容器收敛，§6 P0）与 ADR-0047 切片 3–4（Live SDUI 协议底座与 Host 网关、原生视图栈、表单字段级回标、内存返回栈、`dsh-opencode-go` Live 适配器与安装器）是**两条独立切片**，均**尚未真机验收**。S1（ADR-0046 对话插件槽）本轮准确的托管增量是 `ToolOutputFormatter` 标量 JSON 自动键值美化 + `ToolGroupHolder` 直达第三方插件面板入口，**尚未真机验收**；ADR-0046 既有 T1/T2a/T2b/T2c/T4 真机证据保留。ADR-0047 专项 `PluginSduiLiveViewModelTests` 13/13、`SduiAdaptersPluginInstallerTests` 4/4；Node `node --check` 通过、guest **74 通过 / 0 失败**。托管实测：全仓构建 **0 错误 / 0 警告**（均为既有告警）；四套件 **262 + 1132（3 跳过）+ 189 + 540 = 2123 通过 / 0 失败 / 3 跳过**；门禁 `XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3、`CancellationAndFailureGateTests` 2/2。**当时真机未执行**（同日已完成首轮实测，见下一行）。 | [ADR-0047](ADR/0047-live-sdui-protocol-and-adapters.md)；`PluginSduiViewModel`、`PluginLiveSduiClient`、`PluginSduiValidator`、`SduiAdaptersPluginInstaller`、`runtime-bundle/plugins/dshmobile-sdui-adapters` |
| 2026-12-02 | **S0（P0 收口）+ ADR-0047 首轮真机实测**（Xiaomi `M2007J1SC` / LineageOS / Android 17 / API 37 / 非 root；旁装 `io.github.maiji1990.dshmobile.perf`，`install -r` 覆盖安装、未 `pm clear`，正式包数据未触碰）：S0 **E1a/E1b/E1c 通过**（更多页仅 1 个兼容模式开关且关闭、插件页工具栏 3 按钮无重复菜单项、详情页 `实时配置 · 27 项 · 可热生效` → 独立 `PluginConfigActivity`（首屏 0 `EditText`）→ Back 返回）；ADR-0047 **E3a–E3d 核心主链通过**（`stage=ok ns=dshmobileLiveSdui route=/`、3 页签、`sdui-cache` 未改写、字段级 `fieldErrors` 回标且表单不关闭、密钥在 XML/logcat 0 命中、`probe_models` 无崩溃并 `replace` 回根路由、三类崩溃标记各 0、`.dsh` 零残留）；真机暴露并修复 **2 个真实 Bug**（SRC 形参签名拒绝解构/默认值 → `gateway/signature-invalid`；`getTraceable` Proxy 接收者下 `#private` → `TypeError`）+ 新增 `plugin_sdui.live` 分阶段诊断日志。**未真机覆盖、不得表述为通过**：`/accounts/<ref>` `push` 入栈、系统 Back `pop`、删除账号 `pop_and_refresh`（上游 `opencodeGoAccounts` 拒绝测试账号，由 Node + 托管单测覆盖）、冲突/超时/弱网/深色/横屏/大字体/进程重建、Honor PTP-AN10 | [真机报告](migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)；[ADR-0047](ADR/0047-live-sdui-protocol-and-adapters.md) 状态/验证/切片 4.2 已同步；[ADR-0034](ADR/0034-plugin-detail-settings-and-webui-compat.md) 2026-12-02 真机验收小节；`artifacts/screenshots/live-sdui-2026-12-02/` |
| 2026-12-03 | **对话插件槽默认开启 + `dsh-opencode-go` 内置只读回退 + 交互修复**：`UiPrefs.ChatPluginSlotsEnabled` 默认 `true`，旧键 `exp_plugin_sdui_enabled` 只删除清理不迁移；新增 `BuiltinPluginSduiCatalog`（仅 `dsh-opencode-go`，内存只读、不落盘、仍过 Validator，包清单非法时 fail-closed），`ChatPluginSlotService` / `PluginSduiActivity` 接入；`PluginSduiActivity` Live 首屏应用 `ExtraInitialTab`；`AgentConnectionScope` 对「已启用但版本为空且已有缓存」的条目在每个宿主生命周期内至多补拉一次含 CLI 版本的清单（避免内置无版本入口循环扫描）；`DeveloperActivity` 切换开关后立即刷新；`ChatFragment` 「+」由原生能力或插件托盘动作决定显隐；`PluginSduiFormDialog` / 配置弹窗清理 IME 窗口标志并保焦点。**托管与真机验证（2026-12-03）：全仓构建 0 错误 / 0 警告（增量构建）；四套件 309 + 1171（3 既有跳过）+ 208 + 564 全部 0 失败；Node guest 74 通过 / 0 失败；Xiaomi M2007J1SC / Android 17 真机 R1–R4 通过（见[2026-12-03 真机报告](migration/parity/2026-12-03-M2007J1SC-A17-sdui-ime-and-chat-slots.md)）；实网数字胶囊、配置单字段弹窗、T3/工具卡片/远程 SSH/Honor 仍未覆盖** | [ADR-0046](ADR/0046-chat-third-party-plugin-slots.md) 2026-12-03 补充修订；[ADR-0048](ADR/0048-native-plugin-panel-general-availability.md) 决策 2 / 5；`BuiltinPluginSduiCatalog`、`ChatPluginSlotService`、`PluginSduiActivity`、`AgentConnectionScope`、`ChatFragment`、`PluginSduiFormDialog`、`UiPrefs` |
| 2026-12-04 | **`dsh-opencode-go` 新增账号真机打通**：适配器按上游契约改为 名称 + API Key + 套餐、`id` 本地生成 32-hex；内嵌插件改为 DSH 启动前安装（升级自愈）；面板横幅显示插件原话。真机 HONOR PTP-AN10 / Android 17 / `0.1.1-preview.3`：表单契约与添加成功均已验证 | [报告](migration/parity/2026-12-04-PTP-AN10-A17-opencode-go-account-add.md)；PR #147 / #152；`tests/guest` 76/76 |
