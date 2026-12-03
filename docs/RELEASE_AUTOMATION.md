# DSH Mobile 自动升级与发布完整流程

## 设计

Runtime、DSH、APK 分别版本化；所有下载都使用不可变的版本/ SHA-256，不在正式构建期间使用 floating latest。自动检测只创建 PR，PR 必须通过 ARM64 双重构建和 App 测试后由负责人审核合并。Stable 永远需要人工验收和受保护签名环境审批。

## 时序

1. 每日 03:18 UTC（北京时间 11:18，或手动）运行 upstream-update-proposals 工作流。runtime、dsh、assets 三个任务互相独立，生成独立审核 PR。另有 main 的 runtime-layers 成功结束后自动运行 assets 对账；不等待隔天。
2. Runtime 候选：读取 Node 官方 index.json 的配置主版本最新补丁，从官方 SHASUMS256.txt 取 arm64 包校验值；更新 runtime-build.lock 的 NODE_VERSION、NODE_SHA256，递增 BUNDLE_VERSION。策略在 runtime-bundle/upstream-policy.json，当前目标 Node 26；Node 大版本升级需验证 ABI。Debian snapshot、NDK、PRoot 由另一个专项 PR 升级，不在夜间自动更换。
3. DSH 候选：从官方 deepseek-ai/deepseek-harness 的 dsh-v 标签选最新，并验证该版本已发布至 npm；更新 package.json、package-lock.json（--package-lock-only --ignore-scripts）、DSH_VERSION 和两个锁文件 SHA256；登记上游 tag commit。npm latest 不一定等于 GitHub 最新 tag。
4. 两种升级 PR 的检查：Android 测试与 APK 构建，Runtime/DSH 双重 ARM64 构建逐字节比对，App 实际导入/安装和 chroot DSH profile smoke。PR 中不能发布 GitHub Release。
5. 合并 main 后运行 runtime-layers，再验证成功才自动创建 runtime-<版本> 与 dsh-<版本> 不可变 GitHub 预发行版。已存在的版本不可覆盖。变化但版本未增加则报错。
6. assets 任务只在两种 Release 均存在且带 SHA256 digest 时生成独立 PR；任一 Release 尚未创建时记录为等待并退出，不错误地生成半成品 PR：runtime-assets.lock 钉本仓库真实下载地址及哈希；release/preview.json 加入真实 DSH provenance.sourceCommit。该 PR 审核合并后 Android CI 会执行 fetch-runtime.ps1，将 android-side 打入 APK；base/node 保持独立下载，DSH 层不进 APK（ADR-0027：设备端导入或在线更新）。
7. 预览通道：配置了 Ed25519 公钥、环境签名私钥以后，`release/preview.json` 或 `release-trusted-keys.txt` 合并到 `main` 时会自动运行 `release-publish.yml` 签发 `preview`（并按每周定时自动续签防 30 天过期；也可手动触发）。其流程包括匿名下载 Release、计算真实摘要、签署 manifest、匿名回读验签。未配置公钥或私钥时门禁如实失败，不能未经配置直接声称 OTA 生效。
8. 稳定通道：真机验证导入、启动、WebUI、终端、MCP、插件、在线更新、回滚等；新增 migration/parity/ 验收记录（包含两个制品版本）；经 PR 更新 release/stable.json；手动运行 release-publish.yml 的 stable + acceptance_evidence，在受保护环境人工批准后签署。
9. App APK 通道：推送 `app-v<version>` 标签，或手动运行 `app-release.yml`，先用与 `PackageIdentity.props` 相同的规则校验版本、通道与 `version_build`，再在受保护环境用正式 Release Keystore 构建并签名 APK；`apksigner` 拒绝调试证书，`aapt2` 精确核对包名 / `versionCode` / `versionName` 后发布不可变 Release `app-<version>`。`preview` 运行随后用 `update-app-release-spec.mjs` 自动向 `main` 提 PR 更新 `release/preview.json`；PR 合入后 `release-publish.yml` 自动重新计算 APK 的 SHA-256 并签发 `channel-preview`。这一步只发布 APK 本身，不会自动代替清单签名。

## 一次性 GitHub 设置（必须由仓库负责人完成）

### 自动 PR 身份

Settings → Secrets and variables → Actions 新增 UPDATE_PR_TOKEN，推荐 GitHub App 短期令牌，或仅授予本仓库 Contents:write、Pull requests:write 的 fine-grained PAT。机器人 PR 仍需正常审核。默认 GITHUB_TOKEN 创建的 PR 通常不会触发 pull_request 工作流，所以不能用它替代。没有 secret 时夜间更新工作流明确失败而不是伪造成功。

### 发布签名

