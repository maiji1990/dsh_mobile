# ADR-0040：多源路由、启动测速择优与代理边界

- **状态**：**已接受**（2026-11-29，PR-NET-0 桌面实测回填；D3 明文局域网与 pnpm 的「用户已有 ~/.npmrc」分支仍需真机复核，见「未决」）
- **关联**：[ADR-0022](0022-signed-release-manifest-readonly-discovery.md)（签名发布清单与只读发现）、[ADR-0024](0024-online-dsh-layer-update-transaction.md)（DSH 层在线更新事务）、[ADR-0029](0029-online-runtime-update-and-auto-channel-push.md)（在线运行层更新与自动通道）、[ADR-0030](0030-proot-startup-fastpath.md)（PRoot 启动快路径）、[ADR-0031](0031-p2-perceived-startup.md)（感知启动）、[ADR-0032](0032-android-17-local-network-permission.md)（Android 17 本地网权限）、[ADR-0007](0007-source-ownership-csharp-first.md)（C#-first）、[ADR-0018](0018-remove-dshbox.md)（无 AAR / 无 Java 业务层）、[ADR-0021](0021-product-ui-material3.md)（Material 3 全 XML）
- **输入**：本次「多源加速与启动自动测速择优」方案稿；任务拆分见 [多源加速与启动自动测速任务清单](../plan/DSH_Mobile_多源加速与启动自动测速任务清单.md)
- **代码基线**：2026-11-29 工作副本（`ArtifactDownloader` / `ArtifactStore` / `GitHubAssetResolver` / `HttpReleaseSource` / `NpmRegistryPluginSearchService` / `ProotCommandBuilder` / `TerminalCommandBuilder` / `BridgeHost` / `MainActivity`）

---

## 背景

App 的网络依赖横跨 Host（.NET）与 Guest（PRoot 内的 DSH / npm / git），当前是**四条互不相干的链路**：

1. **签名清单**：`HttpReleaseSource` 只会打 `ReleaseEndpoints.ManifestUrl(channel)`（github.com → 302 → objects.githubusercontent.com），30 s 总超时，无任何替代路径；
2. **制品下载**：`ArtifactDownloader` 单 URL 下载 + `GitHubAssetResolver` 的 api.github.com 兜底（ADR-0022 修订），续传 journal 与 URL 绑定；
3. **npm（Host）**：插件搜索 / 详情 / 版本检查由 `NpmRegistryPluginSearchService` 固定 `registry.npmjs.org`，且三处 `IsTrustedRegistryUri` 二次校验主机；
4. **npm / git（Guest）**：完全交给 guest 内的 npm 配置与 git 配置解析，App 当前**没有写过任何 /etc 文件**（/etc/npmrc、gitconfig、insteadOf、HTTP_PROXY 在 src/ 零命中）。

跨境弱网下这四条链路会同时坏：github.com 的发布下载边缘超时（真机复现见 ADR-0022 修订），registry.npmjs.org 握手失败，guest 内 `pnpm add` 直接卡死，`git clone` 无限重试。用户能做的只有「开关代理 / 换时间再试」。

同时，项目已有的硬约束决定了方案形状：

- **SHA-256 是唯一信任锚**（`ArtifactStore.Matches`、`runtime-assets.lock`），签名清单是来源真实性的第一道门（ADR-0022）；
- **不伪造成功**（AGENTS 规则 5）：失败必须是稳定错误码，不能「看起来加速了」；
- **冷启动不可被网络拖慢**（ADR-0030 / 0031，`startup-perf` 已有 P50/P95 基线）；
- **不重写 DSH 内核**（AGENTS 规则 1）：guest 内只能通过配置 / 环境变量影响 DSH 与 npm 的行为；
- **Android 平台层有明文与本地网限制**（`network_security_config.xml`、ADR-0032），不是 App 一句话能绕过的；
- **UI 全 XML、Material 3**（ADR-0021，`XmlFirstUiGateTests`）。

本 ADR 决定「多源怎么选、怎么用、失败怎么说、以及在哪些地方**明确不做**」。

