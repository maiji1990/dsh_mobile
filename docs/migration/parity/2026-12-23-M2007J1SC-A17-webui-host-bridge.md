# Android 17 真机实测报告：DSH 官方插槽宿主桥接插件（工作区与设置统一风格）

- **测试日期**：2026-12-23
- **架构依据**：[ADR-0054](../../ADR/0054-dsh-host-bridge-settings-workspace-plugin.md)、[实施方案](../../plan/DSH_Mobile_工作区与设置DSH插件化实施方案.md)（`HB-00` ~ `HB-10`）
- **代码基线**：`codex/webui-w00-baseline`（P0 `03edc27` → P1 `e51edde` → P2 `3a12bf8` → P3 `a5ebaa7`）
- **测试设备**：Xiaomi `M2007J1SC`（设备号 `4bf97d61`，Android 17 / API 37，`1080 × 2340`，`440 dpi`）
- **受测安装包**：`io.github.maiji1990.dshmobile.webcheck`（arm64 隔离诊断包 `EmbedAssembliesIntoApk=true`，大小 `134,835,335 B`，SHA-256 `06EAB809B0F80BDB4EAF66C5F6FB0CA3CA5518A0BF145E9AAD1173573685D3EA`，通过 `adb install -r` 覆盖安装，未执行 `pm clear`，完整保留既有用户配置与模型凭据）
- **本地截图归档**（不入 Git）：`artifacts/screenshots/verify-2026-12-23-host-bridge/01..06.png`

---

## 1. 宿主机全量验证结果（HB-09）

| 验证项 | 结果 | 说明 |
| --- | --- | --- |
| `DshMobile.Core.Tests` | **327 / 327 通过** | 0 失败，0 跳过 |
| `DshMobile.Runtime.Tests` | **1,332 / 1,335 通过** | 0 失败，3 个既有 Windows 平台跳过（新增 `PortalHostBridgeTests` 33 例 + `HostBridgePluginTests` 5 例全通过） |
| `DshMobile.Application.Tests` | **225 / 225 通过** | 0 失败，0 跳过 |
| `DshMobile.Agent.Tests` | **609 / 609 通过** | 含 `NoBusinessWebViewGateTests` **7/7**、`XmlFirstUiGateTests` **5/5** |
| `tests/guest` | **77 / 77 通过** | 0 失败 |
| `tests/tooling` | **181 / 181 通过** | 含 `host-bridge-plugin.test.mjs` **5/5** |
| Android 双模式编译 | **0 错误** | 常规 Debug 与 `DshPortalLab=true` 隔离包均 0 错误；`diagnostics/PortalLab/` 严格保持 2 个 `.cs` 文件与 1 处容器构造 |
| **合计** | **2,751 通过 / 0 失败 / 3 跳过** | 零 `AddJavascriptInterface` / `EvaluateJavascript`，未注册任何 Cordis/MCP Agent 工具 |

---

## 2. 真机端到端实测结果（HB-10）

### 2.1 冷启动与托管插件挂载
- 执行 `am force-stop` 后冷启动 `MainActivity`，DSH `0.3.0-rc.3` 经 PRoot 正常拉起并就绪（`host: dsh ready (HTTP 401) in 6423 ms`、`portal-lab socket upgraded`）。
- 核查 `files/user-data/.dsh/profiles/web/node_modules/dshmobile-host-bridge/` 4 个托管文件均自动落盘且 SHA-256 与内嵌钉值完全一致（`package.json` `563 B`、`index.js` `116 B`、`client.js` `18,681 B`、`enable.yml` `102 B`）。
- 核查用户 `files/user-data/.dsh/profiles/web/cordis.patch.yml`（`345 B`）中 `dshmobile-host-bridge` 命中数为 **`0`**（零侵入用户配置）。
- 核查运行中 DSH 进程命令行同时挂载了 `--patch /opt/dshmobile-cache/web-primary-managed.yml`、`dshmobile-web-responsive/enable.yml` 与 `dshmobile-host-bridge/enable.yml`。

### 2.2 插槽 1：DSH 官方设置页 →「应用与手机」
1. **统一风格呈现**（截图 `02-settings-host-bridge.png`）：
   - 官方设置顶部导航自动出现带图标的 **「应用与手机」** 分区，复用 `@deepseek-ai/dsh-client-ui-primitives/client`（`Button`、`Switch`、`SegmentedControl`、`Tag`）与官方 `--dsw-*` 设计变量；
   - 正常渲染应用信息（`0.1.0` / `ready` / `0.3.0-rc.3`）、外观与体验（跟随系统/浅色/深色 + 3 项开关）、工作区摘要（`项目 user-data · 文件 0 · Git 变更 0 · 非 Git 仓库`）、只读沙箱探测卡片、9 项 Android 原生入口与底部高权限说明。
