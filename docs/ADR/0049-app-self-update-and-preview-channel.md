# ADR-0049：App APK 在线自更新与 Preview 升级渠道

- 状态：已接受（2026-12-03）
- 关联：[ADR-0022](0022-signed-release-manifest-readonly-discovery.md)（Ed25519 签名清单、只读发现与安全下载器）；
  [ADR-0023](0023-permanent-package-identity-and-signing.md)（永久包标识、versionCode 推导与发布签名）；
  [ADR-0024](0024-online-dsh-layer-update-transaction.md)（DSH 层在线更新事务）；
  [ADR-0029](0029-online-runtime-update-and-auto-channel-push.md)（preview 自动签发与联合在线更新）；
  [ADR-0044](0044-release-manifest-via-source-chain.md)（多源链回退拉取清单）；
  AGENTS.md 规则 2（C#-first）、规则 5（不伪造成功）、规则 9（真机证据）、规则 10（版本锁定）、规则 11（安全不削弱）、规则 12（Material 3）

## 背景

项目已完成 Runtime 层与 DSH 层的 Ed25519 签名发布清单、多源拉取、断点续传下载与健康探测回滚闭环，但 App 自身（APK）尚无完整的在线升级渠道，且 `preview` 通道仅包含运行层与 DSH 层：

1. **CI 与发布侧**：`.github/workflows/android-dotnet.yml` 仅产出调试签名的 30 天预览 Artifact，无正式 Release Keystore 签名配置、无不可变 `app-<version>` GitHub Release 发布流程，也未将 `kind: "app"` 同步进 `release/preview.json`；
2. **版本与 ABI 规则**：`PackageIdentity.props` 仅接受无后缀 `major.minor.patch`，尚未定义 `preview` 预发行版本与 `stable` 正式版之间严格单调递增的 `versionCode` 推导规则；同时 App 构建为通用多 ABI APK（`arm64-v8a` + `x86_64`），而 `ReleaseCatalog` 仅按精确 `deviceAbi` 匹配；
3. **客户端更新编排与安装**：`UpdatePlanner.Plan` 对 `ReleaseKinds.App` 硬编码返回 `UPDATE_KIND_NOT_SUPPORTED`，`AndroidManifest.xml` 未声明 `REQUEST_INSTALL_PACKAGES`，缺少基于 Android `PackageInstaller` 的安全安装实现；
4. **UI 入口**：更新入口隐藏在「更多 → 运行环境」深处，「更多 → 应用」无直接检查更新入口，首页横幅与更新卡片不支持触发 App APK 升级。

## 决策

### 1. 同包名、同正式证书，支持 `preview` ↔ `stable` 平滑升级

- `preview` 与 `stable` 共用永久包名 `io.github.maiji1990.dshmobile`（ADR-0023）与同一套正式 Release Keystore（由负责人在仓库外生成并注入受保护 GitHub Environment Secret，与清单 Ed25519 签名密钥完全分离）。
- 新增 `src/DshMobile.Android/ReleaseSigning.props`（由 `DshMobile.Android.csproj` 导入）：当 `-p:DshRequireReleaseSigning=true` 时，强校验 `AndroidSigningKeyStore`（文件必须存在）、`AndroidSigningKeyAlias`、`AndroidSigningStorePass`、`AndroidSigningKeyPass`，任一缺失立即构建报错，**绝不静默回退到调试签名**（ADR-0023 决策 3）。日常 PR 构建默认 `DshRequireReleaseSigning=false`，不受影响。

### 2. 支持 `preview` / `rc` / `stable` 的单调 `versionCode` 槽位公式

在保持与既有 `0.1.0`（`versionCode = 10000`）单调兼容的前提下，扩展 `src/DshMobile.Android/PackageIdentity.props`：

- `ApplicationDisplayVersion` 允许三种格式（且支持通过 `-p:ApplicationDisplayVersion=...` 在发布构建中覆盖）：
  - `major.minor.patch`（正式版，`minor` / `patch` ∈ `0..99`，`DshVersionBuild` ∈ `0..9`）
  - `major.minor.patch-preview.N`（预览版，`N` ∈ `1..79`，`DshVersionBuild` 必须为 `0`）
  - `major.minor.patch-rc.N`（候选版，`N` ∈ `1..10`，`DshVersionBuild` 必须为 `0`）