---

## 决策

### 1. 分层与所有权：网络策略是纯逻辑，I/O 在 Runtime，编排在 Application

| 层 | 职责 | 明确不做 |
| --- | --- | --- |
| `DshMobile.Core.Network` | `SourceEndpoint` / `ProbeResult` / `RankedSourceSet` 模型；URL 组装、自定义源校验、鉴权过滤、排序与 30 ms 防抖 | 不持有 `HttpClient`、不做 I/O、不知晓 Android |
| `DshMobile.Runtime.Network` | 探针、择优状态机、配置持久化、多源下载、guest 配置同步、`SocketsHttpHandler` 工厂 | 不读 SharedPreferences、不弹 UI |
| `DshMobile.Application` | `NetworkSettingsCoordinator`：持久化联动、把秩表推给下载器与 guest 同步、向 UI 暴露状态与命令 | 不绕过 Runtime 直接发请求 |
| `DshMobile.Android` | `ConnectivityManager` 监听、XML 设置页、冷启动 / 前台触发 | 不含路由与重试逻辑 |

不新增进程、不新增前台服务、不新增权限（除 `ACCESS_NETWORK_STATE`，见决策 12）。

### 2. 三种路由模式，官方 URL 是唯一的「规范身份」

`SourceRouteMode` 只有三种：

- `Direct`：规范 URL 原样请求；
- `PrefixProxy`：`{base.TrimEnd('/')}/{canonicalAbsoluteUri}`（对齐公益反代的 proxy/https://github.com/... 形态）；
- `MirrorBase`：`{base.TrimEnd('/')}/{canonicalHost}/{canonicalPath}`（自建存储 / CDN）。

规则：

1. **规范 URL 由代码生成**，只来自 `ReleaseEndpoints`、npm 包名（已过 `PluginPackageValidator`）、固定仓库路径；插件、Agent、清单都**不能**提供任意地址（沿用 ADR-0022 决策 6 的边界）。
2. 无法表示的组合直接**拒绝**（例如 `MirrorBase` 无法表达 objects.githubusercontent.com 的跳转目标），**不静默降级成直连**——降级会让用户以为在用镜像。
3. 只接受 `https`；`http` 仅当主机是 RFC1918 **字面 IP** 且 D3 实测可行（见「未决」）。
4. 源 id 是持久化主键：内置固定（gh-official / npm-official / npm-npmmirror / npm-tencent / npm-huawei），自定义为 `custom-<32 hex>`，**永不复用**已删除的 id。
5. **鉴权强制直连**：任何带 `Authorization` / `Cookie` / PAT / 私有 registry 凭据的请求，`SourceRoutingPolicy` 只允许 `Direct`（用户个人代理属环境层，不参与源链）。这条是代码层拦截，不是 UI 警告。

### 3. 探针：真实 HTTP 应用层 TTFB，且必须能识别「假快」

- 独立 `SocketsHttpHandler`：`ConnectTimeout` 3 s（GitHub 3.5 s 由 per-attempt `CancellationTokenSource` 控制）、**不复用连接**（每源独立 handler 或 `PooledConnectionLifetime = Zero`）、`AllowAutoRedirect = false` + 手动追踪 ≤ 1 跳、`UseCookies = false`、`Proxy` 取配置（经代理测「用户真实看到的延迟」）。
- 计时口径：`SendAsync(..., HttpCompletionOption.ResponseHeadersRead)` 前后 `Stopwatch`，读完响应头立即 `Dispose`，**不读 body**。
- **npm**：`GET {registry}/-/ping`；404 / 405 / 501 回退 `HEAD {registry}/@deepseek-ai/dsh`。
- **GitHub**：`HEAD` **固定小资产**（不可变 Release 里的 107 B `SHA256SUMS`），跟随至多 1 跳 302；405 / 501 / 连接失败回退 `GET` + `Range: bytes=0-0`。**不使用通道清单做探针**（`channel-stable` 可能尚未发布，404 会把「未发布」误判成「网络不可达」）——2026-11-29 实测修订。
- **有效判定**（防假快，缺一不可）：状态码 `200`（GitHub 允许 1 次 302 且跳转后仍为 https）→ `Content-Type` 不得是 `text/html` / `application/xhtml+xml` → 若存在 `Content-Length` 必须 `> 0`。
- **绝不携带** `Authorization` / `Cookie` / 自定义 token 头；`User-Agent` 固定为 `DshMobile/1.0`（与既有服务一致）。
- 单源超时 / 失败**完全隔离**：一个源超时不影响其它源；`OperationCanceledException` 只在**外部取消**时向上抛。
- 稳定错误码：`PROBE_TIMEOUT` / `PROBE_HTTP_<n>` / `PROBE_HTML_RESPONSE` / `PROBE_EMPTY_BODY` / `PROBE_TLS_FAILED` / `PROBE_REDIRECT_INSECURE` / `PROBE_CANCELLED`。

