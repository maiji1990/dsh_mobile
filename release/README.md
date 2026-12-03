# 发布通道规格（release/）

`release-publish.yml`（ADR-0022，vNext PR-02）发布某个通道时读取 `release/<channel>.json`：列出要放进该通道签名清单的制品。
规格像代码一样经 PR 审阅；发布时制品的 SHA-256 / 大小从真实文件计算，URL 固定为本仓库版本化 Release 的下载地址。

```json
{
  "repository": "maiji1990/dsh_mobile",
  "artifacts": [
    { "kind": "runtime", "version": "0.2.0", "abi": "arm64", "file": "dshmobile-runtime-debian-arm64-0.2.0.zip",
      "releaseTag": "runtime-0.2.0", "minAppVersion": "0.1.0" },
    { "kind": "dsh", "version": "0.2.1-rc.5", "abi": "arm64", "file": "0.2.1-rc.5.tar.zst", "releaseTag": "dsh-0.2.1-rc.5",
      "requiresNode": "24.x", "sourceRepo": "deepseek-ai/deepseek-harness", "sourceTag": "dsh-v0.2.1-rc.5",
      "sourceCommit": "<dsh-0.2.1-rc.5 Release 的 provenance.json 里的 sourceCommit>" },
    { "kind": "app", "version": "0.1.1-preview.1", "abi": "universal",
      "file": "dshmobile-app-universal-0.1.1-preview.1.apk", "releaseTag": "app-0.1.1-preview.1",
      "versionCode": 10101 }
  ]
}
```

- `kind`：`runtime` / `node` / `dsh` / `app`；`dsh` 必须钉 `sourceRepo` / `sourceTag` / `sourceCommit`（完整 40 或 64 位）。
- `file` 必须是 `releaseTag` 那个 Release 里已有的资产：`runtime-layers.yml` 经验证后自动或手动发布的 `runtime-<BUNDLE_VERSION>`（bundle zip）或
  `dsh-<DSH_VERSION>`（`<版本>.tar.zst`，`provenance.json` 里有 `sourceCommit`）；App APK 来自 `app-release.yml` 的 `app-<version>`。
- `kind: "app"` 条目固定 `abi: "universal"`（单份通用 APK 覆盖 arm64 与 x86_64，精确 ABI 优先匹配），可选字段
  `versionCode` 为正整数且只允许出现在 app 条目；`app-release.yml` 生成的条目总会写入它。`tooling/release-manifest-build.mjs`
  与 App 的 `ReleaseManifestParser` 双向校验该字段。
- `versionCode` 必须与 `src/DshMobile.Android/PackageIdentity.props` 的槽位公式一致：
  `major * 1_000_000 + minor * 10_000 + patch * 100 + slot`
  - 正式版 `major.minor.patch`：`slot = 90 + DshVersionBuild`，`DshVersionBuild` 为 `0..9`（槽位 90..99）；
  - 预览版 `major.minor.patch-preview.N`：`N` 为 `1..79`，`DshVersionBuild` 必须为 `0`（槽位 1..79）；
  - 候选版 `major.minor.patch-rc.N`：`N` 为 `1..10`，`DshVersionBuild` 必须为 `0`（槽位 80..89）。

  例如 `0.1.1-preview.1` → `10101`，`0.1.1-rc.1` → `10180`，`0.1.1` → `10190`，`0.1.1` + build 1 → `10191`。该顺序保证
  preview → rc → stable 严格递增，允许原地覆盖升级；`tooling/update-app-release-spec.mjs` 会拒绝同 `abi` 的 `versionCode` 持平或下降。
  手写错误的 `versionCode` 会被 `release-manifest-build.mjs` / App 解析器拒绝。
- 规则与 App 的 `ReleaseManifestParser` 一致（`tooling/release-manifest-build.mjs`，测试互相钉住）。

**通道规格现状**：`release/preview.json` 已存在（runtime / dsh，App 条目由 preview 发布自动补入）；`release/stable.json` 尚未配置。
即使规格存在，`release-publish.yml` 仍要求环境 Secret `DSHM_RELEASE_SIGNING_KEY` 与
`src/DshMobile.Runtime/Updates/release-trusted-keys.txt` 中的可信公钥就绪；缺失时在「Gate」一步失败，而不是发布 App 无法验证的清单。

`stable` 只能在真机验收后发布：`acceptance_evidence` 必须指向 `migration/parity/` 下的验收记录，且记录里出现每个制品的版本号。

## CI 构建与独立发布

