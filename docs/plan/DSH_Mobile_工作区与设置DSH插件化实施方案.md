# DSH Mobile 工作区与设置 DSH 插件化实施方案与任务清单

> 依据 [ADR-0054](../ADR/0054-dsh-host-bridge-settings-workspace-plugin.md) 编排，基线为 `codex/webui-w00-baseline @ 7e70f12`。
> 遵循 `AGENTS.md` 硬性规则：不修改 DSH 内核、零 `AddJavascriptInterface`、保持 `ui_*` 唯一设备工具命名空间、保持常规 Release 零业务 WebView 门禁 `7/7`、不删除原生兜底壳。

## 1. 总体架构

```text
┌──────────────────────────────────────────────────────────────────────┐
│ 官方 DSH WebUI（受限本机容器，已通过一次性票据签发 HttpOnly Cookie）        │
│                                                                      │
│  [DSH 插件 dshmobile-host-bridge (dsh.client)]                        │
│   ├─ 插槽 1: settings.section (id: dshmobile-android-host)            │
│   │   · 偏好读写：外观主题 / 后台预热 / 手机适配 / 终端着色                 │
│   │   · 只读探测：本机宿主摘要 / 命令沙箱探测                              │
│   │   · 原生入口拉起：运行环境 / 权限与自动化 / 远程 SSH / 镜像 / 终端 / 重载│
│   └─ 插槽 2: sidebar.right.tab.files.actions (id: dshmobile-ws-act)   │
│       · 挂载到官方右侧栏文件树：从手机导入(SAF) / 原生工作区与 Git Diff     │
└───────────────────────────────┬──────────────────────────────────────┘
                                │ 同源 fetch('/__dshmobile/host/*')
                                │ Cookie(__dshmobile_portal) + Origin + same-origin
                                ▼
┌──────────────────────────────────────────────────────────────────────┐
│ C# LoopbackPortalProxy（src/DshMobile.Runtime/Hosting）               │
│  · 严格白名单拦截 /__dshmobile/host/*（绝不转发给上游 Node / Agent）     │
│  · 校验代次 / Cookie / Host / Origin / Sec-Fetch-Site / 16 KiB 上限    │
│  · 分发至 PortalHostBridgeRouter → IPortalHostBridgeHandler           │
└───────────────────────────────┬──────────────────────────────────────┘
                                ▼
┌──────────────────────────────────────────────────────────────────────┐
│ C# Android 宿主实现（src/DshMobile.Android/Bridge）                    │
│  · AndroidPortalHostBridge（零 WebView 受禁词）                        │
│  · 读写 UiPrefs（主题即时切换） / CheckCommandSandboxAsync              │
│  · 读 WorkspaceFileSystem + WorkspaceGitService 摘要                   │
│  · 主线程拉起白名单原生 Activity / SAF 导入 / 原生确认框                  │
└──────────────────────────────────────────────────────────────────────┘
```

## 2. 安全边界与红线

1. **零 JS 桥**：严禁 `AddJavascriptInterface`、`EvaluateJavascript`；`src/` 不得出现任何受禁词，`diagnostics/PortalLab/` 维持严格 2 个 `.cs` 文件。
2. **防 Agent 越权**：不向 Cordis / MCP 注册任何宿主控制工具；Agent 无法读取 `HttpOnly` 门户 Cookie，无法调用 `/__dshmobile/host/*`。
3. **白名单与路径防穿越**：
   - `POST /__dshmobile/host/prefs` 仅接受 4 个普通偏好键（`themeMode`、`eagerWarmup`、`webTouch`、`terminalHighlight`）；
   - `POST /__dshmobile/host/open-native` 仅接受 9 个白名单页面目标（`runtime`、`automation`、`remote`、`network`、`terminal`、`credentials`、`updates`、`reload_chat`、`workspace_files`）；
   - `POST /__dshmobile/host/workspace/action` 严格校验工作区相对路径（拒绝绝对路径、`..`、控制字符、空路径、越界路径）。