### 4. 排序、防抖与「完整回退链」

排序键：`IsReachable` 降序 → `LatencyMs` 升序 → `IsOfficial` 降序。

**30 ms 官方优先防抖**：官方可达且 `official.LatencyMs <= best.LatencyMs + 30` 时把官方置顶；否则按延迟。边界必须有用例（`= 30` 提官方、`= 31` 不提）。

**保留完整列表**：`RankedSourceSet.Ranked` 永远是**全部启用源**的有序列表，`Best` 只是第一个可达项。下载器消费的是整条链，不是第一名。

**触发与节流**：

| 触发 | 规则 |
| --- | --- |
| 冷启动 | 开关开启时必测一次；在**首帧之后**的后台任务里，不阻塞 `onCreate` |
| 回前台 | 距上次 ≥ 5 min（TTL）才重测 |
| 系统网络变更 | `NetworkCallback` 默认网络变化 → **1.5 s 防抖合并** → 强制重测 |
| 手动 | 设置页「立即测速」，忽略 TTL |
| 省电约束 | 省电模式 / 低电量（≤15% 且未充电）时**跳过非强制测速**，沿用缓存（与 ADR-0031 预热策略一致），并在设置页显示「已按省电限制暂缓」 |

**在途抢跑**：`GetRankedSourcesAsync(kind, maxWait: 1500 ms)` —— 有本次结果立即返回；测速在途则等**首个成功源**就返回（其余源后台补齐并触发 `Changed`），最晚 1500 ms；超时返回「上次缓存最优 + 其余启用源」的降级链并标记 `IsDegraded`。**已在下载中的请求不会被中途改道**，新链路只影响下一次取链。

**会话内黑名单**：`MarkBad(endpointId, reason)` 后本进程不再选用（SHA-256 不匹配、连续超时），只记日志，不写配置（重启即恢复候选）。

### 5. 下载：跨源回退 + 跨源续传 + 仍然只有一个信任锚

- **顺序**：自动测速开启 → 秩表顺序；关闭 → 用户固定源优先，其余启用源按秩表垫后。**官方永远在链里**（哪怕排最后）。
- **双超时分离**：`ConnectTimeout = 6 s`（击穿黑洞路由）+ 读流**空闲**超时 25 s（每读到数据即重置 watchdog，**不是**总超时）。
- **跨源续传**：`DownloadJournal` 的身份从 `Url` 解耦为 `{sha256, size, canonicalUrl, validatorKind, validator}`；恢复条件只看 `sha256 + size`；`If-Range` 只在 validator 来自**当前源**时发送；换源前 `HEAD` 校验 `Accept-Ranges: bytes` 与总长，不符则从 0 重下（`SetLength(0)`，保留 .part 与 journal）。
- **只有全文件 SHA-256 能宣布成功**：任何源命中后都对**磁盘上的整个文件**重算摘要（既有 `ArtifactStore.Matches`），不信任续传前缀。
- **SHA 不匹配 = 该源本次会话拉黑**：删 .part、`MarkBad`、切下一源、记 `sha256_mismatch` 明细；**不**把它当作「传输失败」重试。
- **api.github.com 兜底降级为链中一项**：顺序固定为「镜像 / 直连候选 → 官方 github.com → api.github.com」，只对**全新下载**生效（续传不换 URL，沿用 ADR-0022 修订的理由）。
- **清单镜像默认关闭**：允许把 manifest + .sig 走镜像，但必须 `ReleaseManifestVerifier` 验签通过才算数；验签失败记 `SOURCE_MANIFEST_UNTRUSTED` 并回退官方，**不得**把「镜像给的清单」当可信输入。
- **失败聚合**：全链失败返回 `DOWNLOAD_ALL_SOURCES_FAILED`，`Message` 携带逐源诊断（`[mirrorA: TIMEOUT, official: HTTP_502]`），UI 原样展示；不新增 ERR_* 顶层前缀，沿用既有 `DOWNLOAD_*` 家族（`DOWNLOAD_SHA256_MISMATCH` 语义不变）。