2. **C# 偏好双向持久化闭环（`POST /__dshmobile/host/prefs` → `UiPrefs`）**：
   - 点击切换 **「终端语义着色」** 开关，实测 `shared_prefs/dshmobile-ui.xml` 真实写入 `terminal_semantic_highlight="false"`；再次点击翻转为 `true`，连续往返 4 次均与界面一致，最终恢复为 `true`（其余偏好键完好）。
3. **C# 只读沙箱探测闭环（`POST /__dshmobile/host/sandbox-probe` → `CheckCommandSandboxAsync`）**（截图 `03-settings-sandbox.png`）：
   - 点击 **「执行只读沙箱探测」**，logcat 记录 `sandbox.probe SANDBOX_UNAVAILABLE bwrap=missing landlock=unsupported`，页面实时更新为 `SANDBOX_UNAVAILABLE`、`Bubblewrap: missing`、`Landlock: unsupported`、`已完成只读探测`。
4. **C# 原生管理页面拉起闭环（`POST /__dshmobile/host/open-native` → Android Activity）**（截图 `04-native-activity.png`）：
   - 点击 **「网络与镜像」**，`dumpsys window` 核验当前焦点窗口切换为 `NetworkSettingsActivity`；按系统返回键回到 `MainActivity`，零崩溃、对话会话未丢失。

### 2.3 插槽 2：DSH 右侧栏工作区文件树 → Android 快捷动作
- 打开官方右侧栏「文件」标签页（截图 `05-sidebar-files-actions.png`），工具栏右侧无缝集成 **「从手机导入」**、**「原生文件」**、**「Git Diff」** 三个紧凑按钮。
- 点击 **「原生文件」**（`POST /__dshmobile/host/workspace/action`，`{ action: "open_native_files" }`），主线程成功切至原生 `FilesFragment` 工作区文件列表（截图 `06-native-files-tab.png`），随后切回「对话」标签页继续正常交互。

### 2.4 安全、稳定性与清理核查
- 全程 `adb logcat -d`（13,778 行）与 `-b crash` 扫描：
  - `FATAL EXCEPTION` = **`0`**（crash buffer `0 B`）
  - `ANR in ` = **`0`**
  - `dsh-auth-` = **`0`**、`__dshmobile_portal=` = **`0`**、`?token=` = **`0`**、`127.0.0.1:3080` = **`0`**、`DshMobile` tag 中 `token=` = **`0`**
- 设备临时文件与偏好状态均已清理恢复。

---

## 3. 真机实测发现与顺手修正项
1. **已当场修正（测后微调）**：真机截图 `03-settings-sandbox.png` 暴露 `SANDBOX_UNAVAILABLE` 胶囊因正则 `/ok|...|available|.../` 误命中子串 `available` 而显示为绿色（`success`）；已在 `src/DshMobile.Runtime/Plugins/HostBridge/client.js` 的 `bad` 正则补入 `unavailable`，更新 `HostBridgePlugin.cs` / `HostBridgePluginTests.cs` 钉值，并在 `tests/tooling/host-bridge-plugin.test.mjs` 增加 `SANDBOX_UNAVAILABLE` 必须为 `data-tone="danger"` 的回归断言（注：该 1 行 UI 色调修正尚未重新打包复拍，行为由单测锁定）。
2. **已知观察项**：WebView 中 DSH 官方 `<button role="switch">` 的无障碍属性映射在 `uiautomator` 中未同步反映 `checked` 状态（视觉状态与 `UiPrefs` 持久化均准确），属 WebView/A11y 属性映射细节。
3. **保留边界不变**：常规 Release 构建仍严格执行零业务 WebView 门禁（`7/7`），W18 维持 `HOLD_DEFAULT`，W19 维持 `HOLD_RETIREMENT`，原生兜底壳与安全信任根未作削弱。

---

## 4. 追补切片：DSH 正常运行沉浸式隐藏原生底栏 + 插件原地升级真机复验（同日）

- **复验安装包**：`io.github.maiji1990.dshmobile.webcheck`（arm64 隔离诊断包 `134,839,431 B`，SHA-256 `82FC33A7F1BC3D70A3978AE79098FAD69C109D74C48D095FCB1D7FF15E2C5FB2`，覆盖安装，保留用户数据）
- **新增代码与单测**：
  - `SafeAreaImePolicy.ComputeNavigationChromeVisibility`（`src/DshMobile.Core/Ui/SafeAreaImePolicy.cs`）与 `SafeAreaImePolicyTests`（9/9 通过）：沉浸式 WebUI 就绪时自动隐藏底部三栏与宽屏侧轨，启动/停机/恢复/离开对话页时立即恢复；
  - `MainActivity.SetImmersiveWebReady` 与 `PortalSurface.cs` 就绪/状态卡/销毁生命周期联动；
  - `HostBridgePlugin.Previous` 补全历史受管 `client.js` 哈希（`18681 B` / `18555 B`）及 `HostBridgePluginTests.Install_UpgradesBuiltInPreviousClientBytes_AndRejectsUnknownTamper`（6/6 通过），解决覆盖升级时旧版受管 `client.js` 被判冲突跳过挂载的问题。
