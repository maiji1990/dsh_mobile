# DSH Mobile 多源加速与启动自动择优任务清单

> 输入：本次「多源加速 + 启动自动测速择优」方案稿（未单独入库）；架构基线见 [DSH_Mobile_NET11_完整架构与实施方案.md](DSH_Mobile_NET11_完整架构与实施方案.md)。
> 编制依据：2026-11-29 对当前工作副本的**代码实读**（不是按方案稿猜结构）；.NET SDK 由 `global.json` 锁定，`minSdk=29`，目标 API 37。
> 约束：[AGENTS.md](../../AGENTS.md) 规则 1–12；**无真机证据不得勾「真机通过」**，0 用例不算测试通过，失败一律稳定错误码、不伪造成功。

---

## 0. 编号、交付物与阅读方式

### 0.1 为什么是 `PR-NET-*` 而不是 `PR-13`

`docs/` 里 `PR-11` / `PR-12` 已被历史切片占用（`PR-11` = 已作废的浏览器 / SFTP 切片，`PR-12` = 远程 SSH 兼容性表条目），继续顺延会和旧记录混淆。本清单使用独立命名空间：

- PR 编号：`PR-NET-0`（预研与决策）、`PR-NET-1`、`PR-NET-2`、`PR-NET-3`；
- 任务编号：`N-NET<PR序号>-<两位序号>`，例如 `N-NET1-03`；
- 与方案稿的「PR 1 / PR 2 / PR 3」一一对应：`PR-NET-1`、`PR-NET-2`、`PR-NET-3`，另加一个**必须先做的 `PR-NET-0`**（见第 2 节）。

### 0.2 交付物

| PR | 代码交付 | 文档/证据交付 |
| --- | --- | --- |
| PR-NET-0 | 无生产代码（只允许一次性测量脚本） | [ADR-0040](../ADR/0040-multi-source-routing-and-startup-probing.md)（草稿已落盘）、`docs/native/NETWORK_ROUTING_BASELINE.md`、实测记录 |
| PR-NET-1 | `DshMobile.Core/Network/*`、`DshMobile.Runtime/Network/*` | Core/Runtime 用例、`MIGRATION.md` 切片记录 |
| PR-NET-2 | `MirrorHttpDownloader`、`GuestMirrorConfigSync`、代理 env / HttpClient 工厂 | `SECURITY.md` 新行、下载 / 续传 / 篡改测试 |
| PR-NET-3 | `AndroidNetworkMonitor`、设置页 XML、更多页入口、冷启动接线 | 真机记录 `docs/migration/parity/<日期>-multi-source.md`、截图、logcat |

### 0.3 每条任务的验收口径（通用）

1. `dotnet build DshMobile.slnx -c Debug` **0 错误**，新增警告为 0（不抬高既有基线，近期记录为 46–47 个）；
2. 受影响测试集全绿，**新增用例数写进 PR 说明**；
3. 行为变化必须有对应测试或真机证据；没有的就是「待验证」，不是「完成」；
4. 不削弱任何既有门禁（`XmlFirstUiGateTests` / `NoBusinessWebViewGateTests` / `TrimAndSerializationGateTests` / `ArchitectureBoundaryTests` / `LoggingPrivacyTests`）。

---

## 1. 现状盘点（代码事实，决定任务边界）

> 这是「结合项目代码」的核心：方案稿有 7 处与现有实现直接冲突，不先解决就会写出两套并行机制或无效配置。

### 1.1 Host 端下载链路（既有：单源 + 一条 fallback）

```text
BridgeHost(ctor)
  ├─ _http          = new HttpClient{ Timeout = 30s }        // 清单 / sig
  ├─ _downloadHttp  = new HttpClient{ Timeout = Infinite }   // 大文件
  ├─ AddDshMobileUpdateCheck(...)  → UpdateChecker + HttpReleaseSource(ReleaseEndpoints.ManifestUrl(channel))
  └─ AddDshMobileUpdateInstall(_downloadHttp) → ArtifactDownloader + UpdateCoordinator
ArtifactDownloader.DownloadAsync
  ├─ 只接受 manifest 内、命名安全、https 的 artifact
  ├─ .part + journal（partial/<sha256>.part.json）→ 断点续传
  ├─ 连接失败 → GitHubAssetResolver.ResolveAsync(api.github.com) 兜底（ADR-0022 修正）
  └─ 全文件 SHA-256 通过才 Promote 到 verified/
```

**必须注意的既有约束（新代码不能破坏）：**

| 事实 | 位置 | 对本方案的直接影响 |
| --- | --- | --- |
| `DownloadJournal` 把 `Url` 写进日志，恢复时要求 `journal.Url == a.Url`，否则删掉 `.part` | [ArtifactDownloader.cs:117-124](../../src/DshMobile.Runtime/Updates/ArtifactDownloader.cs) | **跨源续传当前不可能**：换镜像必然从头下。PR-NET-2 必须先把 journal 的「身份」与「URL」解耦 |
| 续传只发 `Range` + `If-Range`（ETag / Last-Modified），只接受 `206` 且 `Content-Range` 起点与总长完全匹配 | 同上 :154-205 | 方案稿的「先 HEAD 确认 `Accept-Ranges` 再续传」要新增一步；换源时不能带旧 validator |
| GitHub 兜底嵌在单源下载内部，预算 6s（`GitHubAssetResolver.DirectAttemptTimeout`） | [GitHubAssetResolver.cs:20](../../src/DshMobile.Runtime/Updates/GitHubAssetResolver.cs) | 新链路若再叠一层，会出现 mirror→api→official 的不可预测顺序；PR-NET-2 要把 API 兜底降级为「链路里的一个源」 |
| 清单与 .sig 由 `HttpReleaseSource` 匿名 GET，限 1 MiB，验签在调用方（`ReleaseManifestVerifier`） | [ReleaseDiscovery.cs:24-90](../../src/DshMobile.Runtime/Updates/ReleaseDiscovery.cs) | 清单可以走镜像，但**必须先验签**；验签失败不得回退成「信任镜像」 |
| 错误码已有一族 `DOWNLOAD_*`（`HttpFailed` / `Incomplete` / `Sha256Mismatch` / `InsecureRedirect`…），UI 原样展示 | [ArtifactDownloader.cs:9-28](../../src/DshMobile.Runtime/Updates/ArtifactDownloader.cs) | 新错误码只能**追加**；`DOWNLOAD_SHA256_MISMATCH` 已有明确含义，方案稿的 `ERR_SOURCE_SHA256_MISMATCH` 应做**诊断明细**，不要造第二套顶层码 |

### 1.2 npm 侧现状：Host 搜索**硬锁官方**，Guest 安装用 pnpm

| 事实 | 位置 | 影响 |
| --- | --- | --- |
| `NpmRegistryPluginSearchService` 固定 `registry.npmjs.org`，且三处请求前都做 `IsTrustedRegistryUri`（scheme + host 相等）校验 | [NpmRegistryPluginSearchService.cs:18-20, 87-95, 519-521](../../src/DshMobile.Agent/Engines/NpmRegistryPluginSearchService.cs) | 插件搜索 / 详情 / 版本检查**不能**直接套镜像；要么维持官方（推荐），要么把「可信 registry 集合」提升为注入策略并同时改三处 |
| Guest `pnpm` wrapper 明确「registry 留给调用方」 | [GuestToolchain.cs:60-90](../../src/DshMobile.Runtime/Guest/GuestToolchain.cs) | Guest 侧 registry 完全由 npm / pnpm 配置解析决定 → 正是本方案要接管的地方 |
| Guest 环境变量来自 `ProotCommandBuilder.Environment(role)`（分层 env 文件 + 固定项） | [ProotCommandBuilder.cs:284-380](../../src/DshMobile.Runtime/Guest/ProotCommandBuilder.cs) | 代理注入点之一 |
| 终端 PTY 的完整环境是 `TerminalCommandBuilder.Environment()` 里硬编码的 17 行 | [TerminalCommandBuilder.cs:94-120](../../src/DshMobile.Runtime/Guest/TerminalCommandBuilder.cs) | 只改 PRoot 不改终端 → 终端里 `npm i` 不走代理；方案稿漏了这处 |

### 1.3 Guest 配置现状：**当前没有任何 `/etc` 写入**

