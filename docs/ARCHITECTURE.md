# 架构概览

[ADR-0056](ADR/0056-droidspaces-local-backend.md) 与 [ADR-0057](ADR/0057-native-chroot-backend.md) 为本机 DSH 增加两个可选 Root 后端。启动页经 `RuntimeCoordinator` 在停机状态切换，冷启动默认使用 PRoot。三者共用本机 Node、DSH、工作区、启动令牌、回环代理和受限 WebUI。应急 PTY 仅支持 PRoot。

- [chroot](CHROOT.md) 复用已安装的 Debian。APK 安装区内的独立 PIE 建立私有挂载并降至应用 UID 后才接收 argv。C# 保留会话、协议、错误处理和停机控制。
- [Droidspaces](DROIDSPACES.md) 通过固定本机 CLI 在已启动的专用容器内运行普通用户进程。

> [ADR-0055](ADR/0055-native-webview-first-and-plugin-settings-hub.md)（R0–R4）起，常规 Debug 与 Release 已正式允许受限原生 `Android.Webkit.WebView`（唯一工厂 `src/DshMobile.Android/Portal/PortalSurface.cs`）作为唯一主界面，默认启用应用内 Web 主模式；不再依赖 `DshPortalLab` 隔离包或外部 Custom Tabs 绕行本机 WebUI。全功能宿主机配置迁入 DSH 插件 `dshmobile-host-bridge`。
>
> [ADR-0050](ADR/0050-official-webui-android-host.md) W01 已定义运行配置与页面选择的契约；[ADR-0036](ADR/0036-in-app-custom-tabs-and-loopback-portal-proxy.md) 的回环门户仍作为页面传输底座。

### 页面切换契约（W01）

[WebUiSwitch](../src/DshMobile.Application/Runtime/WebUiMode.cs) 只计算下一步，运行操作由调用方串行执行。运行锁之外等待用户或页面，重新进入时同时校验代次和被确认的步骤。下表是策略测试边界，容器接线见 `src/DshMobile.Android/Bridge/BridgeHost.WebUi.cs`。

| 事件 | 当前状态 | 后续动作 |
|---|---|---|
| 请求、确认 | Idle → Confirm | 校验能力与忙状态，确认前取消保持原选择 |
| 冻结、吊销完成 | Revoke | 本机配置相同则复用，未启动则 Start，配置不同则先 Stop。远程不动本机进程 |
| 停机完成、启动完成 | Stop → Start | 只有收到停止成功才允许新起进程，原生入口直接 Open，网页先 Authenticate |
| 页面成功 | Open → Idle | 仅本机更新上次成功组合，忽略过期回调 |
| 失败、取消 | Recover | 保留上次成功组合并阻止重复切换。恢复前按进程实况重新核对 |
| 主机或令牌代次失效 | 任意 → Idle | 废弃旧回调并重新读取运行实况，不能复用原页面 |

权威设计见 [plan/DSH_Mobile_NET11_完整架构与实施方案.md](plan/DSH_Mobile_NET11_完整架构与实施方案.md)。本文记录**当前代码实际落地**的部分。

> 长期路线为 [ADR-0007](ADR/0007-source-ownership-csharp-first.md)（C#-first）。PR-10（[ADR-0018](ADR/0018-remove-dshbox.md)）删除了过渡期的
> DSHBox 子模块、Bridge AAR、`DshNativeFacade` / Kotlin 旧桥与全部影子比对；过渡期结构见本文件在 `128c2ea` 及之前的版本。

## 分层

