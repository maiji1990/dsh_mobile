# ADR-0048：原生面板转正——默认可用、移除实验开关与页面扩展提示

- **状态**：已接受（2026-12-03）
- **关联**：[ADR-0037](0037-experimental-native-plugin-sdui.md)（实验性原生面板，本 ADR 将其转正）、[ADR-0038](0038-llm-free-sdui-derivation.md)（零模型契约派生）、[ADR-0042](0042-async-probe-after-first-frame.md) / [ADR-0043](0043-ondemand-query-for-tier-two-endpoints.md)（异步试跑与按需查询）、[ADR-0047](0047-live-sdui-protocol-and-adapters.md)（Live SDUI 与内存路由栈）、[ADR-0034](0034-plugin-detail-settings-and-webui-compat.md)（插件详情与完整 WebUI 兼容模式）、[ADR-0046](0046-chat-third-party-plugin-slots.md)（对话插件槽，沿用独立实验开关）、[ADR-0021](0021-product-ui-material3.md)（Material 3）
- **依据**：`PluginDetailFragment.RenderSduiCard`、`PluginSduiActivity`、`PluginSduiViewModel` / `PluginSduiDerivationService` / `PluginSduiStore`、`UiPrefs.ChatPluginSlotsEnabled`、`PluginsAdapter`、`fragment_plugin_detail.xml`、`item_plugin_entry.xml`、`activity_developer.xml`

---

## 背景

1. **实验期已结束**。ADR-0037 把原生面板定为实验能力（默认关闭、开发者选项里的单一开关），ADR-0038 用零模型契约派生替换了 Agent 生成，ADR-0042/0043 把试跑异步化并补齐 Tier 2 按需查询，ADR-0047 增加 Live SDUI 与内存路由栈。2026-11-29、11-30、12-02 三轮 Android 17 真机证据（派生来源持久化、按源降级、表单字段级回标、缓存版本失效重建）均通过，面板已是稳定默认路径。
2. **开关有两个消费者**。开发者选项里的「实验功能：第三方插件原生面板（SDUI）」同时被插件详情页与对话页插件槽（ADR-0046）读取：`AgentConnectionScope` 把它作为 `ChatPluginSlotService` 的 `isFeatureEnabled` 委托，`ChatFragment` 也用它决定状态胶囊 / 快捷托盘 / 工具富卡片是否参与投影。转正必须先把两者解耦，否则「默认打开面板」会顺带把尚未真机验收的对话槽一起打开。
3. **页面扩展提示已失去落点**。ADR-0034 时代的「页面扩展需要完整 WebUI 兼容模式 → 前往「更多」设置」单行入口卡与插件列表条目的提示条，指向的兼容模式设置已收敛到「更多」，而原生面板现在承接了数据与操作；提示与面板入口并列反而制造噪声。

## 决策

1. **原生面板是正式功能**：插件详情页对**已安装**插件始终渲染「原生插件面板」卡片；`PluginSduiActivity` 不再校验实验开关（只校验包名）。默认行为等价于「默认打开」。
2. **移除开发者选项里的 SDUI 实验开关**。该位置改为对话页插件槽（ADR-0046）专用开关：
   - 新偏好 `chat_plugin_slots_enabled`，默认关闭；
   - `UiPrefs.ChatPluginSlotsEnabled` 首次读取时把旧键 `exp_plugin_sdui_enabled` 的值迁移过来并删除旧键，升级用户不会因为这次改动突然看到（或突然失去）对话页槽位；
   - `AgentConnectionScope` 与 `ChatFragment` 改读该新偏好，对话页行为与改动前完全一致。
3. **移除插件页的页面扩展提示**：
   - 详情页删除 `plugin_detail_webui_card` 单行入口卡（布局、渲染、点击跳转、两条 compact 文案）；
   - 插件列表删除 `plugin_item_webui_notice` 提示条与两条 hint 文案，`PluginsAdapter.Submit/Bind` 去掉 `isFullWebUiCompatActive` 参数；
   - 「含 Web 页面扩展」保留为详情页能力徽标（描述插件能力，不是引导）；完整 WebUI 入口仍在插件页菜单与「更多 → 打开完整 WebUI」。
4. **文案去实验标签**：`plugin_detail_sdui_title` 改「原生插件面板」、`plugin_sdui_title` 改「原生面板」，卡片正文去掉「开启实验开关后…」。

## 后果

- **正面**：面板默认可见，不再需要「点版本号 7 次 → 开发者选项 → 开开关」；插件页与插件列表少一条重复引导；实验开关只剩真正仍在实验的对话槽。
- **负面 / 取舍**：所有已安装插件（含不提供扩展 RPC 的）都会看到面板卡片；派生失败时按稳定诊断键（`plugin_sdui.describe_unavailable` 等）如实提示，不伪造成功，也不隐藏卡片——卡片本身就是「这个插件能不能原生操作」的答案。
- **安全不变量不变**：仍然是零业务 WebView、零 JS 引擎、契约白名单校验、只读端点试跑与显式确认的动作；本次不新增权限、不放宽写门禁。
- **未验证（AGENTS 规则 9）**：本次只有构建与单元测试，未在真机复测；升级迁移路径（旧实验键 → 对话槽偏好）需真机确认一次。

## 验收清单（待真机执行）

1. 全新安装：插件详情页直接出现「原生插件面板」，无需开发者选项；
2. 升级安装（旧版本曾开启实验开关）：对话页仍显示插件槽，开发者选项开关为开；
3. 未开启兼容模式时，插件详情页与插件列表均不再出现「页面扩展」提示；
4. 面板派生失败路径显示稳定诊断键，卡片不消失。
