# DSH Mobile 原生 WebView 正式转正与全功能插件配置中心实施方案（R0–R4）

> 依据 [ADR-0055](../ADR/0055-native-webview-first-and-plugin-settings-hub.md) 编排，基线为 `codex/webui-w00-baseline @ 3771941`。
> 遵循 `AGENTS.md` 硬性规则：不修改 DSH 内核、零 `AddJavascriptInterface` / `EvaluateJavascript`、保持 `ui_*` 唯一设备工具命名空间、保留 Relay 写审批与 SSH Keystore / 指纹原生安全信任根、保留极简「启动/下载/装前镜像/应急终端」原生底座。

## 1. 目标态边界

| 层 | 保留 / 承接的职责 | 裁撤的旧职责 |
| --- | --- | --- |
| **原生启动与下载壳（`MainActivity`）** | 运行层在线下载安装 / 本地导入 / 进度 / 回滚、一键启动 DSH、装前极简「镜像与代理」弹窗、故障日志展开、角落极简「应急终端」入口 | 底部三栏导航、原生聊天/会话、原生插件/SDUI、原生凭据、原生大设置页、原生文件管理页 |
| **受限原生 WebView（`src/DshMobile.Android/Portal/`）** | 常规 Debug & Release 默认全屏承载官方 DSH WebUI；单层安全区与 IME 避让；两层手势返回；受控图片上传与 SAF 导出；外链确认框 | `DshPortalLab` 隔离编译与 `webcheck` 专属包限制、外部浏览器/Custom Tabs 绕行 |
| **DSH 插件「应用与手机」（`dshmobile-host-bridge`）** | 外观与体验、运行与更新（含日志/沙箱/启停/重启/应急终端）、网络与镜像全功能、权限与自动化（状态+策略+直达系统授权）、远程 SSH 管理、右侧栏 SAF 导入/导出 | — |
| **原生后台与安全弹窗** | `HarnessForegroundService`、SAF `OpenDocument`/`CreateDocument`、系统无障碍/悬浮窗/Shizuku/通知/局域网授权跳转、`RelayApprovalConfirmActivity`、SSH 未知/变更主机指纹原生确认框、`TerminalActivity`（应急终端） | `NetworkSettingsActivity`、`AutomationActivity`、`RemoteActivity`、`CredentialsActivity`、`PluginsActivity`、`ChatActivity`、`MoreFragment`、`FilesFragment` 等 |

## 2. 分切片任务清单（R0–R4）

### R0 · 架构定稿、原生 WebView 转正与安全门禁升级
- [x] **R0-01**：落盘 [ADR-0055](../ADR/0055-native-webview-first-and-plugin-settings-hub.md) 与本实施方案。
- [x] **R0-02**：将 `diagnostics/PortalLab/PortalSurface.cs`、`PortalFiles.cs`、`portal_panel.xml` 正式迁入 `src/DshMobile.Android/Portal/` 与 `src/DshMobile.Android/Resources/layout/portal_panel.xml`；移除 `DshMobile.Android.csproj` 中的 `DshPortalLab` 隔离条件与 `#if DSH_PORTAL_LAB` 宏门控，使常规 Debug 与 Release 均内置受限原生 WebView（并默认启用应用内 WebUI 模式）。
- [x] **R0-03**：将 `NoBusinessWebViewGateTests` 升级为 `RestrictedWebViewSecurityGateTests`（同时保留对旧有害桥接/外部旧栈的永久拒绝），锁定唯一构造点、零 `AddJavascriptInterface`/`EvaluateJavascript`、全部 WebView 安全开关与 Release 零调试开关；验证常规 Debug 与 Release 编译全绿。

### R1 · 宿主桥接全功能白名单 API（`DshMobile.Runtime` + `DshMobile.Android`）
- [x] **R1-01**：扩充 `src/DshMobile.Runtime/Hosting/PortalHostBridge.cs` 与 `PortalNavigation.cs` 白名单路由与严格校验模型：
  - 运行与更新：`GET /runtime/info`、`GET /runtime/logs`、`POST /runtime/channel`、`POST /runtime/check-update`、`POST /runtime/restart`、`POST /runtime/stop`、`POST /runtime/apply-update`；
  - 网络与镜像：`GET /network/state`、`POST /network/probe`、`POST /network/config`、`POST /network/sources/upsert`、`POST /network/sources/delete`；
  - 权限与自动化：`GET /automation/state`、`POST /automation/policy`、`POST /automation/request-permission`；
  - 远程 SSH：`GET /remote/state`、`POST /remote/hosts/upsert`、`POST /remote/hosts/delete`、`POST /remote/connect`、`POST /remote/disconnect`；
  - 工作区 SAF：`POST /workspace/import`、`POST /workspace/action`（由 `MainActivity` 直接承接 SAF，解耦对 `FilesFragment` 的依赖）。