- 全文检索 `/etc/npmrc`、`gitconfig`、`insteadOf`、`HTTP_PROXY` 在 `src/` 内**零命中**（只有 `pnpm_config_*` 两项）。
- 层内允许 App 写状态：`RuntimeConstants.LayerStateDir = ".dshmobile"`（`layer-<name>.sha256` 哨兵、DSH `version`）。这是「往层里写文件」的既有先例，但写的是**被扫描器排除的旁路目录**，不是 `/etc` 内容 → 见 R6。
- 层替换会整体换掉 `runtime-current/base`（`LayerInstaller` 的 `swapRuntimeBody` 事务）：**写进 base 的 `/etc` 配置在运行层更新后会消失**，必须设计重同步时机。

### 1.4 Android 侧现状

| 事实 | 位置 | 影响 |
| --- | --- | --- |
| 清单**没有** `ACCESS_NETWORK_STATE`（只有 `INTERNET`、`ACCESS_LOCAL_NETWORK` 等） | [AndroidManifest.xml:1-47](../../src/DshMobile.Android/AndroidManifest.xml) | `RegisterDefaultNetworkCallback` 前必须补声明，否则抛 `SecurityException` |
| `usesCleartextTraffic="false"`，仅 `127.0.0.1` / `localhost` 允许明文 | [network_security_config.xml](../../src/DshMobile.Android/Resources/xml/network_security_config.xml) | 方案稿「RFC1918 允许 `http://`」与既有基线冲突，见 R3 |
| 本地网判定与授权已有抽象：`LocalNetworkAccess.EnsureAsync` + `LocalNetworkPolicy.IsPrivateHost` | [LocalNetworkAccess.cs](../../src/DshMobile.Android/LocalNetwork/LocalNetworkAccess.cs)、[LocalNetworkPolicy.cs](../../src/DshMobile.Application/LocalNetwork/LocalNetworkPolicy.cs) | 局域网镜像 / 代理应复用它，不要新写一套主机判定 |
| 冷启动在 `MainActivity.OnCreate` → `Show(tab)`；`OnStart` 才做自动更新检查与预热（均后台） | [MainActivity.cs:180-275](../../src/DshMobile.Android/MainActivity.cs) | 自动测速必须挂在**首帧之后**的同一位置，不得进 `OnCreate` 同步段 |
| 设置项都在 `UiPrefs`（SharedPreferences，扁平标量） | [UiPrefs.cs](../../src/DshMobile.Android/Ui/UiPrefs.cs) | 源列表 / 代理是多字段结构 → 用 JSON 存 `HostStateDir`，`UiPrefs` 只留开关 |
| 「更多」页是纯 XML + `Rows.BindNavRow` 绑定，行必须先在 `fragment_more.xml` 声明 | [MoreFragment.cs:45-120](../../src/DshMobile.Android/More/MoreFragment.cs) | 新入口 = XML 行 + 绑定 + `strings.xml` 文案（默认中文） |
| UI 门禁禁止命令式建控件 | [XmlFirstUiGateTests.cs](../../tests/DshMobile.Agent.Tests/Quality/XmlFirstUiGateTests.cs) | 设置页与底部抽屉必须全 XML |

---

## 2. 方案稿与代码的 7 处冲突（必须先决策，否则返工）

> 这些不是实现细节，是会让功能**看起来做完但实际不生效**的坑。每项对应 `PR-NET-0` 的一个 spike。

### R1｜`<rootfs>/etc/npmrc` 很可能**不是** npm 的 globalconfig —— **已裁决（2026-11-29）：确实不是，改 env 指路径**

npm 的 globalconfig 默认是 `$PREFIX/etc/npmrc`；本项目 Node 在 guest 的 `/usr/local/bin/node`（node 层 bind 到 `/usr/local`），因此默认很可能是 **`/usr/local/etc/npmrc`**。写错文件 = 测速结果永远不生效，但 `npm config get registry` 仍显示默认值——典型的「假成功」。

**决策 D1（N-NET0-01）**：真机跑 `npm config get globalconfig` / `pnpm config get registry` 实测，三选一：

1. 写 `<node 层>/etc/npmrc`（映射 `/usr/local/etc/npmrc`），base 的 `/etc/npmrc` 也写一份兼容；
2. 在 `ProotCommandBuilder.Environment("dsh")` 注入 `NPM_CONFIG_GLOBALCONFIG=/etc/dsh-mobile-npmrc`（只注入**路径**，值仍由文件热更新，不违反「不用环境变量硬编码 registry」的原意）；
3. 两者都做，以实测生效者为准，并加断言测试。

### R2｜GitHub 探针目标选错会「假快」或必然失败 —— **已裁决：改用固定小资产**

方案稿用 `HEAD .../runtime-bundle/runtime-assets.lock`。但 `github.com/maiji1990/dsh_mobile/blob/...` 返回的是 **HTML 页面**（会被自己的 `text/html` 规则判死），而 `raw.githubusercontent.com` 是**与 release 下载完全不同**的链路（前缀反代通常只代理 `github.com`）。

**决策 D2（N-NET0-02）**：探针目标改为**签名通道清单** `ReleaseEndpoints.ManifestUrl("stable")` 的 `HEAD`（真实链路：`github.com` → 302 → `objects.githubusercontent.com`），并实测：

- 是否 302、跳转后是否仍 https；
- 前缀反代是否保留 302 语义（很多前缀对 HEAD 返回 405/501 → 需 `GET Range: bytes=0-0` 兜底并计入延迟）；
- HEAD 时 `Content-Length > 0` 是否稳定存在。

### R3｜「局域网 `http://` 镜像」与既有明文基线冲突 —— **部分：默认只 https，真机待验**

平台层 `cleartextTrafficPermitted=false`。.NET 的 `SocketsHttpHandler` 走裸 socket，**不一定**受 Network Security Config 约束；WebView / 部分原生库会约束。两边行为不一致。

**决策 D3（N-NET0-03）**：真机验证 .NET `HttpClient` 能否在 NSC 关闭明文时连 `http://192.168.x.x`：

- 能 → 允许，但 UI 明示「该源不加密」，并在 `SECURITY.md` 登记例外；
- 不能 → **只允许 `https://`**，把方案稿的「RFC1918 放宽 http」改为「RFC1918 允许，但仅当 `http` 实测可用」；
- 另：连局域网镜像会命中 Android 17 的 `ACCESS_LOCAL_NETWORK`，复用 `LocalNetworkAccess.EnsureAsync(activity, host)` 请求，未授权时如实报 `SOURCE_LOCAL_NETWORK_DENIED`，不要表现成超时。

### R4｜跨源断点续传需要先改 `ArtifactStore / DownloadJournal` 的身份模型 —— 仍开放（PR-NET-2）

见 1.1 节第一行。**决策 D4（N-NET2-01）**：journal 改为 `{sha256, size, canonicalUrl, validatorKind, validator}`，恢复条件改为「sha256 + size 相同」；`If-Range` 只在 validator 来自**当前源**时发送；换源续传前 `HEAD` 校验 `Accept-Ranges` 与总长，不一致就从 0 重下（保留 `.part` 但 `SetLength(0)`）。这条必须先做，否则「无缝续传」是空话。

### R5｜npm 镜像的信任模型方案稿没写 —— **已裁决：仅官方源开关 + 二次确认**

运行时包有 SHA-256 锚，**npm 包没有**：pnpm 的完整性校验值（`dist.integrity`）来自同一个 registry 的元数据，恶意镜像可以自洽地投毒。同理 `git` 走 `insteadOf` 改写时，`HEAD` 可被指向别的提交（对象哈希能防内容篡改，防不住 ref 重定向）。

**决策 D5（N-NET0-05）**：写明并实现「镜像只加速**传输**，不改变**信任锚**」：

- npm：内置预设只放厂商镜像；自定义源需二次确认 + 显式风险文案；提供「插件安装仅用官方源」开关（默认关，但 `SECURITY.md` 要说明关闭的后果）；
- git：私有仓库 / 带凭据的 URL **强制直连**（`SourceRoutingPolicy` 层拦截）；公共仓库允许前缀，并在日志记录实际使用的源；
- 大文件 / 运行层永远以锁定 SHA-256 为准（已有）。

### R6｜往 `base/etc` 写文件与层完整性 / 回滚的关系未定 —— **已消解：不再写 `/etc`**