### 6. Guest 热生效：写配置文件，不写启动参数

**为什么不用环境变量注入 registry**：npm / pnpm 的环境变量优先级高于用户 `~/.npmrc`，一旦写死就盖住用户自己的配置，违背「不破坏用户配置」；而配置文件可以被用户更高优先级的配置覆盖，语义正确。

- **npm / pnpm**：写 `registry=<base>/` 到 **host 侧 `user-data` 下的受管文件**（`/root/projects/.dsh/dshmobile/network/npmrc`），由 PRoot 启动环境注入**路径**（不是值）：无 `<rootfs>/root/.npmrc` 时注入 `npm_config_userconfig=<file>`（npm 与 pnpm 都热生效），存在时注入 `NPM_CONFIG_GLOBALCONFIG=<file>`（npm 热、用户配置优先；pnpm 用启动时快照的 `npm_config_registry`，需重启，UI 明示）。文件头固定 `# Managed by DSH Mobile (do not edit; user overrides belong in ~/.npmrc)`。**不写 `/etc/npmrc`、不写层内文件**——2026-11-29 实测：npm 只读 `$PREFIX/etc/npmrc`，pnpm 11.1.2 连它也不读。
- **git**：写同一目录下的 `gitconfig`，由 PRoot 启动环境注入 `GIT_CONFIG_SYSTEM=<file>`（实测：include 可保留原系统配置、`~/.gitconfig` 仍更高优先级、空文件等价直连、缺失的 include 被容忍）。直连时**把文件置空**而不是删除。**不改 `<rootfs>/etc/gitconfig`。**
- **原子与幂等**：一律 .tmp → `File.Move(overwrite: true)`，`0644`，内容不变不写（复用 `GuestAssetProvisioner.WriteIfDifferent`）。写失败返回 `GUEST_SYNC_WRITE_FAILED`，**只记日志、不阻断启动**（用户至少还能直连）。
- **重同步**：层安装成功后、DSH 启动前、终端启动前、测速更新后（1.5 s 防抖）各一次，全部同步毫秒级（3 个小文件），不发网络请求。
- **写入位置登记为受管文件**：/etc/npmrc、/etc/dsh-mobile-mirrors.gitconfig、/etc/gitconfig 的 include 片段。若将来引入层内容校验，这三个路径必须列为已知例外（与 `.dshmobile` 哨兵同级），并在 `SECURITY.md` 写明。

### 7. 代理：一处工厂，三处环境，回环永不进代理

