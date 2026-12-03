# ADR-0048：原生面板转正——默认可用、移除实验开关与页面扩展提示

- **状态**：已接受（2026-12-03）。**2026-12-03 补充修订**：对话页插件槽开关改为**默认开启**（旧实验键只清理、不迁移），新增 `BuiltinPluginSduiCatalog` 受控只读回退与 `dsh-opencode-go` 聊天槽端到端修复；**均未真机复测**（见决策 5）。
- **关联**：[ADR-0037](0037-experimental-native-plugin-sdui.md)（实验性原生面板，本 ADR 将其转正）、[ADR-0038](0038-llm-free-sdui-derivation.md)（零模型契约派生）、[ADR-0042](0042-async-probe-after-first-frame.md) / [ADR-0043](0043-ondemand-query-for-tier-two-endpoints.md)（异步试跑与按需查询）、[ADR-0047](0047-live-sdui-protocol-and-adapters.md)（Live SDUI 与内存路由栈）、[ADR-0034](0034-plugin-detail-settings-and-webui-compat.md)（插件详情与完整 WebUI 兼容模式）、[ADR-0046](0046-chat-third-party-plugin-slots.md)（对话插件槽，沿用独立开关）、[ADR-0021](0021-product-ui-material3.md)（Material 3）
- **依据**：`PluginDetailFragment.RenderSduiCard`、`PluginSduiActivity`、`PluginSduiViewModel` / `PluginSduiDerivationService` / `PluginSduiStore`、`UiPrefs.ChatPluginSlotsEnabled`、`PluginsAdapter`、`fragment_plugin_detail.xml`、`item_plugin_entry.xml`、`activity_developer.xml`、`BuiltinPluginSduiCatalog`、`AgentConnectionScope.HasVersionlessEnabledEntryWithCachedDocuments`、`ChatFragment.UpdateComposerPlusVisibility`、`PluginSduiFormDialog` / `PluginConfigActivity` 的弹窗窗口标志

---

## 背景

1. **实验期已结束**。ADR-0037 把原生面板定为实验能力（默认关闭、开发者选项里的单一开关），ADR-0038 用零模型契约派生替换了 Agent 生成，ADR-0042/0043 把试跑异步化并补齐 Tier 2 按需查询，ADR-0047 增加 Live SDUI 与内存路由栈。2026-11-29、11-30、12-02 三轮 Android 17 真机证据（派生来源持久化、按源降级、表单字段级回标、缓存版本失效重建）均通过，面板已是稳定默认路径。
2. **开关有两个消费者**。开发者选项里的「实验功能：第三方插件原生面板（SDUI）」同时被插件详情页与对话页插件槽（ADR-0046）读取：`AgentConnectionScope` 把它作为 `ChatPluginSlotService` 的 `isFeatureEnabled` 委托，`ChatFragment` 也用它决定状态胶囊 / 快捷托盘 / 工具富卡片是否参与投影。转正必须先把两者解耦，否则「默认打开面板」会顺带把尚未真机验收的对话槽一起打开。
3. **页面扩展提示已失去落点**。ADR-0034 时代的「页面扩展需要完整 WebUI 兼容模式 → 前往「更多」设置」单行入口卡与插件列表条目的提示条，指向的兼容模式设置已收敛到「更多」，而原生面板现在承接了数据与操作；提示与面板入口并列反而制造噪声。

## 决策

1. **原生面板是正式功能**：插件详情页对**已安装**插件始终渲染「原生插件面板」卡片；`PluginSduiActivity` 不再校验实验开关（只校验包名）。默认行为等价于「默认打开」。
2. **移除开发者选项里的 SDUI 实验开关**。该位置改为对话页插件槽（ADR-0046）专用开关：
   - 新偏好 `chat_plugin_slots_enabled`，**默认开启（`true`）**；开发者选项仍保留该开关，允许用户手动关闭；
   - `UiPrefs.ChatPluginSlotsEnabled` **不再迁移**旧键 `exp_plugin_sdui_enabled` 的旧关闭态：读取时若发现旧键，直接删除清理后按新键取值（缺省 `true`）。这样升级用户不会因为历史关闭状态长期看不到对话槽；显式关闭过新键的用户仍保持关闭；
   - `AgentConnectionScope` 与 `ChatFragment` 读该新偏好；关闭后清空快照与插件托盘，行为与 ADR-0046 T1/T4 一致。
3. **移除插件页的页面扩展提示**：
   - 详情页删除 `plugin_detail_webui_card` 单行入口卡（布局、渲染、点击跳转、两条 compact 文案）；
   - 插件列表删除 `plugin_item_webui_notice` 提示条与两条 hint 文案，`PluginsAdapter.Submit/Bind` 去掉 `isFullWebUiCompatActive` 参数；
   - 「含 Web 页面扩展」保留为详情页能力徽标（描述插件能力，不是引导）；完整 WebUI 入口仍在插件页菜单与「更多 → 打开完整 WebUI」。