本机仓库外安全目录运行：

    node tooling/release-manifest-sign.mjs keygen <outside-repo-dir>

只把输出的 raw Ed25519 publicKey（base64）通过 PR 写入 src/DshMobile.Runtime/Updates/release-trusted-keys.txt，随后构建并安装包含新公钥的 Android APK。
在 Settings → Environments 建立**两个**环境，都加环境 Secret `DSHM_RELEASE_SIGNING_KEY`（完整私钥 PEM），轮换时一起更新：

  - `release-preview`：Deployment branches 仅 `main`，**不要**加 required reviewers。push / 每周定时续签 / dispatch 的运行必须能无人值守完成，加了审批人会让每次自动签发都停在「等待审批」（2026-11-19 实测卡住 12 小时）。若用 `app-v*` 标签发布 App，还需在 Deployment branches and tags 中允许该标签。
  - `release-signing`：Deployment branches 仅 `main`，并加 required reviewers（单人维护时不要开 Prevent self-review，否则自己的运行无法批准）。仅 `stable` 使用；同样为 `app-v*` 标签放开部署。

不要将私钥放进代码、日志或 Artifact。未设置公钥的 App 如实报 UPDATE_NO_TRUSTED_KEYS。将 Preview / Stable 都当成需要验证的签名清单，不要跳过验签。

### App APK 发布签名（与清单签名分离）

`app-release.yml` 签名 APK 使用的是 **Android Release Keystore**，与上面的清单 Ed25519 密钥 `DSHM_RELEASE_SIGNING_KEY` 完全分离：前者决定 Android 是否允许覆盖安装，后者决定 App 是否信任下载到的 `release-manifest.json`。两套密钥分别生成、分别轮换，不能复用，也不要把任一份写进仓库、日志或 Artifact（ADR-0023 / ADR-0049）。

在仓库外安全目录一次性生成 Keystore（PKCS#12；请离线备份，丢失后无法再覆盖安装已发布的 App）：

    keytool -genkeypair -v \
      -keystore dshmobile-release.keystore \
      -alias dshmobile \
      -keyalg RSA -keysize 4096 -validity 10000 \
      -storetype PKCS12

生成 base64（只粘贴到 GitHub Environment Secret，不要提交或打印到日志）：

    # PowerShell
    [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path .\dshmobile-release.keystore)))
    # Linux / macOS
    base64 < dshmobile-release.keystore | tr -d '\n'

在 Settings → Environments 的 **`release-preview`** 与 **`release-signing`** 两个环境分别配置同一组 Secret：

- `DSHM_APK_KEYSTORE_BASE64`：上述 base64 编码的完整 PKCS#12 Keystore。
- `DSHM_APK_KEY_ALIAS`：`keytool` 的 alias（示例为 `dshmobile`）。
- `DSHM_APK_STORE_PASS`：Keystore 口令。
- `DSHM_APK_KEY_PASS`：key 口令。

两个环境必须使用**同一张证书**（同一 ApplicationId `io.github.maiji1990.dshmobile`）：这样 `preview` 安装包可以被后续同版本 / 更高版本 `stable` 原地覆盖升级，反之亦然；不同证书会产生 `APP_SIGNATURE_MISMATCH`，只能卸载重装。`release` job 的第一个步骤会检查四个 Secret 均非空，缺任一立即 `::error::` 失败，绝不回退调试签名。`UPDATE_PR_TOKEN` 仍是**仓库级** Secret（`open-preview-pr` job 不绑定签名环境），用于自动提交 `release/preview.json` PR。

`app-release.yml` 支持两种触发：推送 `app-v<version>` 标签（版本取自标签，`version_build` 固定 0，`-preview.N` / `-rc.N` 自动归 preview，其余归 stable），或 `workflow_dispatch`（显式 `version` / `channel` / `version_build` / `open_spec_pr`）。准备 job 会拒绝 preview 版本进入 stable、stable 版本进入 preview、非法槽位，以及已存在的 `app-<version>` Release（不可变门禁）。如果使用标签触发且环境配置了 Deployment branches 限制，需要在两个环境的 “Deployment branches and tags” 中额外允许 `app-v*` 标签（或改用从 `main` 的 `workflow_dispatch`）。

### Workflow 权限

runtime-layers 的 publish job 使用 contents:write；`app-release` 的 prepare 只读，`open-preview-pr` 通过 `UPDATE_PR_TOKEN` 提交规格 PR，真正上传 APK 的 `release` job 才声明 contents:write 并绑定受保护环境。自动 PR 的 UPDATE_PR_TOKEN 具有最小写权限但不得访问签名私钥。主分支设置要求 android-dotnet / runtime-layers checks 与代码审核。请定期轮换 PAT/审阅自动化依赖。