- [x] **R1-02**：在 `src/DshMobile.Android/Bridge/AndroidPortalHostBridge.cs` 完整实现以上全部 C# 桥接处理器（含 SSH 未知/变更主机指纹原生确认框、系统权限 Intent 直达、`MainActivity` 直出 SAF 导入导出、停机/更新自动退回启动页）。
- [x] **R1-03**：在 `tests/DshMobile.Runtime.Tests/PortalHostBridgeTests.cs` 补全全部新路由的契约测试、负例安全校验（非法 URL/越权 target/跨源/超 16 KiB/零上游转发/零敏感凭据泄露）。

### R2 · DSH 插件「应用与手机」全功能配置中心（`dshmobile-host-bridge`）
- [ ] **R2-01**：升级 `src/DshMobile.Runtime/Plugins/HostBridge/client.js`：采用官方 `SegmentedControl` / 卡片分组呈现 **外观与体验 / 运行与更新 / 网络与镜像 / 权限与自动化 / 远程 SSH** 五大模块，支持表单校验、加载态、延迟胶囊、一键跳转系统授权与 SSH 公钥复制；右侧栏保留「从手机导入」与「导出文件」SAF 快捷按钮；继续保持两层手势返回与 20 轮装卸零泄漏。
- [ ] **R2-02**：更新 `HostBridgePlugin.cs` 资源钉值与历史升级链（保留对旧已安装版本的原地原子升级），同步更新 `HostBridgePluginTests.cs` 与 `tests/tooling/host-bridge-plugin.test.mjs` 完整测试五大配置模块交互与错误隔离。

### R3 · 极简原生外壳重构（只保留下载 + 启动 + 装前镜像 + 应急终端）
- [ ] **R3-01**：新增/重构原生启动与下载界面布局（`activity_main.xml` 与启动覆盖层）：移除底部三栏导航与宽屏侧轨，仅保留双态切换——**原生「启动与下载页」**（运行层状态/在线下载与进度/本地导入/回滚/一键启动 DSH/故障日志折叠卡/装前「镜像与代理」极简 BottomSheet/角落「应急终端」按钮）↔ **全屏受限原生 WebView**。
- [ ] **R3-02**：确保 `MainActivity` 独立承接 SAF 文件导入导出、外链确认、SSH 指纹确认弹窗与启动/下载/恢复生命周期，不依赖任何原生业务 Fragment（`FilesFragment`/`MoreFragment`/`ChatsFragment`）。
- [ ] **R3-03**：更新 `SafeAreaImePolicy` 与对应单测，确保启动页与全屏 WebView 的安全区、IME 单层避让、两层手势返回全绿。

### R4 · 裁撤冗余原生业务层、更新文档与正式 Release 真机验收
- [ ] **R4-01**：安全清理已无消费者的原生 UI 与 `DshMobile.Agent`（按真实引用盘点：`Chats/`、`Chat/`、`Plugins/`、`Credentials/`、`More/`、`FilesFragment`、`WorkspaceEditorActivity`、`NetworkSettingsActivity`、`AutomationActivity`、`RemoteActivity`、`CustomTabsPortalLauncher` 等，确保 `Relay`/`Runtime`/`Application`/`Core`/`TerminalActivity` 零受损）。
- [ ] **R4-02**：同步更新 `AGENTS.md`、`docs/ARCHITECTURE.md`、`docs/SECURITY.md`、`docs/MIGRATION.md`、`DshMobile.slnx` 与相关测试集。
- [ ] **R4-03**：跑通全量宿主回归测试 + `RestrictedWebViewSecurityGateTests` + **正式签名 Release APK** 构建与 Android 17 真机（`4bf97d61`）全链路验收（含启动页下载/镜像/应急终端、进入 DSH 后五大插件配置模块实测、手势返回、日志零敏感泄露、`FATAL=0`、`ANR=0`），归档真机报告并推送远程分支。