4. **原生生死兜底保留**：DSH 未安装/停止/崩溃时仍可直接使用原生状态页、运行管理、离线文件与终端。

## 3. 私有 HTTP 契约（`/__dshmobile/host/*`）

| 方法 | 路径 | 职责 | 关键校验与错误码 |
| --- | --- | --- | --- |
| `GET` | `/__dshmobile/host/state` | 读取宿主脱敏状态、偏好值与工作区摘要 | 仅认证门户；返回 `Cache-Control: no-store` |
| `POST` | `/__dshmobile/host/prefs` | 更新白名单普通偏好（主题/预热/手机适配/终端着色） | 需同源 `Origin`；非法键/值 → `400 HOST_BRIDGE_INVALID_FIELD`；超 `16 KiB` → `413 HOST_BRIDGE_BODY_TOO_LARGE` |
| `POST` | `/__dshmobile/host/sandbox-probe` | 触发只读命令沙箱探测 | 需同源 `Origin`；返回 `code` / `bubblewrap` / `landlock` |
| `POST` | `/__dshmobile/host/open-native` | 拉起白名单原生界面或重载确认 | 需同源 `Origin`；未知目标 → `400 HOST_BRIDGE_UNKNOWN_TARGET` |
| `GET` | `/__dshmobile/host/workspace/summary` | 读取工作区文件数、Git 变更数等脱敏摘要 | 仅认证门户；不暴露私有绝对路径外内容 |
| `POST` | `/__dshmobile/host/workspace/import` | 触发原生 SAF 文件选择器导入至工作区 | 需同源 `Origin`；经主线程打开原生 `DocumentPicker` |
| `POST` | `/__dshmobile/host/workspace/action` | 对工作区相对路径执行白名单原生动作（`open_native_diff` / `open_native_files` / `export_saf`） | 需同源 `Origin`；路径穿越 → `400 HOST_BRIDGE_INVALID_PATH` |

## 4. 分切片任务清单（P0–P4）

### P0 · 架构决策与方案落盘
- [x] **HB-00**：落盘 [ADR-0054](../ADR/0054-dsh-host-bridge-settings-workspace-plugin.md) 与本实施方案，明确安全红线、白名单端点与原生兜底边界。

### P1 · C# 运行时安全宿主桥接层（`DshMobile.Runtime`）
- [x] **HB-01**：新增 `src/DshMobile.Runtime/Hosting/PortalHostBridge.cs`（纯托管、零受禁词）：定义 `PortalHostBridgeCodes`、`PortalHostBridgeSnapshot`、`PortalWorkspaceSummary`、`PortalHostBridgeResult`、`IPortalHostBridgeHandler` 与 `PortalHostBridgeRouter`（路由白名单、偏好校验、相对路径规范化与穿越拦截、`16 KiB` 负载上限）。
- [x] **HB-02**：在 `src/DshMobile.Runtime/Hosting/LoopbackPortalProxy.cs` 增加可选 `IPortalHostBridgeHandler? HostBridge` 属性，仅在通过 Cookie + Host + Origin + `Sec-Fetch-Site != cross-site` + 代次校验后拦截 `/__dshmobile/host/*` 并直接由 C# 返回 JSON（绝不转发上游 Node）；同步在 `PortalNavigation.cs` 精确放行 `/__dshmobile/host/*` 白名单路径（维持 `token=`/`nonce=`/`..`/`%` 拒绝）。
- [x] **HB-03**：新增 `tests/DshMobile.Runtime.Tests/PortalHostBridgeTests.cs`，覆盖未认证 `401`、缺/错 `Origin` `403`、`cross-site` `403`、未知路径 `404`、错方法 `405`、超大请求体 `413`、非法偏好键/值 `400`、`../` 路径穿越 `400`，以及 7 个白名单端点端到端往返成功且绝不向上游转发/不泄漏凭据。