- **Host**：`NetworkHttpClientFactory` 统一产出 `Probe` / `Download` / `Small` 三种 handler，代理只在这里配一次；替换 `BridgeHost` 现有的两个裸 `HttpClient` 字段。
- **Guest**：`ProotCommandBuilder.Environment("dsh")` 与 `TerminalCommandBuilder.Environment()` **两处**都注入 `HTTP_PROXY` / `HTTPS_PROXY` / `NO_PROXY` / `no_proxy`。终端那处容易被漏（当前是 17 行硬编码列表）。
- **回环保护不可配置**：`NO_PROXY` 永远包含 `127.0.0.1,localhost,::1`；Host 侧用 `WebProxy.BypassList` 等价实现。否则 DSH 本地 WebUI、launch token 交换、Relay 控制通道会被代理劫持——这是「开了代理整个 App 坏掉」的经典成因。
- **socks5 不假装支持**：.NET 的 `WebProxy` 只支持 HTTP/HTTPS 代理。要么明确返回 `NET_PROXY_UNSUPPORTED`，要么引入受控实现；在没有真机证据前**不宣称支持**。
- **探测也走代理**：否则测出的是「不走代理的假最优」。
- 代理地址校验：`http://host:port` / `socks5://host:port`，禁止 userinfo 进日志，UI 不回显完整 URL 中的凭据部分。

### 8. 信任模型：镜像只加速「传输」，不改变「信任锚」

| 对象 | 锚 | 镜像能做 / 不能做 |
| --- | --- | --- |
| 运行层 / DSH 层 / 清单 | 锁定 SHA-256 + Ed25519 签名（ADR-0022） | 可以加速传输；不能改变字节或签名 |
| npm 包 | **只有镜像自己的 dist.integrity** | 可以加速；**能**投毒（元数据自洽），因此见下 |
| git 仓库 | 对象哈希 + ref | 可加速公共仓库；**ref 可被重定向**，私有 / 带凭据一律直连 |

据此：

1. 内置 npm 预设只放**厂商镜像**（官方 / npmmirror / 腾讯云 / 华为云），且每个都必须有 D2 实测记录；
2. 自定义源必须二次确认，文案明示「该源可以看到并替换你安装的包」；
3. 提供「插件安装仅用官方源」开关（默认关），关闭后失败时如实报错，不静默改源；
4. **不把插件搜索 / 详情 / 版本检查改走镜像**：`NpmRegistryPluginSearchService` 的主机锁与既有安全测试保持有效（除非将来单独决策并走同一策略层）；
5. 日志只记 host + 源 id + 错误码：自定义前缀可能把 token 放在 path 里，完整 URL 一律不入日志、不入 UI。

### 9. 冷启动与可观测：测速是「后台附属品」，不是启动阶段

- 冷启动只用 `SourceConfigStore` 里的「上次最优」做 0 ms 兜底；测速在首帧之后的后台任务，**不新增 startup-perf 关键路径阶段**。
- 日志（Logcat + `IDiagnosticsLog`，400 行环形缓冲）：
  - `source-probe trigger=cold-start kind=npm winner=npmmirror rtt_ms=48 reachable=4/4`
  - `source-probe-failed trigger=network-change kind=github source=proxy-a code=PROBE_TIMEOUT`
  - `source-fallback asset=runtime.zip from=proxy-a reason=TIMEOUT to=official`
  - `source-sync npm=registry.npmmirror.com git=direct files=3 ms=4`
- 如确要进 startup-perf，阶段 id 用 `net.first_probe`，details 只用 `code` / `probes` 这类白名单键（`StartupTrace.IsDetailText` 会把自由文本脱敏成 `[redacted]`，等于假埋点）。

### 10. 配置模型与持久化

`files/dshmobile-runtime/network-sources.json`（`RuntimeLayout.HostStateDir`），schema 1：

```json
{
  "schema": 1,
  "autoProbe": true,
  "pinned": { "npm": null, "github": null },
  "npm": [
    { "id": "npm-official", "kind": "Npm", "mode": "Direct", "baseUrl": "https://registry.npmjs.org/", "official": true, "enabled": true }
  ],
  "github": [
    { "id": "gh-official", "kind": "GitHub", "mode": "Direct", "baseUrl": "https://github.com/", "official": true, "enabled": true }
  ],
  "proxy": { "enabled": false, "url": null },
  "lastProbeUtc": "2026-11-29T12:00:00Z",
  "ranked": { "npm": [ { "id": "npm-npmmirror", "latencyMs": 48 } ], "github": [] }
}
```