```text
DshMobile.Android (net11.0-android)   无底栏两态极简原生底座：MainActivity（启动与下载页 / 装前「镜像与代理」BottomSheet / 故障日志 /
        │                             角落应急终端 ↔ Portal/ 全屏受限原生 WebView）、Terminal/（应急终端）、
        │                             Files/（SAF 导入导出与 DiffReviewActivity）、Automation/Relay/、Remote/（Keystore / SSH）、
        │                             Bridge/BridgeHost（纯 C# 组合根）& AndroidPortalHostBridge、HarnessForegroundService、
        │                             SystemGovernanceMonitor
        │ Microsoft.Extensions.DependencyInjection（AddDshMobileApplication）
DshMobile.Application (net11.0)       RuntimeCoordinator：状态机 + journal、DshHost 启停、导入 / 准备 / 回滚 / 更新探测、
        │                             WorkLeaseManager / IdleStopPolicy / HeatTierPolicy / WarmupPolicy、HomeStatus、PtyProbe
DshMobile.Runtime (net11.0)           RuntimeState / FileRuntimeJournal、RuntimeStatusReader、Plugins（L0/L1 受控命令、
        │                             HostBridgePlugin `dshmobile-host-bridge`）、
        │                             Bundle/* · Layers/* · Guest/* · Hosting/*（DshHost、DshTokenRevisionTracker、ProbeHealthAsync）、
        │                             PortalHostBridge（27 条 `/__dshmobile/host/*` 白名单路由）、LoopbackPortalProxy、
        │                             Supervision/*（NativeOrphanReaper、PhantomProcessMonitor）、Automation/*（Relay、ui_*）、
        │                             Remote/*（SSH.NET、主机密钥固定、IDshTokenSource 回环接入）
DshMobile.Native (net11.0)            NativeExecutablePolicy（W^X）、NativePty / Posix（libdshmobile_native P/Invoke）
DshMobile.Core (net11.0)              Contracts（ProbeResult、RemoteHost* 等）、StartupTrace、WorkspaceFileSystem / WorkspaceProvider V2
```

| 项目 | 测试 |
|---|---|
| `DshMobile.Core` | `tests/DshMobile.Core.Tests`：工作区文件系统与 Provider V2（回收站、冲突检测、归档安全、Git 状态） |
| `DshMobile.Runtime` / `DshMobile.Native` | `tests/DshMobile.Runtime.Tests`：共享向量、钉值测试（`UpstreamPinnedValuesTests` 等）、`DshTokenRevisionTracker`、状态机/journal、层包、孤儿回收/32 预算、Relay、远程 SSH；并含原 `Quality/` 全仓库安全与架构门禁（`NoBusinessWebViewGateTests` / `RestrictedPortal_IsTheOnlyWebViewFactory`、`ArchitectureBoundaryTests` 等） |
| `DshMobile.Application` | `tests/DshMobile.Application.Tests`：协调器、在线更新与探针回滚、`WorkLeaseManager`/`IdleStopPolicy`/`HeatTierPolicy`、`HomeStatus`、PTY 自检 |
| guest 脚本 | `tests/guest`（node）：`ui-facade.mjs`、`dsh-e2e.mjs`、`startup-fs-cache-shim.mjs` 回归 |

**原生终端（[ADR-0041](ADR/0041-native-terminal-termux-port.md)，实施中）**：`DshMobile.Core.Terminal`（解析 / 屏幕 / 宽度 / 键盘，纯托管、零 Android 引用）与 `DshMobile.Android.Terminal`（Renderer / View / IME / 选择）按 PR-TERM-1..5 引入；`TerminalActivity` 从原生启动页角落「应急终端」按钮，或 DSH 插件 `dshmobile-host-bridge` 的 `/__dshmobile/host/open-native`（target=`terminal`）进入，不再经旧三栏「更多 → 功能 → 终端」。
**终端语义着色（[ADR-0046](ADR/0046-terminal-semantic-highlighting.md)）**：guest 托管 rc 发射 OSC 133 A/B/C/D 语义边界，emulator 只把它记成行元数据；`DshMobile.Core.Terminal.Highlighting` 在 `CopyViewport()` 与渲染器之间生成**只读** ANSI 0–15 叠加层（输入词法 + Chroma，输出 ChromaTerm 规则），备用屏整屏跳过，缓冲区、`Reflow` 与选区不受影响。

## 三类边界

1. **C# 控制面与系统集成**（`src/`）：`DshMobile.Agent` 与旧三栏原生业务界面（`Chats/`、`Chat/`、`Plugins/`、`Credentials/`、`More/` 等）已随 ADR-0055 R4 裁撤；系统治理、Relay（无障碍 / Direct / Shizuku 后端、审批）、远程 SSH；主界面仅由 `PortalSurface` 受限工厂承载，绝不引入 `AddJavascriptInterface` / `EvaluateJavascript`。
2. **最小原生层**（`native/`，NDK 27）：`libdshmobile_native.so`（PTY、进程组）、`libdshmobile_chroot.so`（独立 PIE，ADR-0057）与自建 PRoot / loader / talloc / shmem（ADR-0014）；
   Shizuku 用户服务为最小 Java 类（ADR-0009）。
3. **Node Harness 执行面**（Debian/PRoot 内的官方 DSH）：原样运行，通过受控 `--patch` 与 `ui_*` 使用手机能力，原生侧通过 `/api` + `/api/remote.mux` 与之交互。

## 运行时

```text
MainActivity ─▶ BridgeHost ─▶ RuntimeCoordinator ─▶ DshHost ─▶ exec nativeLibraryDir/libproot.so
     │                                                   ▼
     └─ AndroidForegroundService (specialUse)   PRoot → Debian 13 → Node 24 → DSH (web, 127.0.0.1:3080)
```

- APK 携带 `assets/runtime/android-side.tar.zst`；base / node 由运行环境包导入（`LayerInstaller`），DSH 层不进 APK（ADR-0027：设备端导入 `runtime.import.dsh` 或在线更新）。
- APK 还携带原样复制自 DSHBox v1.5.1 的 guest 资产（链接垫片、corepack 缓存），由 `GuestAssetProvisioner` 在每次 guest 使用前确保到位。
- `extractNativeLibs=true`：PRoot 以可执行文件方式从 nativeLibraryDir 启动（W^X）。

## 受限 WebView 与宿主桥接入口（[ADR-0055](ADR/0055-native-webview-first-and-plugin-settings-hub.md)）

- `DshMobile.Agent` 与旧三栏原生业务界面已裁撤；主界面由 `PortalSurface` 唯一受限工厂承载，绝不引入 `AddJavascriptInterface` / `EvaluateJavascript`（由 `NoBusinessWebViewGateTests` / `RestrictedPortal_IsTheOnlyWebViewFactory` 永久锁定）。`LoopbackPortalProxy` 一次性票据仍由 `IDshTokenSource` 内存持有 launch token、`DshTokenRevisionTracker` 跟踪代次，不落盘、不写日志。
- 插件仅通过回环代理 `/__dshmobile/host/*` 白名单路由调用 `AndroidPortalHostBridge`（路由定义见 `PortalHostBridge`）。
- 页面内外部 `http(s)` 链接经原生确认框后交由受控系统浏览器（`Intent.ActionView` + `CategoryBrowsable`）打开。

## 线程与生命周期

- 协调器的运行时操作由一把 `SemaphoreSlim` 串行；后台结果回到 UI 线程更新界面，UI 线程不等待运行时操作。
- C# 宿主拥有进程以实际存活为准（含健康循环放弃、停止残留）；停止失败保留前台服务以免孤儿进程。

## 禁止的架构

见方案 3.1 节：C# 自建 Agent Loop、直读 DSH 私有存储、把 PRoot 视为安全隔离、双 AccessibilityService、默认授予 ADB/Root。

### 本机 Web profile 的启动边界（W02）

[启动契约](migration/parity/2026-12-21-webui-W02.md)：本机与完整配置共同使用 `--profile web --no-open`，非空覆盖层按既有顺序插在二者之间；健康循环冻结本次实际配置，独立更新探测重新取偏好且在取消时清理进程，远程命令维持原契约。

### 宿主和页面就绪（W03）

[独立就绪状态](migration/parity/2026-12-21-webui-W03.md)随本机进程、凭据代次重置。只有完整配置的健康宿主、HTTP 200–299 或 401、同代令牌同时成立才可签票；门户认证、页面交互与可选的只读观察分别报告，不写 journal。Web 主模式不启动旧原生答复握手；旧握手失败仍终止启动。

### Web 主模式的工作与保活（W06）

[W06 对照](migration/parity/2026-12-21-M2007J1SC-A17-webui-W06/README.md)：SDUI 不在主模式启动时安装；已知受管激活项仅用临时补丁停用，文件归属不明则保留。门户上传与打开终端分别占用工作租约；停机判断同时复核门户近期活动、终端数和已知空闲状态，网页任务未知时不自动停机。[Relay 审批补验](migration/parity/2026-12-21-webui-W05-W06-relay.md)：宿主经 RelayHostPlatform 提供逐次审批策略和租约工厂，设备审批不经过网页。

[ADR-0051](ADR/0051-webui-diagnostic-scope.md) 将 Web 主模式权限与进程绑定（旧兼容和主模式之间不能就地移交）。[ADR-0055](ADR/0055-native-webview-first-and-plugin-settings-hub.md) 已取消 `DshPortalLab` 隔离限制，受限 WebView 转正为常规 Debug 与 Release 的唯一主界面，并取代旧三栏原生详情装配（`DshMobile.Agent` 与原生会话 / 插件 / 凭据 / 更多页面已裁撤）。详见[统一复验](migration/parity/2026-12-21-webui-consolidated.md)。