4. **文案去实验标签**：`plugin_detail_sdui_title` 改「原生插件面板」、`plugin_sdui_title` 改「原生面板」，卡片正文去掉「开启实验开关后…」。
5. **补充修订（2026-12-03，均未真机复测）**——让 `dsh-opencode-go` 的聊天槽位在「无 Live / 无缓存 / 无包清单」时也能给出诚实的最小只读视图，并修掉同轮暴露的交互问题：
   - **`BuiltinPluginSduiCatalog`（新增）**：宿主内置、代码白名单式的只读 SDUI 文档，仅对 `dsh-opencode-go` 生效（用量/模型两页签、2 状态胶囊、2 托盘动作）。只在内存使用、**不写 `sdui-cache/`**、不冒充插件作者清单，也不触发 describe / 派生 / 试跑 / 安装探测；使用前照常过 `PluginSduiValidator`。包内清单格式或大小非法时**继续 fail-closed**，绝不用内置文档掩盖作者错误（见 ADR-0046 §3.1）。
   - **`PluginSduiActivity`**：Live 首屏同样应用 `ExtraInitialTab`（此前只有缓存/包清单路径生效，Live 直达会落回首个页签）；Live 与缓存都未命中时，按包名回退内存内置文档，仍失败才显示失败页。
   - **`AgentConnectionScope`**：已启用条目版本为空且 `sdui-cache/` 已有缓存时，补拉一次清单拿真实版本——版本为空会让缓存键 `sdui-cache/<pkg>@<ver>.json` 匹配失败，导致对话槽误判「无文档」。
   - **`DeveloperActivity`**：切换对话槽开关后立即 `RefreshChatPluginSlotsAsync(true)`，不必退出重进对话页才生效。
   - **`ChatFragment`**：输入区「+」按钮由原生能力（图片/斜杠）**或**第三方插件托盘动作共同决定；两者都不可用时隐藏并收起已展开托盘，避免留下打不开任何内容的入口。
   - **IME / 焦点修复**：`PluginSduiFormDialog`、`PluginSduiActivity` 配置弹窗与 `PluginConfigActivity` 在 `Show()` 后清理 `NotFocusable | AltFocusableIm` 并声明 `AdjustResize`，修复部分厂商 ROM 上弹窗输入框无法唤起输入法；表单列表同时关闭条目动画，并在无字段错误时跳过整表刷新，避免输入行重建丢失焦点与光标。

## 后果

- **正面**：面板默认可见，不再需要「点版本号 7 次 → 开发者选项 → 开开关」；插件页与插件列表少一条重复引导；开发者选项里只剩对话槽这一项用户可关的开关（默认开启）。
- **负面 / 取舍**：所有已安装插件（含不提供扩展 RPC 的）都会看到面板卡片；派生失败时按稳定诊断键（`plugin_sdui.describe_unavailable` 等）如实提示，不伪造成功，也不隐藏卡片——卡片本身就是「这个插件能不能原生操作」的答案。对话槽改为默认开启后，**所有**用户升级后都会看到 `dsh-opencode-go` 的状态胶囊（数据仍来自真实 RPC，失败显示陈旧/空态）；内置文档只是宿主代码里的白名单回退，表达力、单文档与 fail-closed 约束不变。
- **安全不变量不变**：仍然是零业务 WebView、零 JS 引擎、契约白名单校验、只读端点试跑与显式确认的动作；本次不新增权限、不放宽写门禁；内置只读文档不落盘、不写缓存、不触发任何网络或派生。
- **托管与真机验证（2026-12-03）**：全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（增量构建）；四套件 `Core 309`、`Runtime 1171`（`1168` 通过 / `3` 既有环境跳过）、`Application 208`、`Agent 564` **全部 0 失败**；`node tooling/run-node-tests.mjs tests/guest` **74 通过 / 0 失败**。真机（Xiaomi `M2007J1SC` / Android 17，[2026-12-03 真机报告](../migration/parity/2026-12-03-M2007J1SC-A17-sdui-ime-and-chat-slots.md)）已验 R1–R4（默认开启、内置回退、`ExtraInitialTab` 落 Live 页签、表单 IME `mInputShown=true`、开发者开关关闭即时隐藏与恢复、0 崩溃）。`BuiltinPluginSduiCatalogTests` 覆盖内置文档全量校验（含 C1–C8）、未知包返回 `null`、版本归一化与实例独立性；`ChatPluginSlotServiceTests` 覆盖内置回退、真实用量载荷、失败陈旧、缓存无 `chatSlots`、包内声明优先与非法清单 fail-closed（6 例）。
- **未验证（AGENTS 规则 9）**：原「转正」决策只有构建与单元测试；**2026-12-03 补充修订同样未在真机复测**——默认开启后的首屏观感、旧键删除行为、`dsh-opencode-go` 内置回退链路、`+` 按钮显隐、弹窗输入法唤起与表单焦点保持，均待真机确认。原「升级迁移路径（旧实验键 → 新键）」验收项已作废，改为「旧键被删除且新键缺省开启」。

## 验收清单（待真机执行，**尚未复测**）

1. 全新安装：插件详情页直接出现「原生插件面板」，无需开发者选项；
2. 升级安装（曾用旧版实验开关）：旧键 `exp_plugin_sdui_enabled` 被删除，开发者选项开关显示为**开**，对话页默认显示插件槽；
3. 未开启兼容模式时，插件详情页与插件列表均不再出现「页面扩展」提示；
4. 面板派生失败路径显示稳定诊断键，卡片不消失；
5. `dsh-opencode-go` 在无 Live、无缓存、无包内清单时：对话页仍出现 2 个胶囊与 2 个托盘动作，胶囊值来自真实 RPC（失败标陈旧），`sdui-cache/` 不新增内置文档；
6. 插件表单（原生面板 / 实时配置）弹窗内输入框可正常唤起输入法，字段错误回标后焦点与光标不丢失；
7. 对话页「+」按钮在仅有插件托盘动作时可见；关闭对话槽开关后隐藏且托盘自动收起。