- 未知字段忽略、未知 schema 回退默认并把原文件备份为 `.corrupt`；`ranked` 只是缓存，可随时丢弃。
- 写入原子（.tmp + rename）；只保存用户可编辑字段；不保存任何凭据。

### 11. UI 契约

- 入口：「更多 → 网络与镜像源」；「运行环境 → 更新」卡片内提供快捷跳转。
- 顶部状态卡：自动测速开关（默认开）+ GitHub / npm 各一行「当前源 · 延迟胶囊」+「立即测速」图标按钮（测速中换 `LinearProgressIndicator`）。
- 延迟胶囊：`< 200 ms` 绿、`200–800 ms` 黄、`> 800 ms` 或超时红；**超时必须显示为红**，不能用灰色糊过去。
- 分组：GitHub 源 / npm 源 / 高级（代理，默认折叠）；「添加自定义源」唤起 `BottomSheetDialogFragment`，保存前先单源测速。
- 源管理：非官方源（内置厂商镜像与自定义源）可删除——行尾删除按钮 + 确认对话框 → `NetworkSettingsCoordinator.RemoveSourceAsync`；**官方源是回退基线，不可删除也不可停用**（`SOURCE_OFFICIAL_PROTECTED`；删除按钮隐藏、开关禁用）。删除会清空该类型的排名缓存（`SourceSelectionService.Invalidate`）并立即按剩余源重写 guest 受管文件，已删除源不会在 5 min TTL 内继续被选中；随后只对受影响的类型后台重测一次（`source-config`），「当前源」显示随即恢复。
- 全 XML（`XmlFirstUiGateTests` 门禁）、文案进 `strings.xml`（默认中文）、暗色与 `w600dp` 限宽沿用既有体系。

### 12. 权限

只新增 `android.permission.ACCESS_NETWORK_STATE`（`NetworkCallback` 的硬前提）。局域网镜像 / 代理复用既有 `LocalNetworkAccess.EnsureAsync` 与 `ACCESS_LOCAL_NETWORK` 流程（ADR-0032），不新增权限、不代用户授权。

---

## 被否决的方案

| 方案 | 否决原因 |
| --- | --- |
| 启动时同步串行测速 | 直接进冷启动关键路径，违反 ADR-0030 / 0031 与 startup-perf 基线 |
| 只保留第一名源 | 断流即失败；本方案要求的是完整回退链 |
| 用 ICMP / 裸 TCP 测延迟 | 非 Root 不可用，且测不到 TLS / 应用层「认证页」这类假快 |
| 只校验 HTTP 200 | 运营商劫持页、校园网认证页、反代错误页都是 200 text/html |
| 在 PRoot 启动参数里写死 npm_config_registry | 优先级高于用户 ~/.npmrc，破坏用户配置且需重启 |
| 所有请求无差别走公共反代 | 凭据泄漏 + 包投毒风险；违反 SECURITY.md 的鉴权直连要求 |
| PAC / 全局透明代理 | 移动端不可控、难排查；且回环流量一旦被拦截整个 App 失效 |
| 把插件搜索也改走镜像 | 会打破 NpmRegistryPluginSearchService 的主机锁与既有安全测试，收益低 |
| 自动测速写进 startup-perf 关键阶段 | 指标污染，且 details 字段白名单会把它变成假数据 |

---

## 修订（2026-11-29，PR-NET-0 实测回填）

证据与命令见 [NETWORK_ROUTING_BASELINE.md](../native/NETWORK_ROUTING_BASELINE.md)；工装 `tooling/net-probe-matrix.mjs`（12 个单测，含 URL 脱敏 / 路由拼装 / 判定 / 百分位）。范围：开发机 10 样本/目标，**不是真机**。