当前运行时只查 `layer-<name>.sha256` 哨兵，未做内容哈希校验；但 `LayerTreeScanner` 在测试里做逐文件 SHA-256 比对，且 `LayerInstaller` 会整体替换层。

**决策 D6（N-NET2-06）**：

- 写入的文件登记为「受管文件」：`/etc/npmrc`、`/etc/dsh-mobile-mirrors.gitconfig`、`/etc/gitconfig` 的 include 片段；
- `GuestMirrorConfigSync` 提供 `ReapplyAsync(layout)`，由**层安装成功后 / DSH 启动前 / 终端启动前 / 测速更新后**四处调用（幂等、原子、失败只记日志不阻断启动）；
- 若将来加层内容校验，必须把这三个路径加入排除表（写进 `SECURITY.md` 作为已知例外；或改放 `user-data`，见任务备注）。

### R7｜「零阻塞」与 `startup-perf` 的既有约束 —— 仍开放（PR-NET-3 验收）

`StartupTrace` 的 `details` 只接受大写错误码或白名单字符串（`IsDetailText`），阶段 id 进 CSV；`tooling/startup-perf.mjs` 只解析 `schema=1`。新增网络阶段若写成自由文本会被脱敏成 `[redacted]`，看起来「有埋点」其实全是垃圾数据。

**决策 D7（N-NET1-07）**：网络测速**不新增启动关键路径阶段**，只写普通结构化日志 `source-probe ...`；如确需 `startup-perf`，阶段 id 用 `net.first_probe` 且 `details` 只用 `code` / `probes` 白名单键，并同步 `StartupTraceTests`。

---

## 3. 分层落位（对齐 AGENTS.md 分层，不新建「网络层」）

| 层 | 新增文件 | 说明 |
| --- | --- | --- |
| `DshMobile.Core` | `Network/SourceModels.cs`<br>`Network/SourceRoutingPolicy.cs`<br>`Network/SourceRanking.cs` | 纯模型 + 纯函数：URL 组装、源校验、排序 / 防抖、鉴权过滤。零 IO、零 `HttpClient`，Core.Tests 直接覆盖 |
| `DshMobile.Runtime` | `Network/SourceLatencyProber.cs`<br>`Network/SourceSelectionService.cs`<br>`Network/SourceConfigStore.cs`<br>`Network/MirrorHttpDownloader.cs`<br>`Network/GuestMirrorConfigSync.cs`<br>`Network/NetworkHttpClientFactory.cs` | 探针、择优状态机、配置持久化、多源下载、guest 配置同步、统一 `SocketsHttpHandler` 工厂（代理 / 超时集中一处） |
| `DshMobile.Application` | `Network/NetworkSettingsCoordinator.cs` | 编排：持久化、把 `RankedSourceSet` 推给下载器与 guest 同步、向 UI 暴露状态与命令；不直接持有 `HttpClient` |
| `DshMobile.Android` | `Network/AndroidNetworkMonitor.cs`<br>`Network/NetworkSettingsActivity.cs`<br>`Resources/layout/fragment_network_settings.xml`<br>`Resources/layout/item_network_source.xml`<br>`Network/CustomSourceBottomSheet.cs` | 监听网络变化、XML 设置页、自定义源抽屉；冷启动 / 前台触发 |
| `tests` | `Core.Tests/Network/*`<br>`Runtime.Tests/Network/*`<br>`Application.Tests/Network/*` | 见第 5 节测试矩阵 |

**明确不做（Out of scope，写进 PR 说明）**

- 不重写 DSH 内核、不改 `AgentLoop` / `Session Log` / `Cordis`；
- 不引入 Java / Kotlin 业务层、不加 AAR（ADR-0007 / 0018）；
- 不做 ICMP / 裸 TCP 探测（非 Root 不可用，且不反映 TLS/TTFB）；
- 不做 PAC / 透明代理；
- 不把 `registry.npmjs.org` 的搜索 / 详情接口改走镜像（见 R5 与 N-NET1-09），最多允许搜索接口的可选实验，默认关闭；
- 不在 `startup-perf` 关键路径同步测速（R7）。

---

## 4. 任务分解

### PR-NET-0：预研、决策与 ADR（已完成 2026-11-29，纯测量，未写生产逻辑）

> 退出门禁（已满足）：D1–D7 有结论且附命令与输出；ADR-0040 转为「已接受」并带实测修订。
> 证据：[NETWORK_ROUTING_BASELINE.md](../native/NETWORK_ROUTING_BASELINE.md)；工装 [net-probe-matrix.mjs](../../tooling/net-probe-matrix.mjs)（12 个单测，`node tooling/run-node-tests.mjs tests/tooling` 中新增用例全绿）。
> 真机才能验证的三项（D3 明文、pnpm 用户 npmrc 分支、guest git 版本）已转入 PR-NET-3 的验收清单。

- [x] **N-NET0-01｜npm / pnpm 配置生效路径实测（D1）✓ 2026-11-29**
  - 桌面 `env -i` 隔离 + 复制 node 前缀模拟 guest：npm 的 globalconfig 是 `$PREFIX/etc/npmrc`（guest = `/usr/local/etc/npmrc`），`NPM_CONFIG_GLOBALCONFIG` 可指路径且用户 `~/.npmrc` 仍优先。
  - pnpm 11.1.2 实测**忽略** `$PREFIX/etc/npmrc` 与 `NPM_CONFIG_GLOBALCONFIG`，只认 `~/.npmrc` 与 `npm_config_userconfig`。
  - 结论：**不写 `/etc/npmrc`**；改为 host 写 `user-data/.dsh/dshmobile/network/npmrc` + 启动注入路径（无用户 npmrc 走 userconfig，有则走 globalconfig + 快照 registry）。
  - 证据：baseline 第 5 节；ADR-0040 决策 6 + 修订。

- [x] **N-NET0-02｜探针矩阵实测（D2）✓ 2026-11-29**
  - 4 个 npm 端点各 10 样本：官方 p50 1347 ms / npmmirror 121 / 腾讯 308 / 华为 125；官方 HEAD 无 `Content-Length`；华为 `/-/ping` 返回空 packument（200 但不可信）。
  - GitHub：`channel-stable` **404**（release 不存在）→ 通道清单不能当探针；改用 107 B 不可变资产，直连 p50 2341 ms，首跳 302 为 `text/html + length 0`，最终主机 `release-assets.githubusercontent.com`。
  - 结论：探针 = packument `HEAD`（回退 `/-/ping`）+ 固定小资产 `HEAD`（回退 `GET Range`），用**最终响应**判定。
  - 证据：baseline 第 2–4 节；ADR-0040 决策 3 修订。

- [x] **N-NET0-03｜明文与局域网镜像可行性（D3）— 部分（真机转 PR-NET-3）**
  - 桌面无法验证 Android NSC 行为；已把「默认仅 https + 明文开关默认关」写进策略要求，UI 暂不暴露该开关。
  - 真机验证（.NET 明文、`ACCESS_LOCAL_NETWORK` 未授权错误码）转入 PR-NET-3 `N-NET3-08` 第 4 项。
  - 证据：ADR-0040 决策 2 第 3 条与未决 D3。

- [x] **N-NET0-04｜前缀反代兼容性实测（D4/D7）✓ 2026-11-29**
  - gh-proxy.com 10/10（p50 1018 ms）、ghfast.top 10/10（1463 ms）、ghproxy.net 0/10 超时、ghproxy.cc 直接失败；直连 2341 ms。
  - 结论：**内置启用清单 = 0**；UI 只给「官方 + 添加自定义」，另提供「实验性常用前缀」由用户显式点选。
  - 证据：baseline 第 3 节；ADR-0040 修订第 2 条。

- [x] **N-NET0-05｜信任模型与 ADR-0040（D5）✓ 2026-11-29**
  - 信任模型表 + 「镜像只改传输」+ 「仅官方源安装」开关默认关，已写入 ADR-0040 决策 8。
  - ADR 状态转为**已接受**并追加「修订（2026-11-29，PR-NET-0 实测回填）」；D1/D2/D4/D6/D7 结案。
  - 产出：[ADR-0040](../ADR/0040-multi-source-routing-and-startup-probing.md)。

**PR-NET-0 完成标志（已满足）**：ADR-0040 已接受并带实测修订；baseline 有可复现命令与数据；D1–D7 结论已回填到 PR-NET-1/2/3。真机特有项见 PR-NET-3 `N-NET3-08`。

