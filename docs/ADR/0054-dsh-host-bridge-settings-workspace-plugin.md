# ADR-0054：以 DSH 标准插槽插件统一工作区与常规设置并通过受控回环桥调用 C# 宿主

- **状态**：已接受（仅在 `DSH_PORTAL_LAB` 受限诊断包启用；不改变常规 Release 零业务 WebView 门禁与 W18 `HOLD_DEFAULT` / W19 `HOLD_RETIREMENT` 结论）
- **日期**：2026-12-23
- **关联**：[ADR-0007](0007-source-ownership-csharp-first.md)、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)、[ADR-0050](0050-official-webui-android-host.md)、[ADR-0051](0051-webui-diagnostic-scope.md)、[ADR-0052](0052-webui-guest-and-responsive.md)、[ADR-0053](0053-inline-chat-lifecycle.md)

## 背景

在应用内运行官方 DSH WebUI 后，顶部/底部的原生「工作区」与「设置」标签页与 DSH 官方 WebUI 存在明显的视觉与交互割裂。DSH `0.3.0-rc.3` 已内置官方工作区文件树（`@deepseek-ai/dsh-client-ui-sidebar-files` + `dsh-client-ui-sidebar-documentpreview` + `dsh-workspace-changes`）与标准设置插槽（`@deepseek-ai/dsh-client-ui-settings` 的 `settings.section`、`sidebar.right.tab.files.actions`），支持通过官方 `dsh.client` 插件扩展界面并复用 `@deepseek-ai/dsh-client-ui-primitives/client` 保持完全一致的视觉风格。

但存在两条硬性底线不可突破：
1. **严禁 `WebView.AddJavascriptInterface` / 通用 JS 桥**（`SECURITY.md`、`NoBusinessWebViewGateTests`）；
2. **严禁移除原生兜底与安全信任根**：当 DSH 未安装、已停止、换层故障或渲染器崩溃时，用户必须能通过原生壳恢复；设备自动化审批、SSH Keystore 私钥与主机指纹、运行层安装/升级/回滚绝不可由网页层静默绕过。

## 决策

1. **双层职责划分**：
   - **DSH 插件层（`dshmobile-host-bridge`，受管嵌入包）**：
     - 向 `settings.section` 注册「应用与手机」设置页，承接日常偏好（主题外观、后台预热、手机触摸适配、终端语义着色）、只读状态摘要、只读命令沙箱探测，以及高危/生命周期能力的原生界面拉起入口；
     - 向 `sidebar.right.tab.files.actions` 注册 Android 工作区扩展动作（从手机 SAF 导入文件、导出/分享、打开原生 Git Diff 审查），直接与官方右侧栏文件树融为一体。
   - **原生 C# 兜底壳（继续完整保留）**：
     - 保留运行环境安装/更新/启停、Relay 权限与逐次写审批、远程 SSH Keystore、离线终端与离线文件管理；
     - 高危动作从插件点击后，由 C# 宿主在 Android 主线程拉起对应原生 Activity / `DocumentPicker` / `AlertDialog` 二次确认，网页侧无法自批。
2. **唯一允许的跨层通道：`LoopbackPortalProxy` 私有同源路由 `/__dshmobile/host/*`**：
   - 所有插件到 C# 的请求仅通过已鉴权的同源回环门户前缀 `/__dshmobile/host/*` 发送，由 `LoopbackPortalProxy` 在 C# 进程内直接拦截并分发给 `IPortalHostBridgeHandler`，**绝不转发给上游 Node / DSH 进程**；
   - 继承 W04/W07 全套安全约束：仅受限本机门户且当前代次有效时放行；必须携带有效 `HttpOnly` `__dshmobile_portal` Cookie；写请求（`POST`）强校验同源 `Origin` 与 `Sec-Fetch-Site != cross-site`；请求体上限 `16 KiB`；严格路由白名单、偏好字段白名单、工作区相对路径防穿越；所有响应固定 `Cache-Control: no-store`、`Referrer-Policy: no-referrer`、`X-Content-Type-Options: nosniff`；
   - **不注册任何 Cordis/MCP 工具**：LLM Agent 与 PRoot 进程拿不到门户 Cookie，天然杜绝 Prompt Injection 越权调用宿主设置或打开原生页。
3. **零污染安装与可撤回机制**：
   - 插件包 `dshmobile-host-bridge` 沿用 `ResponsivePlugin` 的嵌入资源 SHA-256 钉值、目标冲突拒绝、不修改用户 `cordis.patch.yml` / `package.json`、仅通过启动 `--patch` 挂载的受管模式；
   - 仅在已核验兼容的 DSH `0.3.0-rc.3` 核心 UI 模块字节匹配时启用，未知版本自动跳过且不阻断基础 WebUI；
   - `diagnostics/PortalLab/` 继续严格维持 2 个 `.cs` 文件与 1 处 `new AView(context)`；`src/` 继续维持零业务 WebView 门禁 `7/7`。

## 后果

- **正面**：在应用内官方 WebUI 中即可一站式完成日常设置与工作区文件操作，界面与主题 100% 统一；通信链路零 `AddJavascriptInterface`、不经过 PRoot 二次转发、且对 Agent 不可见。
- **代价与约束**：插件前端依赖 DSH `0.3.0-rc.3` 的 `settings.section` 与 `sidebar.right.tab.files.actions` 契约，后续上游升级需同步在 W17 核对并更新模块哈希钉值；离线或故障时仍需保留原生壳作为安全退路。