- **决策 3 的探针目标被实测改写**：`channel-stable` 的 release 当前根本不存在（HEAD 404），用它做探针会把「还没发布」判成「网络不可达」。改为固定不可变小资产（107 B `SHA256SUMS`）；直连首跳是 `302 + text/html + length 0`，必须跟随 1 跳后用**最终响应**判定；302 主机实测为 `release-assets.githubusercontent.com`（不是 objects…）。
- **决策 2 / 未决 D7**：4 个公益前缀里 2 个可用（gh-proxy.com p50 1018 ms、ghfast.top 1463 ms）、1 个 10/10 超时（ghproxy.net）、1 个直接失败（ghproxy.cc）；直连 p50 2341 ms。**内置启用清单为 0**；UI 只提供「实验性常用前缀」由用户显式添加，失败即禁用。
- **决策 6 的写入位置被实测推翻**：npm 的 globalconfig 是 `$PREFIX/etc/npmrc`（guest 即 `/usr/local/etc/npmrc`），pnpm 11.1.2 **连它也不读**，且忽略 `NPM_CONFIG_GLOBALCONFIG`。改为 host 写 `user-data/.dsh/dshmobile/network/{npmrc,gitconfig}` + PRoot 启动注入路径：无 `~/.npmrc` 时用 `npm_config_userconfig`（npm/pnpm 都热）；有则用 `NPM_CONFIG_GLOBALCONFIG` + 启动快照 `npm_config_registry`（npm 热、pnpm 重启生效）。**不再写 `/etc`、不再有「层更新后重同步」**，R6 风险消失。
- **git 不再改 `/etc/gitconfig`**：`GIT_CONFIG_SYSTEM` 实测可保留 include 的系统配置、用户 `~/.gitconfig` 仍优先、空文件等价直连、缺失 include 被容忍。
- **清单镜像不做**：清单仅 1.1 KB，已有 `api.github.com` 兜底；再加「镜像清单 + 验签」的失败面收益不足。原 N-NET2-04 从计划中移除。
- **`/-/ping` 降级为回退探针**：华为的 ping 返回 `200 {"versions":""}`（空 packument），「200 但不证明是可用 registry」；主探针改为 packument `HEAD`。
- **新增已知限制（写进 UI 文案）**：用户已有 `~/.npmrc` 时，pnpm 的 registry 在 DSH 启动时快照，运行期切换镜像需重启 DSH；npm 仍热生效。
- **未决状态**：D1 / D2 / D4 / D6 / D7 结案；D3 保持「默认仅 https，局域网明文开关默认关」；D5 采用「仅官方源安装」开关（默认关）；D8（socks5）、D9（清单镜像，已决定不做）、D10（跨重启缓存）仍开放。

---

## 后果

- **正面**：四条链路收敛到一套源模型与一套失败语义；弱网下从「等待 → 超时」变成「测速 → 选源 → 断流续传 → 切源」；用户配置不被覆盖（~/.npmrc 优先）；失败可见、可诊断；桌面可单测（Core / Runtime 纯托管），Android 只剩监听与 UI。
- **代价**：多一次后台探测流量（每源一个 HEAD / 小 GET）；多一套配置与状态（需持久化、需处理损坏）；跨源续传需要改既有 journal 格式（向后兼容旧 .part）；guest 配置写入成为新的「层内受管文件」，将来若加层完整性校验必须登记例外。
- **不变**：签名与 SHA-256 校验链、DSH 内核、Relay 权限门禁、层安装事务、Android 明文基线（除 D3 明确放宽的局域网例外）；既有 DOWNLOAD_* 错误码语义不变。
- **默认安全姿态**：自动测速默认开，但**只影响 npm / git 的传输路径**，不影响鉴权请求、不影响清单验签、不影响任何写操作审批。

---

## 验证计划（落地后补证据，未做前一律标「待验证」）

> 进度（2026-11-29）：决策 2–8 全部落地——PR-NET-1 模型 / 探针 / 状态机，PR-NET-2 跨源下载回退 + guest 配置注入，PR-NET-3 选源服务接入下载器 + 网络监听 + 冷启动触发 + 协调器，PR-NET-4 XML 设置页 / 自定义源抽屉 / 更多页入口；桌面单测与 Debug APK 构建通过。**2026-11-30 真机核心路径已验**（HONOR PTP-AN10 / Android 17）：冷启动与手动测速、npmmirror 胜出、gh-proxy 反代 889 ms 接管 GitHub、死源 `PROBE_DNS` 拒绝、Wi-Fi 切换触发 network-change、guest npmrc/gitconfig 与 DSH env 生效；最后两处修复（手动模式强制测速、自定义源 built-in 标记）待复测。证据见 [真机记录](../migration/parity/2026-11-30-PTP-AN10-A17-network-multisource.md)。