- `ApplicationVersion`（`versionCode`）公式：
  `major * 1_000_000 + minor * 10_000 + patch * 100 + slot`
  - `-preview.N`：`slot = N`（`1..79`）
  - `-rc.N`：`slot = 79 + N`（`80..89`）
  - 正式版：`slot = 90 + DshVersionBuild`（`90..99`）
- 由此保证：`0.1.0 (旧 10000 / 新 10090)` < `0.1.1-preview.1 (10101)` < `0.1.1-preview.2 (10102)` < `0.1.1-rc.1 (10180)` < `0.1.1 (10190)` < `0.1.1 build 1 (10191)` < `0.1.2-preview.1 (10201)`，与 `Versions.Compare` 的 SemVer 序完全一致，支持从 `preview` 无痛覆盖升级至同版本号的 `stable`。

### 3. 清单 Schema 1 向后兼容扩展（`abi: "universal"` 与可选 `versionCode`）

- 不升 `schema`（保持 `schema: 1`）：
  - `ReleaseAbis.Universal = "universal"`：当 `kind == "app"` 时，`ReleaseCatalog.Evaluate` 同时匹配 `a.Abi == deviceAbi` 与 `a.Abi == "universal"`（同版本下精确 ABI 优先于通用包），使单份多 ABI APK 同时覆盖 `arm64` 真机与 `x86_64` 模拟器；`runtime` / `node` / `dsh` 仍保持严格 `a.Abi == deviceAbi`。
  - 可选字段 `versionCode`（正整数，仅允许出现在 `kind == "app"` 制品中）：`tooling/release-manifest-build.mjs` 与 `ReleaseManifestParser` 双向严格校验；若清单提供 `versionCode` 且本机 `InstalledVersions.AppVersionCode` 已知，则在版本目录评估阶段即拒绝 `versionCode <= AppVersionCode` 的降级候选。

### 4. Preview APK CI 发布与对账流水线

- 新增 `.github/workflows/app-release.yml`：
  - 支持 `workflow_dispatch`（指定 `version`、`channel`、`version_build`、`open_spec_pr`）以及 tag 推送 `app-v*`（如 `app-v0.1.1-preview.1`）。
  - 签名步骤绑定受保护 GitHub Environment（`preview` → `release-preview`；`stable` → `release-signing`），通过 `DSHM_APK_KEYSTORE_BASE64`、`DSHM_APK_KEY_ALIAS`、`DSHM_APK_STORE_PASS`、`DSHM_APK_KEY_PASS` 注入 keystore 到临时目录并在 `always()` 步骤销毁。
  - 构建经 `tooling/build-clean-release-apk.ps1` 执行净构建与零业务 WebView 门禁（`NoBusinessWebViewGateTests`），随后用 `apksigner verify --print-certs`（拒绝 `CN=Android Debug` 证书）与 `aapt2 dump badging` 核对包名、`versionName`、`versionCode`。
  - 发布不可变 GitHub Release `app-<version>`（已存在即报错、不覆盖），上传 `dshmobile-app-universal-<version>.apk` 与 `.sha256`。
  - `preview` 通道由 `tooling/update-app-release-spec.mjs` 结合 `UPDATE_PR_TOKEN` 自动发起 PR 更新 `release/preview.json` 中的 `kind: "app"` 条目（保留既有 `runtime` / `dsh` 条目）；PR 审核合并至 `main` 后，既有 `.github/workflows/release-publish.yml` 自动重新计算 SHA-256 并用 Ed25519 签发至 `channel-preview` 完成闭环。

### 5. 客户端安全下载与 `PackageInstaller` 安装边界