### P2 · Android 宿主桥接实现与 `PortalLab` 挂载（`DshMobile.Android`）
- [x] **HB-04**：新增 `src/DshMobile.Android/Bridge/AndroidPortalHostBridge.cs`（零 WebView 受禁词）：实现 `IPortalHostBridgeHandler`，对接 `UiPrefs`（含主题切换即时通知主线程生效）、`BridgeHost.CheckCommandSandboxAsync()`、`WorkspaceFileSystem` / `WorkspaceGitService` 摘要，以及主线程白名单原生页面拉起（`RuntimeActivity` / `AutomationActivity` / `RemoteActivity` / `NetworkSettingsActivity` / `TerminalActivity` / `CredentialsActivity` / `MainActivity` 切工作区 / `DiffReviewActivity` / 重载确认）。
- [x] **HB-05**：在 `diagnostics/PortalLab/PortalSurface.cs` 的 `BeginDiagnosticPortal` 挂载 `HostBridge`（保持 `diagnostics/PortalLab/` 仅 2 个 `.cs` 文件、零业务 WebView 门禁 `7/7` 全绿）。

### P3 · DSH 托管插件 `dshmobile-host-bridge`（设置 + 工作区统一风格）
- [x] **HB-06**：新增嵌入资源 `src/DshMobile.Runtime/Plugins/HostBridge/`（`package.json`、`index.js`、`client.js`）：
  - `client.js` 按 DSH `0.3.0-rc.3` 模块格式（`window.__ModuleLoader__.load`）使用运行时 `react` 与 `@deepseek-ai/dsh-client-ui-primitives/client` 注册：
    1. `settings.section`（`id: 'dshmobile-android-host'`，标题「应用与手机」）：外观主题、后台预热、手机适配、终端着色实时读写 + 沙箱探测 + 原生管理/权限/SSH/网络/终端/重载入口；
    2. `sidebar.right.tab.files.actions`（`id: 'dshmobile-workspace-android'`）：官方文件栏挂接「从手机导入」与「原生文件与 Diff」快捷按钮；
  - 所有网络请求仅调用同源 `/__dshmobile/host/*`，严格处理离线/非回环/异常降级，卸载时零资源泄漏。
- [x] **HB-07**：新增 `src/DshMobile.Runtime/Plugins/HostBridgePlugin.cs`（沿用 `ResponsivePlugin` 幂等安装、冲突拒绝、SHA-256 钉值、版本兼容门禁与启动 `--patch` 挂载），接入 `DshMobile.Runtime.csproj` 嵌入资源与 `DshHost.cs` / `ProotCommandBuilder.cs` 启动参数（仅在完整 Web 主模式且兼容核验通过时挂载，未知上游版本自动跳过）。
- [x] **HB-08**：新增 C# 测试 `tests/DshMobile.Runtime.Tests/HostBridgePluginTests.cs` 与 Node 测试 `tests/tooling/host-bridge-plugin.test.mjs`（验证插件安装幂等/冲突拒绝/错哈希降级、两个官方插槽注册、状态读写、错误隔离与多次装卸零泄漏）。

### P4 · 宿主全量验证与 Android 17 真机端到端验收
- [x] **HB-09**：宿主全量测试（Core / Runtime / Application / Agent / guest / tooling）+ 常规与隔离包编译 + 零业务 WebView 门禁 `7/7` 全绿。
- [x] **HB-10**：打包最新 `webcheck` 覆盖安装到真机 `4bf97d61`，实测：
  - DSH 官方设置页出现「应用与手机」分区，风格与官方一致；
  - 在 DSH 设置页内修改偏好开关可真实落盘到 C# `UiPrefs` 并生效，执行命令沙箱探测返回真实结果，点击原生管理入口可拉起对应 Android 页面且不崩不掉会话；
  - DSH 右侧栏工作区文件树出现 Android 扩展按钮且可调用 C# 宿主动作；
  - 核查 `dshmobile-ui.xml`、零敏感日志泄露、`FATAL=0`、`ANR=0`，更新 `MIGRATION.md` 与脱敏真机报告并提交推送。
