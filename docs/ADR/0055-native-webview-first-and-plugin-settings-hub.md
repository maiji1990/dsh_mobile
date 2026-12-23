# ADR-0055：正式允许受限 Android 原生 WebView 作为唯一主界面并将全部配置迁入 DSH 插件

- **状态**：已接受（取代 [ADR-0033](0033-native-first-no-webview.md)、[ADR-0051](0051-webui-diagnostic-scope.md) 的诊断隔离限制，扩展 [ADR-0054](0054-dsh-host-bridge-settings-workspace-plugin.md)）
- **日期**：2026-12-23
- **关联**：[ADR-0007](0007-source-ownership-csharp-first.md)、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)、[ADR-0050](0050-official-webui-android-host.md)、[ADR-0052](0052-webui-guest-and-responsive.md)、[ADR-0053](0053-inline-chat-lifecycle.md)、[ADR-0054](0054-dsh-host-bridge-settings-workspace-plugin.md)

## 背景

在 [ADR-0054](0054-dsh-host-bridge-settings-workspace-plugin.md) 完成 DSH 官方插槽插件 `dshmobile-host-bridge`、沉浸式底栏自动隐显以及两层手势返回真机闭环后，应用内直接承载 DSH 官方 WebUI 的体验已经成熟且与官方设计语言完全一致。

继续维持“常规 Release 零 WebView + 全套原生聊天/插件/SDUI/设置双轨并行”带来显著的维护成本与视觉割裂。项目负责人已正式拍板：
1. **允许内置 Android 原生 `Android.Webkit.WebView` 作为常规 Debug 与 Release 的正式唯一主界面容器**；
2. **全部宿主机配置（外观偏好、网络与镜像、运行与更新、权限与自动化、远程 SSH 主机管理）全部迁入 DSH 插件「应用与手机」中操作**；
3. **原生 Android 外壳收敛为极简底座**：仅保留「运行层下载/导入/回滚 + DSH 启动/恢复 + 装前镜像源弹窗 + 离线应急终端入口」，以及后台保活、系统授权跳转和安全确认弹窗。

## 决策

### 1. 受限原生 `WebView` 正式转正（Debug 与 Release 默认启用）
- 将 `diagnostics/PortalLab/PortalSurface.cs`、`PortalFiles.cs` 与 `portal_panel.xml` 正式转正迁入 `src/DshMobile.Android/Portal/`，取消 `DshPortalLab` 与 `io.github.maiji1990.dshmobile.webcheck` 隔离编译条件。
- 常规 Debug 与 Release 默认启用 Web 主模式（全屏受限原生 `WebView`），不再通过外部浏览器 / Custom Tabs 绕行本机 WebUI。

### 2. 安全红线不降反升：`RestrictedWebViewSecurityGateTests`
原 `NoBusinessWebViewGateTests` 转型为受限 WebView 安全门禁，永久以 CI 单测强制锁定以下安全底线：
1. **单一构造点**：全仓只允许 `src/DshMobile.Android/Portal/` 内唯一安全工厂存在 `new Android.Webkit.WebView(context)`；布局 XML 禁止声明 `<WebView>` 或 `<android.webkit.WebView>`；
2. **严禁 JS 桥与任意脚本注入**：全仓（源码、DEX）永久禁止 `AddJavascriptInterface` / `addJavascriptInterface` 与 `EvaluateJavascript` / `evaluateJavascript`；
3. **永久安全配置**：`AllowFileAccess = false`、`AllowContentAccess = false`、`AllowFileAccessFromFileURLs = false`、`AllowUniversalAccessFromFileURLs = false`、`MixedContentMode = NeverAllow`、`JavaScriptCanOpenWindowsAutomatically = false`、`SetAcceptThirdPartyCookies(false)`、`SetWebContentsDebuggingEnabled(false)`；
4. **唯一跨层通道**：插件调用 C# 仅允许通过已认证同源回环路由 `/__dshmobile/host/*`（由 `LoopbackPortalProxy` 直接拦截，绝不转发上游 Node，维持 Cookie + Host + Origin + `Sec-Fetch-Site` + `16 KiB` 上限 + 严格白名单校验）；
5. **防 Agent 越权**：绝不向 Cordis / MCP 注册任何宿主控制工具，`ui_*` 保持唯一设备工具命名空间；
6. **原生安全信任根不可削弱**：
   - Relay 手机自动化高危写审批继续由原生 `RelayApprovalConfirmActivity` / 系统通知承接；
   - SSH 不可导出私钥保留在 `AndroidKeyStore`，首次或变更主机指纹确认必须经原生确认弹窗放行。

### 3. 全功能配置中心迁入 DSH 插件 `dshmobile-host-bridge`
在 `settings.section`（「应用与手机」）内提供 5 个分组面板，并在 `sidebar.right.tab.files.actions` 提供工作区 SAF 导入/导出快捷动作：
- **外观与体验**：主题（系统/浅色/深色）、后台静默预热、手机触控适配、终端语义着色；
- **运行与更新**：版本与状态、更新通道（稳定/预览）、检查更新与说明、只读沙箱探测、脱敏运行日志、重启 DSH、停止 DSH（停机后自动切回原生启动页）、触发下载更新、打开应急终端；
- **网络与镜像**：自动测速、立即测速与延迟展示、GitHub/npm 镜像启停、自定义源增删改（含保存前测速）、HTTP 代理配置；
- **权限与自动化**：无障碍 / 悬浮窗 / Shizuku / 通知 / 局域网实时状态、自动化策略开关、一键直达对应 Android 系统授权页；
- **远程 SSH**：展示并复制本机公钥、远程主机增删改、连接/断开（未知或变更指纹弹原生确认框）。

### 4. 原生外壳收敛与冗余业务层裁撤
- `MainActivity` 收敛为无底栏双态容器：**原生「启动与下载页」**（含首次装前「镜像源与代理」弹窗、本地导入、回滚、故障日志、以及角落极简「应急终端」入口）↔ **沉浸式全屏官方 DSH WebView**；
- 保留 `DshMobile.Native`、`DshMobile.Runtime`、`DshMobile.Application`、`DshMobile.Core`、`TerminalActivity`（应急终端）、`HarnessForegroundService`、`RelayApprovalConfirmActivity` 及 Android 系统能力桥；
- 在 R1–R3 功能全量迁入并验证后，于 R4 按依赖清理无消费者的原生聊天、原生插件商店、SDUI 派生器、原生凭据、原生文件编辑器与旧设置页面（`Chats/`、`Chat/`、`Plugins/`、`Credentials/`、`More/`、`NetworkSettingsActivity`、`AutomationActivity`、`RemoteActivity`、`FilesFragment`、`CustomTabsPortalLauncher` 及 `DshMobile.Agent`）。

## 后果

- **正面**：统一单一产品形态，彻底消除双套 UI 维护负担与视觉割裂；常规 Release 即可直接享受官方 DSH 完整界面、全功能配置插件与两层手势返回。
- **代价与要求**：上游 DSH 升级时仍需按 `HostBridgePlugin.Compatible` 核对核心模块哈希；常规 Release 正式引入 Android 系统 WebView 引擎依赖，缺引擎设备需通过原生启动页明确提示并保留应急终端兜底。