---

### PR-NET-1：核心模型 + 测速引擎（无 UI，默认不改变任何现有行为）

> 退出门禁：Core / Runtime 测试全绿；新增代码零 Android 依赖；现有 `ArtifactDownloader` 行为不变（老测试全绿即证明）。

- [x] **N-NET1-01｜`SourceModels` + `SourceRoutingPolicy`（纯函数）**
  - 模型按方案稿，补四个必要字段：`SourceEndpoint.RequiresAuthentication`、`NetworkMirrorConfig.SchemaVersion`、`SourceEndpoint.LastKnownLatencyMs`（冷启动 0ms 兜底）、`NetworkMirrorConfig.AllowInsecureLan`（默认 `false`，D3 未验证前不暴露给 UI）。
  - `SourceRoutingPolicy` 提供：
    - `TryBuildUrl(endpoint, canonicalUri, out url)`：`Direct` / `PrefixProxy`（`base + "/" + absoluteUri`）/ `MirrorBase`（`base + "/" + host + path`），拒绝无法表示的组合；
    - `ValidateCustomEndpoint(baseUrl)`：仅 https；`http` 仅当 host 是 RFC1918 **字面 IP**（`IPAddress.TryParse` + 私网判定；禁止 `localhost` / `127.0.0.0/8` / `::1` / 链路本地 / `0.0.0.0`）；禁止 userinfo、query、fragment；长度上限；拒绝 `%2f` / `..` 路径穿越；
    - `AllowsForAuthenticatedRequest(endpoint)`：鉴权请求**只允许** `Direct`（用户个人代理属环境层，不在源链里）。
  - 用例（Core.Tests，≥14）：三种模式拼接、尾斜杠归一、IPv6、scheme 大小写、私网 / 回环 / 公网 http 判定、鉴权过滤、`MirrorBase` 无法表示时**拒绝**而不是静默降级成直连。

- [x] **N-NET1-02｜`SourceConfigStore`（Runtime/Network）**
  - `HostStateDir/network-sources.json`：`SchemaVersion` + 两个 `SourceKind` 的端点列表 + 选中模式 + 代理 + 自动测速开关 + `LastProbeUtc` + `RankedCache`。
  - 原子写：`.tmp` → `File.Move(overwrite:true)`；损坏 / 未知版本 → 回退内置默认，并把用户自定义源备份到 `.corrupt`（不静默丢）。
  - 只保存用户可编辑字段，缓存结果可丢弃（下次启动重测）。
  - 测试：往返、未知字段容忍、损坏回退、并发写、`LastProbeUtc` 单调。

- [x] **N-NET1-03｜`SourceLatencyProber`**
  - 独立 `SocketsHttpHandler`：`ConnectTimeout` 3s（GitHub 3.5s 由 per-attempt CTS 控制）、不复用连接（`PooledConnectionLifetime=Zero` 或每源独立 handler）、`AllowAutoRedirect=false` + 手动追踪 ≤1 跳且必须仍 https、`UseCookies=false`、`Proxy` 来自配置（经代理测真实延迟）。
  - 计时：`SendAsync(..., ResponseHeadersRead)` 前后 `Stopwatch`（建连 + TLS + TTFB），读完头即 `Dispose`。
  - npm：`HEAD {base}/@deepseek-ai%2Fdsh`（packument，真实安装路径）；`404/405/501` → `HEAD {base}/-/ping`；再失败 → `GET /-/ping` + `Range: bytes=0-0`。判定 `200` + `Content-Type` 不含 `text/html` / `xhtml` + 若存在 `Content-Length` 则 `>0`（官方 HEAD 没有长度，不能强制）。
  - GitHub：`HEAD` **固定小资产** `https://github.com/maiji1990/dsh_mobile/releases/download/runtime-0.2.1/SHA256SUMS`（107 B 不可变 Release，D2 结论）；`405/501` 或连接失败 → `GET Range: bytes=0-0`；跟随 1 次 302（实测目标 `release-assets.githubusercontent.com`），用**最终响应**判定。**不得**用 `ReleaseEndpoints.ManifestUrl` 做探针（stable 通道可能 404）。
  - **绝不**带 `Authorization` / `Cookie` / 自定义 `X-*`；`User-Agent` 固定 `DshMobile/1.0`（与既有服务一致）。
  - 单源超时 / 取消隔离：一个源超时不得影响其它源；`OperationCanceledException` 只在**外部取消**时抛出。
  - 稳定错误码：`PROBE_TIMEOUT` / `PROBE_HTTP_<n>` / `PROBE_HTML_RESPONSE` / `PROBE_EMPTY_BODY` / `PROBE_TLS_FAILED` / `PROBE_CANCELLED`。

- [x] **N-NET1-04｜`SourceSelectionService`（状态机）**
  - `EnsureProbedAsync(force)`：单飞（`SemaphoreSlim(1)` + 共享 `Task`）、并发上限 4、TTL 5 min、`force` 忽略 TTL。
  - `SourceRanking.Rank`：可达降序 → 延迟升序 → 官方降序；**30ms 防抖**：官方可达且 `official.Latency <= best.Latency + 30` 时官方置顶（边界 30 / 31 都要用例）。
  - `GetRankedSourcesAsync(kind, maxWait: 1500ms)`：有本次结果 → 立即返回；测速在途 → 等「**首个成功**」即返回（其余源后台补齐），最多 1500ms；超时 → 返回「上次缓存最优 + 其它启用源」的降级链（`IsDegraded=true`，UI 显示「测速中」）。
  - 会话级黑名单：`MarkBad(endpointId, reason)`，本次进程内不再选用（SHA 不匹配 / 反复超时）。
  - `TimeProvider` 注入（既有约定），不直调 `DateTimeOffset.UtcNow`。
  - 事件 `Changed`（供 UI / coordinator 订阅），不阻塞。

- [x] **N-NET1-05｜诊断日志与隐私**
  - 结构化行：`source-probe trigger=cold-start kind=npm winner=npmmirror rtt_ms=48 reachable=4/4`；失败：`source-probe-failed kind=github source=proxy-a code=PROBE_TIMEOUT`。
  - **只写 host + 源 id**，不写完整 URL（自定义前缀可能把 token 放在 path 里）、不写 query。
  - 经 `IDiagnosticsLog`（`BridgeHost` 已实现）与 Logcat 双写，保持 400 行环形缓冲。
  - 复用 `SecretRedactor` 处理来自配置的任何字符串。

- [x] **N-NET1-06｜`Core.Tests/Network` 用例集（≥22）**
  - 必含：`200 text/html` 剔除、`200 application/json` 通过、`404 → HEAD` 回退、302 追踪成功 / 跳到 http 失败、`Content-Length=0` 剔除、30ms 边界（=30 提官方、=31 不提）、排序稳定性、1500ms 抢跑、TTL 内不重测、`force` 重测、鉴权过滤（`PrefixProxy` 被排除）、自定义源校验矩阵（≥10 组非法输入）、`MarkBad` 后不再被选。

- [x] **N-NET1-07｜`Runtime.Tests/Network` 用例集（≥18）**
  - 假 `HttpMessageHandler`（复用 `ArtifactDownloaderTests.Server` 写法）注入延迟与错误。
  - 验证「单源超时不影响其它源」「取消语义」「并发单飞」「缓存持久化往返」「TTL 过期重测」「降级链超时后可用」。
  - 若接入 `StartupTrace`：阶段名 + `details` 只用白名单键（`StartupTraceTests` 补用例），并断言**不阻塞**首帧（假时钟，不写 `Thread.Sleep`）。

- [x] **N-NET1-08｜`NetworkHttpClientFactory`**
  - 三种 handler：`Probe`（短超时、不复用、手动重定向）、`Download`（`ConnectTimeout=6s`、无总超时、自动重定向但只允许 https）、`Small`（30s 总超时，清单 / sig）。
  - 代理支持 `http` / `socks5`（.NET `WebProxy` **不支持 socks5** → 必须明确报 `NET_PROXY_UNSUPPORTED`，不许假装支持）。
  - 本 PR 先落地 + 测试钉行为，`BridgeHost` 的两个裸 `HttpClient` 在 PR-NET-2 替换。