- **真机实测结果**（截图归档于 `artifacts/screenshots/verify-2026-12-23-immersive-chrome/`）：
  - **覆盖升级原地替换**：磁盘旧 `client.js`（`18,681 B`）自动原子升级为新版（`18,693 B`），DSH 正常挂载 `dshmobile-host-bridge/enable.yml`；
  - **启动加载阶段**：`has_nav_bar=True`（底部三栏正常显示兜底）；
  - **DSH 就绪进入沉浸态**：`has_nav_chats=False, has_nav_files=False, has_nav_more=False`（底部「对话 / 工作区 / 设置」全部自动隐藏，手势条底部安全区留白正常）；
  - **DSH 右侧栏工作区文件**：沉浸无底栏且显示「从手机导入 / 原生文件 / Git Diff」；点击「原生文件」切入原生 `FilesFragment` 后底部三栏立即自动恢复（`has_nav_chats=True, has_nav_files=True, has_nav_more=True`）；点底栏「对话」返回官方 DSH 后再次自动隐藏（`has_nav_chats=False`）；
  - **稳定性**：`FATAL EXCEPTION = 0`、`ANR = 0`。

---

## 5. 追补切片：DSH 两层手势返回（页内逐层关闭浮层 + 主对话页双击防误触）真机验收（同日）

- **复验安装包**：`io.github.maiji1990.dshmobile.webcheck`（arm64 隔离诊断包 `134,843,527 B`，SHA-256 `57F2771FA298F019BFA7319514195CF7D09A02D8B286A4B23C2563DB6A67BAAD`，覆盖安装，零 `EvaluateJavascript`）
- **新增代码与单测**：
  - 第一层（`src/DshMobile.Runtime/Plugins/HostBridge/client.js`）：新增多深度同源历史哨兵 `installBackGestureGuard`（按当前打开浮层深度同步压入/清理哨兵，适配 Chromium 历史防劫持规则），侧滑返回按优先级逐层关闭：弹出菜单 → 设置/模态弹窗（排除 `data-shortcut-modal="sidebar"`）→ 右侧边栏 → 左侧边栏抽屉；`tests/tooling/host-bridge-plugin.test.mjs` 新增用例 6（3 层逐级关闭 + 手动关闭弹哨兵 + 卸载零监听泄漏，`tests/tooling` **182/182 通过**）。
  - 第二层（`src/DshMobile.Core/Ui/SafeAreaImePolicy.cs` + `src/DshMobile.Android/MainActivity.cs`）：新增 `ShouldExitOnSecondBack`（2 秒单调时钟窗口）与 `SafeAreaImePolicyTests`（**10/10 通过**）；沉浸式主对话页无浮层时首次返回提示「再按一次返回桌面」，2 秒内二次返回走 `MoveTaskToBack(true)` 保留后台 DSH 与页面实例。
  - `HostBridgePlugin.cs` 同步更新 `client.js` 钉值（`26,833 B`）及历史升级链，`HostBridgePluginTests` **6/6 通过**，`NoBusinessWebViewGateTests + XmlFirstUiGateTests` **12/12 通过**。
- **真机 5 项场景全绿实测**：
  - 覆盖升级：`client.js` 自动原地升级为 `26,833 B`；
  - **S1（右侧边栏）**：打开后侧滑返回 → `closed=True, fg=True`；
  - **S2（左侧边栏抽屉）**：打开后侧滑返回 → `closed=True, fg=True`；
  - **S3（多层叠加：左侧边栏 → 更多 → 设置弹窗）**：第 1 次侧滑返回关闭设置弹窗且保留左侧栏（`closed=True, sidebar_open=True, fg=True`）；第 2 次侧滑返回收起左侧栏回到主对话页（`sidebar_closed=True, fg=True`）；
  - **S4（主对话页单次返回防误触）**：首次侧滑保留在 `MainActivity` 前台（`S4_SINGLE_BACK_ON_HOME_FG=True`）；
  - **S5（2 秒内二次返回退后台）**：二次侧滑退出到桌面（`S5_DOUBLE_BACK_LEFT_APP=True`），重新点开秒回前台（`S5_REOPEN_FG=True`）；
  - **稳定性**：`FATAL EXCEPTION = 0`、`ANR = 0`。