## 操作

- Actions → upstream-update-proposals → Run workflow → runtime / dsh / assets / all。仅运行指定组件时，其余 matrix 项会跳过，不再无故要求 PR token。使用 `all` 后各任务独立处理。
- main 发布 Runtime/DSH 成功后，`workflow_run` 会自动触发 assets 对账；需要负责人预先配置 `UPDATE_PR_TOKEN`。若发布后没有同步 PR，优先检查该工作流的 `assets` 任务和 GitHub API 资产摘要。
- GitHub Actions 的 `workflow_run` 只检查 main 已成功的构建作业，不下载执行其上传的脚本或其他不可信产物。
- 本地检查：node tooling/update-upstream.mjs --component runtime --check
- 本地检查：node tooling/update-upstream.mjs --component dsh --check
- 本地检查：node tooling/update-upstream.mjs --component assets --check
- App APK：Actions → app-release → Run workflow（`version` / `channel` / `version_build` / `open_spec_pr`），或推送标签 `app-v0.1.1-preview.1`。标签推送的 `version_build` 固定为 `0`，preview/rc 自动进入 preview 通道。
- `app-<version>` 是不可变 Release：已存在时 prepare 直接失败；需要重新发布只能提升版本号，不能删除或覆盖 tag。APK 文件名固定为 `dshmobile-app-universal-<version>.apk`，同目录 `.sha256` 使用 LF，可在 Linux 上 `sha256sum -c dshmobile-app-universal-<version>.apk.sha256`。
- 发布前的硬门禁：`release` job 先检查四个 `DSHM_APK_*` Secret；随后全量测试、`fetch-runtime.ps1`、正式签名净构建，再用 `apksigner verify --print-certs` 拒绝 `CN=Android Debug`，用 `aapt2 dump badging` 精确核对包名 / `versionCode` / `versionName`。任何一项失败都不要绕过或改用调试签名。
- preview 的 `release/preview.json` 更新由 `open-preview-pr` 自动提 PR（需要仓库 Secret `UPDATE_PR_TOKEN`）；工具只替换同 `abi` 的 `kind: "app"` 条目并拒绝 `versionCode` 降级。PR 合入 `main` 后，`release-publish.yml` 因路径变化自动把新 APK 计入清单并签发 `channel-preview`。若手动 `open_spec_pr=false`，必须自行更新规格并触发清单发布，APK Release 本身不会让 OTA 生效。
- stable 通道仍走人工：`app-release` 可以用 `channel=stable` 发布正式签名 APK，但不会自动提规格 PR；`release/stable.json` 与 `release-publish.yml` 的 stable 签发仍需真机验收记录和受保护环境审批。
- 标签触发 `app-release` 时，如果 `release-preview` / `release-signing` 环境限制了 Deployment branches，需要允许 `app-v*` 标签，否则环境部署会被拒绝；也可以从 `main` 用 workflow_dispatch 发布。
- PR 检查失败时勿合并，排查 npm lock、provenance、Node ABI、Debian snapshot、重复构建 SHA、DSH profiles 兼容。
- Release 存在但 App 仍旧：先确认 assets 更新 PR 已合并，再检查 Android CI 的 Stage pinned Runtime and DSH assets 步骤；在线更新仍依赖单独的签名通道。
- 如果 Node 26 未通过真机兼容性验证，保持 Node 24 策略直至确认。不要为追求新版本绕过测试门禁。
- `release/preview.json` 是上一次已发布且审核通过的制品组合：Runtime/DSH 候选升级 PR 中它可以暂时落后于 `runtime-build.lock`。只有对应 GitHub Releases 都实际存在时，assets PR 才会对齐；测试验证清单内部版本关系，而非要求与尚未发布的候选版本相等。
- 每日任务可能因为 GitHub token 未设置、npm 无新版本或 Release 尚未发布而不产生 PR：分别查看错误/跳过/无差异的 Actions 日志。`UPDATE_PR_TOKEN` 未设置是硬性配置错误，不能静默忽略。
- `android-dotnet.yml` 上传的 Artifact 仍只是未正式验收的 APK preview；正式签名 APK 由 `app-release.yml` 发布。发布成功不等于真机升级通过：覆盖安装、保留 user-data、`channel-preview` 端到端下载安装仍须真机验收并登记。

## 范围

此阶段实现最新版本检测 → 可审阅 PR → ARM64 验证 → 独立 GitHub Release → Release digest 同步 → 预览规格生成 → 正式签名 App APK 发布与 preview 规格 PR。真正的 signed channel manifest 发布受环境配置和人为审核约束，Stable 完全人工审核，设备端下载与安全更新继续遵循当前 C# 实现的安全策略。