- PR：`runtime-layers.yml` 只构建 / 验证，不写 Releases；两个版本各构建两次，逐字节校验失败即阻断发布。
- main：运行层相关路径发生变化时，自动构建并验证两个产品；成功后创建缺失的 `runtime-<BUNDLE_VERSION>` 与 `dsh-<DSH_VERSION>` 预发行版。已经存在的标签不覆盖：新产物与已发布的主包逐字节一致则跳过，不一致则要求先在 `runtime-build.lock` 升级版本。
- 手动：在 Actions → runtime-layers → Run workflow 勾选 `publish_runtime` 或 `publish_dsh`，可单独发布一个产品；若标签已存在，手动发布仍拒绝覆盖。
- `android-dotnet.yml` 在每次成功构建后上传 `dshmobile-apk-preview` Artifacts（保留 30 天）；它仍只是调试/预览用途，不是正式签名或真机验收的应用 Release。
- `app-release.yml` 负责正式签名的 App APK：push tag `app-v<version>` 或手动 dispatch，使用与 `release-preview` / `release-signing` 环境绑定的 `DSHM_APK_*` keystore，发布不可变 `app-<version>` Release。
- `release-publish.yml`：`release/preview.json` 变化或每周定时自动签发 `channel-preview`；`channel-stable` 仍需手动 dispatch、真机验收记录与受保护的 `release-signing` 环境审批。两者都要求可信公钥与 `DSHM_RELEASE_SIGNING_KEY`。
- Android APK 与 Runtime、DSH 都是不同的制品，不能只凭构建成功就声称最终 APK 已包含最新两种运行层或已验证安装。应在设备上分别验证下载、导入、更新及启动。

首次合并这份 CI 修改（工作流文件在路径过滤范围内）会触发缺失版本的自动发布；请在 Actions 中检查结果，并先确认运行环境的真实制品，再填写 `release/preview.json` 与配置签名。

## App APK 正式发布（app-release.yml）

`app-release.yml`（ADR-0049）把「签名 APK → 不可变 Release → preview 规格 PR → channel-preview 签发」串成一条链：

1. **触发**：push tag `app-v<version>`（例如 `app-v0.1.1-preview.1`），或在 Actions 手动 dispatch 并填写 `version`、`channel`、`version_build`、`open_spec_pr`。
2. **版本与 versionCode**：`version` 必须符合 `PackageIdentity.props` 的三种格式；`versionCode` 由 `tooling/update-app-release-spec.mjs` 的 `deriveVersionCode` 推导，规则与 App 构建完全一致。正式版 build 0..9；preview / rc 的 build 必须为 0。
3. **门禁**：目标 `app-<version>` Release 已存在时直接失败；`release` job 绑定 `preview → release-preview` / `stable → release-signing` 环境，并在第一步检查 `DSHM_APK_KEYSTORE_BASE64`、`DSHM_APK_KEY_ALIAS`、`DSHM_APK_STORE_PASS`、`DSHM_APK_KEY_PASS`，任一缺失即 `::error::` 退出，绝不回退调试签名。这两个环境必须配置**同一张证书**以支持 preview ↔ stable 覆盖升级；该证书与清单签名密钥 `DSHM_RELEASE_SIGNING_KEY` 完全分离。标签触发时若环境限制了 Deployment branches，还需允许 `app-v*` 标签（或改用 `main` 的 workflow_dispatch）。
4. **构建与校验**：NDK `27.0.12077973` 原生层、Core / Runtime / Application / Agent / guest / tooling 测试、`fetch-runtime.ps1`、干净 Release 构建 + 零业务 WebView 门禁；随后用 build-tools 的 `apksigner verify --print-certs`（拒绝 `CN=Android Debug`）与 `aapt2 dump badging` 核对包名、`versionName`、`versionCode`。
5. **发布**：上传 `dshmobile-app-universal-<version>.apk` 与 `.sha256` 到不可变 `app-<version>`；preview 使用 `--prerelease --latest=false`。临时 keystore 在 `if: always()` 步骤中删除。
6. **preview 对账**：`channel == preview` 且 `open_spec_pr == true` 时，使用 `UPDATE_PR_TOKEN` 运行 `tooling/update-app-release-spec.mjs`，只替换 `release/preview.json` 中同 `abi` 的 `kind: "app"` 条目并提 PR；合并到 `main` 后自动触发 `release-publish.yml` 签发 `channel-preview`。
7. **stable**：手动 dispatch `channel: stable`，在受保护的 `release-signing` 环境人工批准；不自动提规格 PR，`release/stable.json` 仍按真机验收流程单独更新。

签名 Secret 配置见 [自动升级与发布完整流程](../docs/RELEASE_AUTOMATION.md) 的「App APK 发布签名」一节。`UPDATE_PR_TOKEN` 未配置时 preview 工作流会明确失败，不会伪造对账成功。

## 自动版本升级

详见 [自动升级与发布完整流程](../docs/RELEASE_AUTOMATION.md)。夜间 `upstream-update-proposals.yml` 分别为 Node/Runtime、DSH 和 Release Assets 提出独立 PR；通过 CI、审核合并后发布不可变 Runtime/DSH Release。运行环境签名通道仍需配置公钥和受保护的签名私钥。