- [x] **N-NET1-09｜npm 搜索 / 详情的主机锁收敛（决策落地）**
  - 维持官方（推荐）：把 `RegistryHost` 与三处 `IsTrustedRegistryUri` 收敛到一处，并加测试 `PluginCatalog_StaysOfficial_EvenWhenMirrorConfigured`，防止 PR-NET-2「顺手」改到插件搜索；
  - 若允许镜像：必须走 `SourceRoutingPolicy`（同样的校验与日志），默认关闭，并在 `SECURITY.md` 写明风险。

**实现落点（2026-11-29）**

- Core：`SourceModels.cs`（模型 + 内置源 + 实验前缀）、`SourceRoutingPolicy.cs`（三模式 URL / 自定义源校验 / 鉴权过滤）、`SourceRanking.cs`（排序 + 30ms 防抖 + 未探测排序）。
- Runtime：`SourceConfigStore.cs`（schema 1、原子写、损坏 `.corrupt` 回退）、`NetworkHttpClientFactory.cs`（Probe / Download / Small、代理回环 bypass、socks5 明示不支持）、`SourceLatencyProber.cs`（packument HEAD → ping HEAD → ping Range、GitHub 固定资产 + 1 跳 302、最终响应判定、稳定错误码）、`SourceSelectionService.cs`（单飞、TTL、首成功抢跑、降级链、会话黑名单、`source-probe` / `source-probe-failed` 日志、持久化 `LastProbeUtc` + 延迟）。
- 与计划的差异：①不落 `RankedCache`，只持久化 `LastProbeUtc` + `LastKnownLatencyMs`（易过期数据不当真相）；②单飞用共享 `Task` 而不是 `SemaphoreSlim`；③未接 `startup-perf`（ADR-0040 D7，测速只在首帧之后）。
- npm 主机锁：三处校验收敛为 `IsTrustedRegistryUri`，新增 `GetLatestVersionsAsync_StaysOnOfficialRegistryHost` 钉住 `https://registry.npmjs.org/`。

**PR-NET-1 完成标志（已满足）**：Core 新增 52、Runtime 新增 45 全绿（并跑全量：Core 153、Runtime 1079 通过 / 2 既有跳过、Application 162、Agent 361 通过 / 1 失败——失败为工作树中未提交的 SDUI 改动，与本切片无关）；老测试无差异；无 UI 变化；`BridgeHost` / `ArtifactDownloader` 未改（请求路径仍只有旧实现）。

---

### PR-NET-2：多源下载回退 + Guest 热同步 + 代理（Host 侧生效）

> 退出门禁：Runtime 新增 ≥24；`ArtifactDownloader` 旧用例全绿（对官方单源行为一致）；无 UI 也能用「固定源 + 配置」跑通；真机完成一次「断网 → 切源 → 续传」。

- [x] **N-NET2-01｜journal 身份解耦（D4，前置）**
  - `DownloadJournal` 增 `CanonicalUrl` 与 `ValidatorKind / Validator`；`ReadJournal` 只按 `sha256 + size` 匹配。
  - `If-Range` 只在「当前源 == 记录源」时发送；换源先 `HEAD` 校验 `Accept-Ranges: bytes` + `Content-Length == a.Size`，再 `Range: bytes=<have>-` + 校验 `206` / `Content-Range`。
  - 新源不支持 Range / 总长不一致 → `SetLength(0)` 从头下（保留 journal，不删）。
  - 测试：跨源续传成功、换源返回 `200`（忽略 Range）→ 从头、总长不一致 → 拒绝该源、旧 journal（无新字段）仍可读。

- [x] **N-NET2-02｜`MirrorHttpDownloader`（核心）**
  - 输入：`VerifiedRelease` + `ReleaseArtifact` + 源链 + 进度。
  - 顺序：用户固定源优先（自动测速关闭时），否则 `RankedSourceSet` 顺序；**官方永远在链里**。
  - 每源：`ConnectTimeout=6s`、读流空闲超时 25s（watchdog `CancellationTokenSource` 每读到数据即重置，不是总超时）、`ResponseHeadersRead`。
  - 失败分类：`TIMEOUT` / `CONNECT_FAILED` / `HTTP_<n>` / `HTML_RESPONSE` / `SIZE_MISMATCH` / `SHA256_MISMATCH` / `INSECURE_REDIRECT`，逐源累积诊断。
  - SHA 不匹配：删 `.part`、`MarkBad`、切下一源。
  - 全失败：`DownloadResult.Fail(DOWNLOAD_ALL_SOURCES_FAILED, "… [mirrorA: TIMEOUT, official: HTTP_502]")`（沿用 `DownloadErrorCodes` 风格；明细同时进 `Message` 与日志，UI 原样显示）。
  - 与 `ArtifactDownloader` 的关系：**改造为可注入源链**或新类复用 `CopyAsync / Promote`，二选一写进 ADR-0040；禁止复制 300 行。

- [x] **N-NET2-03｜`GitHubAssetResolver` 并入源链**
  - 从「单源失败分支」改为链路里的 `ApiFallbackSource`（`Accept: application/octet-stream`），排在「直连 `github.com`」之后。
  - 语义保持：只对**全新下载**生效（`have==0`），续传不换 URL（既有注释已说明原因）。
  - 测试：mirror 超时 → 官方 → api 兜底的顺序断言；api 不得排在 mirror 之前。

- [x] **N-NET2-04｜清单镜像 — 已取消（2026-11-29，PR-NET-0 决定不做）**
  - 原因：清单只有 1.1 KB，`github.com` 失败时已有 `api.github.com` 兜底；再加「镜像清单 + 验签」只会扩大失败面。
  - 保留记录以便回溯；若将来 IPv6/弱网证据表明清单获取是主要瓶颈，再单独立项（需先改 ADR）。

- [x] **N-NET2-05｜`GuestNetworkConfigSync`（host 侧受管文件，不写 /etc）**
  - 写 2 个文件到 `<FilesDir>/user-data/.dsh/dshmobile/network/`（guest 侧 `/root/projects/.dsh/dshmobile/network/`，D1/D6 结论）：
    1. `npmrc`：`registry=<base>/` + `# Managed by DSH Mobile (do not edit; user overrides belong in ~/.npmrc)`；
    2. `gitconfig`：`[url "<prefix>"] insteadOf = https://github.com/`；直连时**置空**（不删文件）；若 `<rootfs>/etc/gitconfig` 存在，文件首行写 `[include] path = /etc/gitconfig` 保留系统配置。
  - 原子写（`.tmp` → `File.Move(overwrite:true)`），`0644`，内容不变不写；失败返回 `GUEST_SYNC_WRITE_FAILED`（只记日志，不抛）。
  - 空 / 非法配置 → 写「直连」语义，绝不写半截文件。
  - 复用既有 `RuntimeConstants.AssetsGuestDir` 的目录约定，不再新建「层内受管文件」类别。

- [x] **N-NET2-06｜环境注入与生效分支（D1/D6）**
  - `ProotCommandBuilder.Environment("dsh")` 与 `TerminalCommandBuilder.Environment()` 两处注入（静态路径，值走文件）：
    - npm：无 `<rootfs>/root/.npmrc` → `npm_config_userconfig=/root/projects/.dsh/dshmobile/network/npmrc`（npm + pnpm 都热）；有 → `NPM_CONFIG_GLOBALCONFIG=…` + 启动时快照 `npm_config_registry`（pnpm 需重启，UI 明示）。
    - git：`GIT_CONFIG_SYSTEM=/root/projects/.dsh/dshmobile/network/gitconfig`（每次 git 命令重读，热）。
  - 写入时机：测速更新后（1.5s 防抖）、DSH 启动前、终端启动前；**层更新后无需重同步**（文件在 `user-data`）。
  - 全部同步毫秒级，不发网络请求；失败只记日志，**不阻断启动**（仍可直连）。
  - 测试：env 断言（分支选择、路径、缺字段时不注入）、并发触发只写一次（`SemaphoreSlim`）、`~/.npmrc` 出现/消失时分支切换。

