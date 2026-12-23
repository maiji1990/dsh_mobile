# Android 17 真机实测报告：ADR-0055 原生 WebView 转正、净构建 Release 安全门禁与全量宿主机验证

- **测试日期**：2026-12-23
- **架构依据**：[ADR-0055](../../ADR/0055-native-webview-first-and-plugin-settings-hub.md)、[实施方案](../../plan/DSH_Mobile_原生WebView转正与插件全功能配置实施方案.md)（`R0`–`R4`）
- **测试设备**：Xiaomi `M2007J1SC`（设备号 `4bf97d61`，Android 17 / API 37，`1080 × 2340`，`440 dpi`）
- **受测安装包**：
  - 正式签名 Release APK：`io.github.maiji1990.dshmobile`（`src/DshMobile.Android/bin/Release/net11.0-android/io.github.maiji1990.dshmobile-Signed.apk`，`42,591,866 B`，SHA-256 `36923EE5EDF75AF51DB9D95ED6C49DA31A57C1F28C305EDAFF942C1EE41DA152`）
  - 原地覆盖升级测试包：`io.github.maiji1990.dshmobile.webcheck`（保留真实账号与模型数据，未执行 `pm clear`）

---

## 1. 宿主机全量回归与编译验证结果

| 验证项 | 结果 | 说明 |
| --- | --- | --- |
| `dotnet test tests/DshMobile.Core.Tests -c Release` | **332 通过 / 0 失败** | 0 跳过 |
| `dotnet test tests/DshMobile.Runtime.Tests -c Release` | **1,357 通过 / 0 失败 / 3 跳过** | 含迁入的 7 个 `Quality/` 门禁测试；3 跳过为既有 Windows OpenSSH / POSIX `/bin/sh` 平台跳过 |
| `dotnet test tests/DshMobile.Application.Tests -c Release` | **225 通过 / 0 失败** | 0 跳过 |
| `node tooling/run-node-tests.mjs tests/guest` | **77 通过 / 0 失败** | — |
| `node tooling/run-node-tests.mjs tests/tooling` | **186 通过 / 0 失败** | — |
| Android 三配置编译（Debug / Release / `DshDiagnostics=true`） | **0 错误** | 三配置均编译通过 |
| **合计** | **2,177 通过 / 0 失败 / 3 平台跳过** | 无失败用例 |

---

## 2. 净构建 Release 签名 APK 与受限原生 WebView 安全门禁

| 门禁项 | 结果 | 说明 |
| --- | --- | --- |
| `tooling/build-clean-release-apk.ps1 -VerifyOnly -MinimumGateCases 5` | **7/7 通过** | 执行 `NoBusinessWebViewGateTests`，含 `RestrictedPortal_IsTheOnlyWebViewFactory` 与 `BuiltReleaseApk_WhenVerifyPathSpecified_HasZeroBusinessWebView` |
| `classes.dex` 扫描 | **通过** | 仅包含受限门户 `PortalSurface` 精确 13 条授权 JCW 回调签名（`WebChromeClient` 4 条 + `WebViewClient` 9 条），零 `addJavascriptInterface` / `evaluateJavascript` / 遗留业务 WebView 类 |

---

## 3. Android 17 真机全链路 E2E 实测

### 3.1 实测 A · 正式 Clean Release APK（`io.github.maiji1990.dshmobile`）

| 检查项 | 实测结果 | 说明 |
| --- | --- | --- |
| 与 `webcheck` 同机并存安装 | **`Success`** | `${applicationId}.portal.snapshot` 零 Provider 冲突 |
| 冷启动与首屏形态 | **`401 ms`** | 无底部三栏导航（`HAS_BOTTOM_NAV=False`），呈现极简原生「启动与下载页」（状态卡片、在线下载运行环境、本地导入运行环境包 / DSH 层、展开与复制脱敏日志） |
| 点击「镜像与代理」 | **`NET_SHEET_OPEN=True`** | 成功弹出 `LaunchNetworkBottomSheet` |
| 点击右上角「应急终端」 | **通过** | 成功进入 `TerminalActivity` 并正常返回 |
| 崩溃与无响应 | **`FATAL=0` / `ANR=0`** | — |

### 3.2 实测 B · `webcheck` 原地覆盖升级（`io.github.maiji1990.dshmobile.webcheck`）

> 覆盖安装保留真实账号与模型数据，未执行 `pm clear`。

| 检查项 | 实测结果 | 说明 |
| --- | --- | --- |
| 沙箱托管插件原地升级 | **`93,896 B`** | `files/user-data/.dsh/profiles/web/node_modules/dshmobile-host-bridge/client.js` 自动原子原地升级，SHA-256 `6b9db507ac40cf70af249e5c60e546966f2c61728f084dadc982d6016794b859` |
| 启动加载到全屏官方 WebUI | **通过** | 启动约 10 秒内自动由启动覆盖层切入全屏官方 DSH WebUI，底部原生导航栏彻底移除（`WC_HAS_BOTTOM_NAV=False`，`WC_HAS_WEBVIEW=True`） |
| 右侧栏「工作区文件」 | **`RIGHTBAR_FILES_HAS_SAF=True`** | 正确显示 SAF 导入 / 导出与 Git Diff 入口 |
| 右侧栏手势返回 | **`RIGHTBAR_CLOSED_BY_BACK=True`** | 单次 Back 关闭右侧栏 |
| 两层手势返回 | **通过** | 设置内 Back 关闭设置留在应用内；首页单次 Back 留在应用内防误退 |
| 完整 `logcat` 审计 | **通过** | `FATAL=0`、`ANR=0`，零私钥 / Bearer Token / 凭据泄露 |

#### 3.2.1 设置 →「应用与手机」五大页签逐项验收

入口路径：左侧栏 → 更多 → 设置 → 横滑进入 **「应用与手机」**。逐一点击验证并目视审阅，全部 5 大页签均正常渲染：

| 序号 | 页签 | 验收要点 | 结果 |
| --- | --- | --- | --- |
| 1 | 通用 | 版本 `0.1.0` / DSH `ready` `0.3.0-rc.3` / 主题 / 后台静默预热 / 触控适配 / 终端着色 / 工作区摘要 / 应急终端入口 | **正常** |
| 2 | 运行与更新 | 运行层 `0.2.3` / 通道切换 / 更新 / 启停 / 只读沙箱探测 | **正常** |
| 3 | 网络与镜像 | 自动测速择优 / GitHub 与 npm 源延迟胶囊 / 代理配置 | **正常** |
| 4 | 权限与自动化 | 手机操控中继状态与执行面偏好 / 5 项系统权限状态与直达授权按钮 | **正常** |
| 5 | 远程 SSH | Keystore 硬件保护与自检通过状态 / 本机公钥展示与复制 / 连接与主机管理，页面与日志零私钥泄露 | **正常** |

---

## 4. 结论

- **ADR-0055 R0–R4 全部实施与真机验收闭环完成**。
- 宿主机全量回归 **2,177 通过 / 0 失败 / 3 平台跳过**；Android 三配置编译 **0 错误**；净构建 Release 签名 APK 安全门禁 **7/7 通过**，`classes.dex` 零 `addJavascriptInterface` / `evaluateJavascript` / 遗留业务 WebView 类。
- Android 17 真机全链路验收通过：正式签名 Release APK 极简启动与兜底入口正常；`webcheck` 原地覆盖升级后托管插件原子升级、全屏官方 DSH WebUI 无底栏运行、「应用与手机」五大页签全部正常渲染、两层手势返回有效，全程 `FATAL=0`、`ANR=0`、零凭据泄露。