1. **桌面**（每个 PR 必跑）：`Core.Tests` / `Runtime.Tests` / `Application.Tests` / `Agent.Tests`，新增 `Network/*` 用例（见任务清单第 5 节的 9 个测试类与用例下限）；`dotnet build DshMobile.slnx -c Debug` 0 错误。
2. **真机**（AGENTS 规则 9，缺证据就如实标注）：
   - 冷启动弱网：首帧无回归（startup-perf 10 次配对）、3.5 s 内显示胜出源；
   - Wi-Fi ↔ 5G 切换：1.5 s 防抖后重测，guest 内 `npm config get registry` 与 `git config --list` 立即反映且无需重启 DSH；
   - 坏镜像 / 坏 SHA：自动切源、`DOWNLOAD_ALL_SOURCES_FAILED` / `DOWNLOAD_SHA256_MISMATCH` 与 `source-fallback` 日志完整；
   - `ACCESS_LOCAL_NETWORK` 未授权时连局域网镜像 → 明确错误码而非超时；
   - 省电模式 / 低电量下不发起非强制测速。
3. **证据落盘**：`docs/migration/parity/<日期>-multi-source-routing.md`（设备、ROM、APK SHA-256、logcat、截图）。

---

## 未决（需负责人 / 需实测）

1. **D1｜npm 全局配置的真实路径**：/etc/npmrc 是否被读取？若否，选 /usr/local/etc/npmrc 还是 NPM_CONFIG_GLOBALCONFIG 指向 /etc/dsh-mobile-npmrc？（决定 PR-NET-2 的写入位置与测试断言）
2. **D2｜GitHub 探针目标**：HEAD 通道清单是否在移动网络与各前缀下都可用？Content-Length 是否稳定存在？不可用时是否退化到 GET Range: bytes=0-0 并如何计入延迟？
3. **D3｜局域网 http 是否允许**：与 cleartextTrafficPermitted=false 冲突，需真机证伪；若不允许，方案稿的 RFC1918 http 条款删除，UI 只接受 https。
4. **D4｜journal 迁移**：旧 .part.json（无 validator 字段）是继续可续传，还是直接丢弃重下？倾向兼容旧格式（无 validator 时只做「无 If-Range 的 Range」并在 206 校验通过后接受）。
5. **D5｜npm 镜像信任开关**：「插件安装仅用官方源」默认关是否可接受？是否需要在首次添加自定义源时强制确认一次？
6. **D6｜/etc 写入 vs user-data**：写层内 /etc（简单、git / npm 原生生效）还是写 user-data 再用 env 指向（不污染层）？若选前者，是否现在就把三个路径登记为层校验例外？
7. **D7｜内置 GitHub 前缀清单**：前缀实测若没有稳定可用的公益前缀，**内置清单为空**、只留「官方 + 自定义」是否可接受？
8. **socks5 代理**：明示不支持（返回 NET_PROXY_UNSUPPORTED），还是引入受控的 SOCKS 实现（新增依赖需走 AGENTS 规则 10 的版本锁定与 UPSTREAMS.md 登记）？
9. **清单是否允许走镜像**：默认关、仅官方失败时启用——是否值得这点复杂度，还是干脆不做？
10. **测速数据是否跨进程缓存**：当前设计把 ranked 落盘只为「冷启动 0 ms 兜底」；是否需要带 TTL 的跨重启复用（省一次探测 vs 可能用过期结果）？

> 上述 1–6 未定之前，PR-NET-2 的 guest 配置同步与下载器改造不得合并；1–3 未定之前，PR-NET-1 的探针默认值只能作为「可配置项」存在，不得写死。