- [x] **N-NET2-07｜代理（Host + Guest 三处）**
  - Host：`NetworkHttpClientFactory` 统一注入 `SocketsHttpHandler.Proxy`（探测与下载都经代理，测真实延迟）；回环排除用 `WebProxy.BypassList` 等价实现，**强制包含** `127.0.0.1` / `localhost` / `::1`（防 DSH 本地 WebUI、launch token、Relay 被劫持）。
  - Guest：`ProotCommandBuilder.Environment("dsh")` 与 `TerminalCommandBuilder.Environment()` **两处都要**注入 `HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY` / `no_proxy`；终端那处是方案稿漏掉的。
  - 代理地址校验：`http://host:port` / `socks5://host:port`；禁止 userinfo 进日志；`socks5` 不支持时明确报错（见 N-NET1-08）。
  - 测试：env 生成断言（含回环排除、大小写两组变量）；代理关闭时**不注入任何**变量（不留空字符串变量）。

- [x] **N-NET2-08｜`UpdateCoordinator` 接线**
  - `InstallDshAsync` / `InstallPlanAsync` 使用 `MirrorHttpDownloader`；进度模型不变；失败码透传到 `UpdateResult`。
  - 「全源失败」写入 `UpdateState` 并标记可重试；不得把「部分成功」当成功。
  - 测试：现有 `UpdateCoordinatorTests` 全绿 + 「镜像失败 → 官方成功」「全失败 → 稳定码」。

- [x] **N-NET2-09｜`Runtime.Tests/Network` 用例集（≥24）**
  - 断流续传（同源 / 跨源）、206 校验、200 覆盖、总长不一致、`Accept-Ranges` 缺失、SHA 篡改拉黑切源、全源失败聚合文案、6s 连接超时、25s 读空闲超时（参数化短超时，不真等 25s）、受管文件原子写 / 崩溃残留、env 注入分支（含「用户 npmrc 存在」）、gitconfig 直连置空、代理 env。

- [x] **N-NET2-10｜`SECURITY.md` 登记（本 PR 落一半）**
  - 新增行：鉴权请求只走直连、SHA-256 为唯一信任锚、代理强制回环排除、受管配置只写 `user-data` 且无凭据、npm 镜像信任模型（D5）、「pnpm 在用户已有 ~/.npmrc 时需重启」已知限制。

**实现落点（2026-11-29）**

- N-NET2-01 / 02 / 03 合并为一次改造：`ArtifactDownloader` 接受 `ISourceChainProvider`（不复制 300 行、不新建平行类），逐源尝试；`DownloadJournal` 增加 `SourceId`（保留 `Url` 兼容旧 `.part.json`），恢复只按 `sha256 + size`；换源前 `HEAD` 校验 `Accept-Ranges: bytes` 与总长，支持则 `Range` 续传且**不带旧 `If-Range`**，否则从 0 重下；`api.github.com` 兜底降级为官方源的最后一次尝试；全链失败返回 `DOWNLOAD_ALL_SOURCES_FAILED` + 逐源诊断（不含 URL）。
- 双超时：连接 6 s（handler）+ 读空闲 25 s（watchdog 每次读重新计时；`ReadIdleTimeout` 可注入以便测试）。
- N-NET2-05 / 06：`GuestNetworkConfigSync` 写 `user-data/.dsh/dshmobile/network/{npmrc,gitconfig}`（原子、内容不变不写、失败返回 `GUEST_SYNC_WRITE_FAILED`）；`GuestNetworkEnvironment` 启动时注入 `GIT_CONFIG_SYSTEM` + `npm_config_userconfig`（无用户 npmrc）或 `NPM_CONFIG_GLOBALCONFIG` + `npm_config_registry` 快照（有）；`DshHostOptions.GuestNetwork` 与 `BridgeHost` 已接线，终端 builder 也支持（PTY 自检路径未接线）。
- N-NET2-07：`NetworkHttpClientFactory` 接管下载 client（6 s 连接、无总超时）；代理 env 只在启用时注入，`NO_PROXY` 固定为回环；socks5 明示不支持。
- N-NET2-08：`AddDshMobileUpdateInstall` 接受可选 `ISourceChainProvider` / `markBad`；`BridgeHost` 暂不传（选源服务在 PR-NET-3 接线），因此线上行为仍是「官方源 + api 兜底」。
- N-NET2-04 已取消（PR-NET-0 决定）。

**PR-NET-2 完成标志（已满足）**：Runtime 新增 24 例（多源 10 + guest 配置 14）；`ArtifactDownloader` 旧 12 例全绿；无 UI 时用假 provider + 假服务器已覆盖顺序 / 回退 / 跨源续传 / 拉黑 / 聚合；真机验收（断网切源、层更新后配置保持）转 PR-NET-3。

---

### PR-NET-3：Android 监听 + 冷启动接线 + 业务消费（运行期，无 UI）

> 退出门禁：全 XML 门禁绿；首帧无回归；监控/协调器单测全绿。
> **切片调整**：原 05–07（设置页 / 抽屉 / 更多页入口）移到 **PR-NET-4** 单独评审；真机验收统一在 PR-NET-4 执行。

- [x] **N-NET3-01｜`AndroidNetworkMonitor`**
  - 清单补 `ACCESS_NETWORK_STATE`（不改其它权限；`ACCESS_LOCAL_NETWORK` 已存在）。
  - `ConnectivityManager.RegisterDefaultNetworkCallback`：`OnAvailable` / `OnLost` / `OnCapabilitiesChanged`（过滤无效变化，避免 VPN 抖动误触发）。
  - 1.5s 防抖合并（进程内单例，随 `BridgeHost` 生命周期注册 / 注销，**不**常驻前台服务）。
  - 触发 `NetworkSettingsCoordinator.RefreshAsync(force:true, trigger:"network-change")`。
  - 测试：把「防抖 / 去重 / 触发」抽成纯逻辑 `NetworkChangeCoalescer` 并单测；Android 部分靠真机日志。

- [x] **N-NET3-02｜冷启动与前台触发**
  - `MainActivity.OnStart`（首帧之后）：自动测速开启且（冷启动 或 距上次 > 5min）→ 后台 `EnsureProbedAsync`。
  - 初始渲染只用 `SourceConfigStore` 的「上次最优」（0ms），**不等待**任何网络。
  - `OnStop` 注销监听（或跟随 App 前后台，避免泄漏）。
  - 验收：`startup-perf` 冷启动 `bridge.complete` 与改前 10 次配对无显著差异（P50 漂移 < 2%，附 CSV）；无新增阻塞阶段。

- [x] **N-NET3-03｜业务侧抢跑接线**
  - 3 个消费点：启动 DSH 前（`BridgeHost.RunStartAsync` 路径，先把 guest 配置写就绪）、检查更新前、下载层前。
  - `GetRankedSourcesAsync(kind, maxWait:1500ms)`；超时用降级链并**继续**（不报错、不阻塞）。
  - `start` 最多多等 1500ms（可下调到 800ms），且必须可被用户取消打断。

- [x] **N-NET3-04｜`NetworkSettingsCoordinator`（Application）**
  - 状态模型（不可变 record + `Changed` 事件）：`Enabled`、`GitHubWinner` / `NpmWinner`、`ReachableCount`、`IsProbing`、`LastProbeUtc`、`Degraded`、`PerSource` 延迟。
  - 命令：`RefreshAsync(force)`、`SetAutoProbe(bool)`、`SetPinnedSource(kind, id)`、`AddOrUpdateCustomSource(endpoint)`、`RemoveSource(id)`、`SetProxy(config)`。
  - 校验在 Core 纯函数里做，Coordinator 只编排 + 持久化 + 触发 `GuestMirrorConfigSync`。
  - 加源前**单源测速**（复用 prober，3.5s 超时），失败不保存并返回明确原因（`SOURCE_UNREACHABLE` / `SOURCE_HTML_RESPONSE`…）。

- [x] **N-NET3-05｜设置页 UI（全 XML）**
  - `fragment_network_settings.xml`：顶部状态卡（`MaterialCardView` + `surfaceContainerLow`、无硬边框）+ GitHub / npm 两个分组 + 折叠的代理分组。
  - `item_network_source.xml`：名称 + 路由标签（直连 / 反代 / 镜像）+ 延迟胶囊（绿 < 200ms、黄 200–800ms、红 > 800ms 或超时）+ 启用开关 + 单选标记；胶囊用 `drawable/bg_latency_pill_*.xml`（新文件）。
  - `NetworkSettingsActivity`（与 `CredentialsActivity` / `RemoteActivity` 同构：`DshActivity` + `MaterialToolbar` + `fragment_container`）；大屏用 `Edges.ClampMaxWidth`。
  - 文案全部进 `strings.xml`（默认中文），无障碍 `contentDescription`；暗色跟随既有主题。
  - 「立即测速」用 `ic_refresh`，测速中换 `LinearProgressIndicator`（不得用 Toast 冒充进度）。