- **纯托管编排层（`DshMobile.Runtime` / `DshMobile.Application`）**：
  - `UpdatePlan` 新增可选 `ReleaseArtifact? App`，拆分 `HasLayerWork`、`HasAppUpdate`、`HasWork`；`UpdatePlanner.Plan` 正式接纳 `ReleaseKinds.App`，不再返回 `UPDATE_KIND_NOT_SUPPORTED`。
  - `UpdatePhases` 新增 `Installing` 与终态 `HandedOff`（避免系统接管安装重启进程后在下次启动被误报为 `UPDATE_INTERRUPTED`）。
  - `UpdateTransactionCodes` 新增稳定错误码：`APP_INSTALLER_UNAVAILABLE`、`APP_INSTALL_PERMISSION_REQUIRED`、`APP_APK_INVALID`、`APP_PACKAGE_MISMATCH`、`APP_VERSION_DOWNGRADE`、`APP_SIGNATURE_MISMATCH`、`APP_INSTALL_FAILED`、`APP_INSTALL_CANCELLED`。
  - 新增 `IAppPackageInstaller` 抽象与 `UpdateCoordinator.InstallAppAsync`：复刻既有安全链（`VerifiedRelease` 门禁 → `ArtifactDownloader` 多源断点续传下载 + 整文件 SHA-256 校验 → 移交 `IAppPackageInstaller`），与 Runtime/DSH 层事务解耦，不在同一事务内混合层替换与进程自更新。
- **Android 平台实现（`DshMobile.Android`）**：
  - `AndroidManifest.xml` 声明 `android.permission.REQUEST_INSTALL_PACKAGES`（特殊访问权限，仅由用户在系统设置中显式授予）与不导出的 `dshmobile.app.AppUpdateInstallReceiver`（`android:exported="false"`）。
  - `AndroidAppPackageInstaller` 在打开 `PackageInstaller.Session` 前执行四重本地核验：① 整文件 SHA-256 复算；② `PackageManager.GetPackageArchiveInfo` 验证包名与当前应用完全一致；③ 验证 APK `LongVersionCode` 严格大于当前已安装 `LongVersionCode`；④ 验证 APK 签名证书摘要集合与当前已安装应用一致（杜绝签名不匹配导致的静默失败）。
  - 直接通过 `PackageInstaller.Session.OpenWrite` 流式写入 APK 并使用指向不导出 `AppUpdateInstallReceiver` 的显式 `PendingIntent`（符合 Android 14+ / API 34+ 可变 `PendingIntent` 安全要求）移交系统安装确认页，**不引入 `FileProvider`、不暴露共享文件路径**。

### 6. 统一 Material 3 更新入口（XML-first）

- 在「更多 → 应用」分组卡新增显式「应用更新」导航行（显示当前版本号、通道与新版本徽标），点击跳转至更新页并定位至「在线更新」卡片。
- `RuntimeActivity`「在线更新」卡片支持展示与操作 App 更新与 Runtime/DSH 层更新：App 更新卡片提供版本、体积、SHA-256 前缀与「更新应用」按钮；未授予未知来源安装权限时引导跳转系统授权页（`Settings.ActionManageUnknownAppSources`），已授权则弹确认对话框后下载并调起系统安装。
- `ChatsFragment` 首页更新横幅同步感知 `plan.App`，支持一键确认更新应用或查看详情。

## 后果

- 正面：App 自身复用既有 Ed25519 签名清单、多源链回退与断点续传校验体系，形成「GitHub Release → PR 审阅 → `channel-preview` 签发 → 手机端验签下载 → 本地四重校验 → 系统 `PackageInstaller` 安装」的完整闭环。
- 代价与未决前置：在仓库负责人将正式 Release Keystore 写入 `release-preview` / `release-signing` 环境 Secret 并发布首个正式签名 APK 之前，自动发布工作流的签名门禁会如实报错，且此前调试签名的测试包需按 ADR-0023 卸载重装一次切换至正式签名证书。
- 真机验收要求（AGENTS.md 规则 9）：本架构落地后的单测与构建仅证明逻辑与编译闭环，真实设备上的 `REQUEST_INSTALL_PACKAGES` 跳转、`PackageInstaller` 覆盖升级保留 `user-data` 与 `channel-preview` 端到端下载安装须待真机实测并登记 `migration/parity/` 后方可标“通过”。