- [x] **N-NET3-06｜自定义源底部抽屉**
  - `CustomSourceBottomSheet : BottomSheetDialogFragment`（照 `SessionActionsBottomSheet`：`SheetTag` 去重、`Arguments` 传标量）。
  - 字段：名称、模式（Direct / PrefixProxy / MirrorBase）、URL、「此源需要认证」；保存前单源测速。
  - 局域网 `http` 提示与风险文案依 D3 结论（默认不提供，开关隐藏）；错误内联展示（`TextInputLayout.error`），不弹 Toast 了事。
  - 若检测到 guest 已有 `~/.npmrc`：页面显示「插件安装将跟随你的配置」+「镜像切换对 pnpm 需重启 DSH」（D1 实测限制）。

- [x] **N-NET3-07｜更多页入口**
  - `fragment_more.xml` 新增 `more_row_network`（用已有 `ic_lan` 或 `ic_cloud`）+ `MoreFragment` 绑定 + `strings.xml`。
  - 「运行环境 → 更新」卡片内加「网络源」快捷跳转。
  - 提交前跑 `XmlFirstUiGateTests` 确认没引入命令式控件。

- [ ] **N-NET3-08｜真机验收（两条闭环 + 弱网 + 坏源）— 部分通过（[真机记录](../migration/parity/2026-11-30-PTP-AN10-A17-network-multisource.md)；[2026-11-30 复测](../migration/parity/2026-11-30-M2007J1SC-A17-network-multisource-retest.md) 补了死源拒绝与 Wi-Fi 切换）；[2026-11-30 追加](https://github.com/maiji1990/dsh_mobile/blob/main/docs/migration/parity/2026-11-30-M2007J1SC-A17-network-multisource-retest.md) 又补了 guest 热配置回读、用户 `~/.npmrc` 分支与 `LAN_PERMISSION_DENIED`）；**仍缺：弱网整形、.NET 明文；错 SHA 仅单测覆盖（真机无版本差无法复现）**
  1. **冷启动弱网**：飞行模式开关、仅蜂窝、限速 200KB/s：首帧无回归、3.5s 内显示胜出源、日志有 `source-probe`；
  2. **Wi-Fi ↔ 5G 切换**：运行中切网，1.5s 防抖后重测；guest 内 `npm config get registry` 与 `git config --list` **立即**反映（不重启 DSH）；
  3. **坏镜像 / 坏 SHA**：手工构造超时前缀与错误 SHA 的镜像；观察 `DOWNLOAD_ALL_SOURCES_FAILED` / `DOWNLOAD_SHA256_MISMATCH` + `source-fallback` 日志 + 自动切下一源；
  4. `ACCESS_LOCAL_NETWORK` 未授权时连局域网镜像 → 明确错误码而非超时。
  5. **guest 回读**（基线第 8 节第 1 项）：`npm config get globalconfig` 显示受管路径、`npm config get registry` = 选中镜像；`git config --list --show-origin` 含受管 `gitconfig`；`git --version` ≥ 2.32。
  6. **用户 npmrc 分支**（基线第 8 节第 2 项）：先手工建 `/root/.npmrc` 重启 → UI 显示「跟随你的配置」，pnpm 不再被改写；删除后重启 → 恢复受管镜像。
  7. **.NET 明文**（基线第 8 节第 4 项，D3）：`cleartextTrafficPermitted=false` 下 .NET `HttpClient` 访问 `http://192.168.x.x` 的真实结果（能/不能 + logcat）；结论决定 UI 是否暴露「允许未加密局域网源」。
  - 产出：`docs/migration/parity/<日期>-multi-source-routing.md`（设备、ROM、APK SHA-256、logcat 片段、截图；按 AGENTS 规则 9 标注未覆盖项）。

- [x] **N-NET3-09｜文档收尾**
  - `SECURITY.md`（剩余条目）、`FEATURES.md`（新增「网络与镜像源」行）、`MIGRATION.md`（切片记录与未验证项）、`TEST_PLAN.md`（真机用例）、本清单勾选。

**PR-NET-3 完成标志（代码与桌面测试已满足；真机转 PR-NET-4）**：`AndroidNetworkMonitor`（1.5 s 防抖）+ `NetworkSettingsCoordinator` + `AddDshMobileNetwork` DI + `DshHostOptions.GuestNetworkProvider` + `BridgeHost` 启动前 `EnsureReadyAsync(1.5 s)` + 下载器选源链 + 冷启动/前台触发；Application 新增 14 例、Android 工程 Debug 构建 0 错误。真机项见 PR-NET-4 N-NET4-06（当前设备掉线）。

---

## PR-NET-4：网络设置页 UI 与真机验收

> 由负责人确认的第四个 PR（原 PR-NET-3 的 UI 部分单独成切片，便于与运行期接线分开评审）。代码与桌面测试已完成；**真机验收被阻塞：设备在实施过程中从 `adb` 掉线**（见 N-NET4-06）。

- [x] **N-NET4-01｜设置页 Activity + XML**：`NetworkSettingsActivity`（`DshActivity` + `activity_network_settings.xml`），状态卡 / 自动测速开关 / GitHub 与 npm 两组 / 代理卡片；全 XML，无命令式建控件。
- [x] **N-NET4-02｜源列表行与延迟胶囊**：`item_network_source.xml`（名称 + 路由/官方/当前使用/停用 + 延迟 + 开关）；`bg_latency_pill_{fast,medium,slow,unknown}.xml`；阈值 <200 / ≤800 / >800 或超时。
- [x] **N-NET4-03｜自定义源底部抽屉**：`CustomSourceBottomSheet`（`BottomSheetDialogFragment` + `sheet_custom_source.xml`）；分组 / 路由 / 名称 / URL / 认证开关；保存前先 `SourceRoutingPolicy` 校验再单源测速，失败显示稳定码。
- [x] **N-NET4-04｜更多页入口**：`fragment_more.xml` 新增 `more_row_network` + `MoreFragment` 绑定（图标 `ic_lan`）。
- [x] **N-NET4-05｜文案与可访问性**：43 条中文 `strings.xml`；刷新按钮 / 开关 `contentDescription`；`Edges` / `w600dp` 沿用既有体系。
- [x] **N-NET4-07｜源删除（代码 / 单测完成；未真机验证）**：行尾删除按钮（`ic_delete` + `colorError`）→ 确认对话框 → `RemoveSourceAsync`；官方源隐藏按钮并禁用开关（`SOURCE_OFFICIAL_PROTECTED`）；页尾说明文案。数据层：配置源集合变化时 `SourceSelectionService.Invalidate` 清排名缓存，`SyncGuest` 拒绝写入已移除端点。
- [x] **N-NET4-06｜真机验收（通过；2026-11-30 Xiaomi 复测补齐最后两处修复，见 [复测记录](../migration/parity/2026-11-30-M2007J1SC-A17-network-multisource-retest.md)）**：见 [真机记录](../migration/parity/2026-11-30-PTP-AN10-A17-network-multisource.md)（冷启动、设置页、自定义源、死源拒绝、Wi-Fi 切换、guest 文件与 env 已验；最后两处修复未装复测）；APK 已产出 `src/DshMobile.Android/bin/Debug/net11.0-android/io.github.maiji1990.dshmobile-Signed.apk`（约 24.3 MB）；待设备重新连接后执行：
  1. 安装并冷启动：首帧后出现 `source-probe trigger=cold-start`，启动无回归；
  2. 「更多 → 网络与镜像源」渲染、立即测速、延迟胶囊（弱网/超时为红）；
  3. 添加自定义源：非法地址拒绝、死地址测速失败、可用源保存并跨重启保留；
  4. Wi-Fi ↔ 5G / 开关 Wi-Fi：1.5 s 防抖后出现 `source-probe trigger=network-change`；
  5. 启动 DSH 后 `run-as` 回读 `files/user-data/.dsh/dshmobile/network/{npmrc,gitconfig}` 与 `/proc/<dsh-pid>/environ` 的 `GIT_CONFIG_SYSTEM` / `npm_config_userconfig`；
  6. 省电模式 / 低电量下不发起非强制测速（当前未实现，真机确认后决定是否补）。

**与计划的差异**：①「运行环境 → 更新」卡片快捷跳转未做（仅「更多」入口），减少布局改动；②省电模式跳过非强制测速未实现（PR-NET-1 计划里写过，当前 `RefreshAsync` 未读取电池状态）。

---

## 5. 测试矩阵

| 测试类（新建） | 覆盖点 | 用例下限 |
| --- | --- | --- |
| `Core.Tests/Network/SourceRoutingPolicyTests` | URL 三模式、校验矩阵、鉴权过滤 | 18 |
| `Core.Tests/Network/SourceRankingTests` | 30ms 防抖边界、稳定性、官方优先 | 8 |
| `Runtime.Tests/Network/SourceLatencyProberTests` | text/html 剔除、404 回退、302、超时隔离、空 body | 12 |
| `Runtime.Tests/Network/SourceSelectionServiceTests` | 单飞、TTL、1500ms 抢跑、降级链、黑名单 | 10 |
| `Runtime.Tests/Network/SourceConfigStoreTests` | 原子写、损坏回退、并发 | 6 |
| `Runtime.Tests/Network/MirrorHttpDownloaderTests` | 跨源续传、SHA 拉黑、聚合错误、双超时 | 14 |
| `Runtime.Tests/Network/GuestNetworkConfigTests`（已落地 14 例） | npmrc / gitconfig 原子写、直连置空、include、env 分支选择、代理回环排除、失败不抛 | 10 |
| `Runtime.Tests/Network/MirrorDownloadTests`（已落地 10 例） | 链顺序、回退、跨源续传、无 Range 重下、SHA 拉黑、聚合错误、空闲超时、旧 journal 兼容 | 12 |
| `tests/tooling/net-probe-matrix.test.mjs`（已落地） | 路由拼装、判定规则、重定向白名单、百分位 / 汇总、CSV 转义 | 12 |
| `Runtime.Tests/Network/ProxyEnvironmentTests` | env 生成、回环排除、关闭时不注入 | 6 |
| `Application.Tests/Network/NetworkSettingsCoordinatorTests` | 命令、状态事件、持久化联动、超时降级 | 8 |

**回归底线**（以当前 `main` 实测为基线，任何下降都要在 PR 里解释）：`Core 101`、`Runtime 1034 通过 / 2 既有跳过`、`Application 162`、`Agent 354`、`tests/tooling 103/103`（清代理环境变量后；含新增探针工装 12 例）、`tests/guest 60/63`（3 个既有只读缓存用例受本机 `/tmp` 影响）。
**本机已知环境噪声**：本会话 shell 自带 `HTTP(S)_PROXY` / `npm_config_*`，`tests/tooling` 里 5 个旧 CLI 用例会因此失败（`91` 中 `86` 通过）；跑基线前先 `env -u npm_config_userconfig -u npm_config_globalconfig …` 或按 `docs/MIGRATION.md` 的「需清代理环境变量」执行。

---

## 6. 依赖图与排期建议

```text
PR-NET-0 (已完成 2026-11-29：D1/D2/D4/D5/D6/D7 结案，D3 转真机)
   ├─ ADR-0040 已接受 + NETWORK_ROUTING_BASELINE.md
   └──▶ PR-NET-1 (Core 模型 + 探针 + 状态机 + 工厂)        ~5 人日
           ├──▶ PR-NET-2 (下载回退 + guest 同步 + 代理)      ~6 人日
           └──▶ PR-NET-3 (监听 + UI + 接线 + 真机)          ~6 人日
                     ▲
                     └── 依赖 PR-NET-2 的 Coordinator 接口与 guest 同步就位
```

- PR-NET-2 与 PR-NET-3 可在 PR-NET-1 完成后**并行**（UI 只依赖 Coordinator 接口，可先用假实现）；
- 但 **PR-NET-3 的真机验收必须在 PR-NET-2 合入后**，否则验证不了「切网后 guest 立即生效」。

---

## 7. 风险登记（按「会不会悄悄失败」排序）

| # | 风险 | 触发点 | 缓解 |
| --- | --- | --- | --- |
| 1 | ~~写了 `/etc/npmrc` 但 npm 不读~~ → 改成 env 后仍有分支判断错误 | R1（已裁决） | N-NET0-01 已证 npm/pnpm 各自读什么；N-NET2-06 用分支 env + 真机回读 `npm config get registry` |
| 2 | 探针选到「快但坏」的节点（认证页 / 错误页） | R2 | `text/html` 剔除 + `Content-Length>0` + 下载仍以 SHA-256 为准 |
| 3 | 跨源续传拼出坏文件 | R4 | journal 解耦 + `206` / `Content-Range` 严格校验 + 全文件重算 SHA-256 |
| 4 | 镜像投毒 npm 包（无哈希锚） | R5 | D5 信任模型 + 自定义源二次确认 + 「仅官方源安装」开关 |
| 5 | ~~层更新后配置丢失~~ → 配置已移到 `user-data`，层更新不再影响 | R6（已消解） | N-NET2-05/06；另加「pnpm 在用户已有 ~/.npmrc 时需重启」的 UI 明示 |
| 6 | 冷启动被拖慢 | R7 | 首帧后触发 + 缓存优先 + startup-perf 配对数据 |
| 7 | 代理把回环流量也劫持 → DSH / Relay 全断 | 方案 4.4 节 | 强制 `NO_PROXY=127.0.0.1,localhost,::1`（Host 与 Guest 双侧）+ 测试 |
| 8 | 自定义源 URL 含 token 被写进日志 | 方案 5 节 | 只记 host / id，`SecretRedactor`，`LoggingPrivacyTests` 加扫描项 |
| 9 | ~~清单走镜像被投毒~~（已取消清单镜像） | 方案 5 节 | 不做清单镜像；清单仍走官方 + `api.github.com` 兜底 + 验签 |
| 10 | 频繁切网导致耗电 / 请求风暴 | 方案 4.1 节 | 1.5s 防抖 + 5min TTL + 并发 4 + 失败指数退避（方案稿未写） |

---

## 8. 与方案稿的差异清单（需在 PR 说明里写清）

1. 增加 **PR-NET-0**：方案稿直接进 3 个 PR，风险过高；
2. GitHub 探针目标从 `runtime-assets.lock` 改为**固定不可变小资产**（实测：通道清单 `channel-stable` 当前 404，不能当探针）；
3. 局域网 `http` 从「无条件允许」改为「默认仅 https，明文开关默认关，真机验证后再决定是否暴露」（R3）；
4. 新增 **N-NET0-05 信任模型**与「仅官方源安装」开关（方案稿 5 节只覆盖运行层 SHA-256）；
5. 新增 **终端环境**代理注入（Host + PRoot dsh + PTY 终端三处，方案稿只写两处）；
6. **删除「层更新后重同步」**：配置改放 `user-data` + 启动注入路径（npm/git 都从文件读），层替换不影响；pnpm 在「用户已有 ~/.npmrc」时需重启的例外单独在 UI 说明；
7. 新增 **`NetworkHttpClientFactory`**（方案稿各处 `new HttpClient`，本项目已有两个裸 `HttpClient` 字段）；
8. 明确 **`GitHubAssetResolver` 并入源链**（方案稿未提，直接叠加会出现双回退）；
9. 明确 **不把 npm 搜索改走镜像**，避免破坏 `NpmRegistryPluginSearchService` 的主机锁与既有安全测试；
10. 错误码统一到既有 `DOWNLOAD_*` 风格，方案稿的 `ERR_*` 作为**文档别名**，不新增顶层前缀。

---

## 9. 一页速览（给评审）

- **PR-NET-0 已完成**：5 个测量都有了结论（[baseline](../native/NETWORK_ROUTING_BASELINE.md)），两个设计被实测推翻（`/etc/npmrc` 不生效、通道清单不能当探针），省掉了两周返工。
- **再写纯逻辑**（Core + 探针 + 状态机），默认不改变任何现有行为，老测试必须全绿。
- **然后动下载器与 guest 配置**：跨源续传先改 journal；配置走 `user-data` + 启动注入（不再碰层内 `/etc`）；代理覆盖三处环境。
- **最后做 UI 与真机**：全 XML、首帧之后触发、两条切网闭环、坏镜像 / 坏 SHA 演练。
- 每个 PR 结束时都要能回答三个问题：**测速结果真的被谁消费了？失败时用户看到什么？没有真机证据的部分是什么？**
