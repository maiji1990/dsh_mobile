# ADR-0039：插件详情首屏快路径（本地优先渲染 + 快照与 TTL 缓存）

- **状态**：已接受并实施（2026-11-29）；Android 17 真机首屏与 npm 缓存已实测（原始 logcat 行未随仓库归档，见「验证」）
- **关联**：[ADR-0034](0034-plugin-detail-settings-and-webui-compat.md)（插件详情、官方 `settings/*` 实时配置）、[ADR-0038](0038-llm-free-sdui-derivation.md)（原生面板契约派生，复用同一首屏路径）、[ADR-0033](0033-native-agent-client.md)（原生 Agent 客户端与受控 guest CLI）、[ADR-0031](0031-p2-perceived-startup.md)（感知启动）
- **依据**：`PluginDetailViewModel` / `PluginInventoryService` / `PluginCatalogCache` / `StageTimer`、`RuntimeCoordinator.ListProfilePluginsAsync`、`RemoteDshGatewayClient`、`AgentConnectionScope`、`PluginDetailFragment`
- **配套**：[ADR-0038](0038-llm-free-sdui-derivation.md) 的 describe / `.d.ts` 派生依赖本 ADR 的首屏与缓存边界；两者可独立回滚

---

## 背景

### 现象：进插件详情页 6 秒级

改造前在 Android 17 真机（PTP-AN10）上打开 `dsh-opencode-go` 详情页，单次加载 **6442 ms**。分段（`StageTimer` 之前用人工打点测得）：

| 阶段 | 耗时 | 说明 |
|---|---|---|
| `inventory` | 1869 ms | `pluginInventory/list` + `dsh plugin --profile web list --json`（guest CLI：PRoot + node 启动） |
| `bundle` | 1087 ms | `pluginManager/listBundles` 之后再 `pluginManager/readBundleDetail` |
| `npm` | 3431 ms | registry 元数据（网络，失败时 12 s 超时） |

### 判断：与模型无关

三个阶段的共同点是**都在关键路径上串行等待**：guest 进程冷启动、两次 RPC 才拿到 README、registry 往返。没有任何一段需要模型。因此优化方向不是「减少请求数量」这种笼统目标，而是：

1. **能本地算的不要等远端**：详情页已有的标题/版本/描述/本地 README 全部来自宿主文件系统；
2. **能复用的不要重算**：列表页刚查过的清单、同一页重复问的 `settings/describe`；
3. **能延后的不要挡首屏**：npm 元数据只是增强信息（最新版本、作者、主页）；
4. **失败要短时不再重试**：registry 超时不应让用户每次进来都再等 12 秒。

---

## 决策

### 1. 两段式渲染：首屏先发布，元数据增量补齐

`PluginDetailUiState` 新增 `IsPartial`（默认 `false`）：

- `LoadInstalledCoreAsync` 在**本地包详情**（`ReadLocalPackageDetailAsync`：`package.json` / locale / README）读完后立即发布一次状态：`IsLoading = false`、`IsPartial = true`，标题、版本、描述、文档、安装/启停能力字段全部就位；
- bundle 文档、npm 元数据、`settings/describe` 继续补齐，最后一次发布 `IsPartial = false` 的完整状态；
- **`IsPartial` 不是阻塞态**：页面 `busy` 判定改为 `(IsLoading && !IsPartial) || …`，进度条只在真正没有内容可看时出现；
- `IsPartial` 只表达「首屏已可用、元数据仍在补」，不改变任何权限、审批或可写判定：配置卡、启停按钮、安装按钮的可用性仍由各自的既有字段决定；
- 若补齐阶段抛异常或取消，状态停在 `IsPartial = true`（首屏内容仍可见），`finally` 负责清 `IsLoading`，不出现整页 spinner 卡死。

### 2. 清单与配置快照：30 秒窗口 + 在途合并 + 变更失效

`PluginInventoryService` 增加显式开关 `cacheEnabled`（**默认 `false`**，测试与不支持缓存的组合根保持旧行为）：

- `LoadInventoryAsync`/`GetSettingsSnapshotAsync` 命中 30 秒快照时直接返回，不再启动 guest 进程或 RPC；「列表 → 详情」这一次跳转正好落在窗口内；
- **在途合并**：并发调用共享同一个 `Task`，第二个调用方不重复发请求；
- **取消只结束自己的等待**：共享任务用 `CancellationToken.None` 运行，页面销毁不会让另一个页面的等待失败；快照仍会写入；
- **变更失效**：安装/卸载/启停/升级、宿主重启（`NotifyHostRestarted`）与显式 `InvalidateInventory` 都丢弃快照，保证「改完再进」看到的是最新数据；
- `includeCliPackages: false` 的调用不参与缓存（它本就是「不要 guest CLI」的轻量读取，语义不同）；
- 生产组合根唯一一处显式开启：`AgentConnectionScope`（`cacheEnabled: true`），并让列表页与详情页共用同一个服务实例与应用级 `PluginCatalogCache`。

### 3. 去掉同一页里的重复 RPC

- **bundle 名称复用清单结果**：`PluginEntryView.BundleName` 已由 `pluginInventory/list` 带出时，不再调用 `pluginManager/listBundles`，直接 `readBundleDetail`；
- **`settings/describe` 共享快照**：详情页的两处配置加载（已安装入口与远端目录入口）都走 `GetSettingsSnapshotAsync`，同一窗口内只发一次。

### 4. npm 元数据：15 分钟成功缓存 + 30 秒超时负缓存

`PluginCatalogCache`（`IPluginCatalogCache`）：

- 成功详情 TTL **15 分钟**，覆盖一次浏览，又不会让「有更新」长期失真；
- **只有 `DshFailureCode.Timeout`** 写负缓存，TTL **30 秒**、最多 64 条；命中负缓存仍返回**原始超时失败**（UI 显示真实失败），只是短时间内不再打 registry；
- 用户/调用方取消原样抛出，**不写**负缓存；其它失败如实返回且不缓存，避免把一次网络故障固化成 15 分钟的「没有更新」；
- 成功写入清掉同包旧负缓存，负缓存写入清掉旧成功详情；`Invalidate` 同时清两者；两个字典都有容量上限（最旧条目淘汰）；
- 快照与缓存均为**进程内**：App 进程重启即失效，不落盘、不跨用户。

### 5. 可观测性：分段计时进生产构建

- `StageTimer`（`DshMobile.Agent.Diagnostics`）输出 `perf <scope>.<stage> ms=<本段> total=<累计>`，`scope` 为 `plugin_detail` / `plugin_detail.catalog`；未注入日志委托时零输出，因此可长期保留在 Release 行为一致的代码里；
- `plugins list:` 行补充 `gate`（等全局操作门）与 `exec`（guest 真正执行）两段，用来区分「排队」与「进程慢」；
- 计时器只读 `Stopwatch`，不加锁、不改变控制流。

---

## 明确不做

- 不做跨进程持久化缓存（清单/配置快照、npm 缓存、负缓存都不落盘）：进程重启后的第一屏仍可能慢，但不会出现「信任过期磁盘数据」的问题；
- 不用 `IsPartial` 掩盖失败：任何阶段失败仍返回稳定诊断键并在 UI 可见；
- 不为首屏改 `pluginInventory/list` 的协议、不减少 guest CLI 本身的开销（那是 PRoot 冷启动成本，另有 ADR-0030/0031 的启动优化）；
- 不把 npm 元数据升级为阻塞项（离线/超时时页面照常可用，只是不显示「有更新」）。

---

## 后果与权衡

### 正面

- **快照命中（列表 → 详情）**：首屏（inventory + local + partial）**0–10 ms**，相对改造前 6442 ms 是数量级改善（真机 2026-11-29：`inventory 0 / local 1 / partial 0`）；
- **快照未命中（冷进入）**：首屏 **1666 ms**，比改造前少约 4.8 s，但**不是毫秒级**——首屏仍然要等一次 guest CLI；
- bundle 阶段 **1087 → 452–476 ms**（复用清单里的 bundle 名称，少一次 RPC；仍有一次 `readBundleDetail` 网络往返）；
- npm 阶段 **3431 → 0 ms**（15 分钟内第二次进入命中缓存；首轮仍为网络时间，但不再挡首屏）；
- 清单阶段首次 **1869 → 1652 ms**，快照命中后 **0 ms**；
- 失败面更小：registry 超时只影响一次、30 秒内不重复等待。

### 负面（如实标注）

1. **最长 30 秒的数据陈旧窗口**：外部修改（例如另一台客户端装了插件）在窗口内不可见；本机所有 L1 变更都会主动失效，因此只影响「非本机发起」的变更。
2. **npm 成功缓存 15 分钟**：「有更新」提示最多滞后 15 分钟；用户点「检查更新」等显式路径仍可绕过（调用方自行 `Invalidate`）。
3. **负缓存只覆盖超时**：DNS 失败、证书错误等仍会每次重试；这是刻意选择，避免把可恢复的错误固化。
4. **进程内**：重启 App 后首屏恢复到「首次」成本。
5. **两段式渲染的视觉抖动**：首屏标题/描述可能被后续 bundle 文档替换（README 来源不同），已在实现中保证只增量替换文档字段、不重建整页。

---

## 安全

1. **首屏只读宿主本地文件**：本地包详情继续走 `IPluginOperations` 的受控只读路径与既有路径边界，不新增读写面；
2. **缓存不绕过校验**：npm 缓存只是展示用元数据，不参与安装/升级参数构造；升级目标版本仍过 `PluginPackageValidator.IsValidInstallSpec`；
3. **快照不改变权限**：`PluginInventoryService` 的 L1 变更仍先做包名白名单校验（非法输入零进程启动），快照只缓存读取结果；
4. **不泄露**：`perf …` 日志只含阶段名与毫秒数，不含包内容、路径、令牌；
5. **不伪造成功**：超时负缓存命中时仍返回原始超时失败；`IsPartial` 状态下的配置写入照常走乐观锁与既有失败码。

---

## 验证

**托管测试（2026-11-29 全量回归）**

`dotnet build DshMobile.slnx -c Debug` 0 错误；`Core 101/101`、`Application 162/162`、`Agent 353/353`、`Runtime 1034 通过 / 2 既有跳过`、`tests/tooling 91/91`（需清代理环境变量）、`tests/guest 60/63`（3 个既有只读缓存用例受本机 `/tmp` 沙箱影响，与本 ADR 无关）。

- `PluginDetailViewModelTests`
  - `LoadInstalledAsync_PublishesFirstScreen_WhileBundleDocumentIsStillLoading`：本地详情读完后即发布 `IsPartial = true`、`IsLoading = false`、本地 README 就位，此时 `LoadInstalledAsync` 尚未完成；bundle 到达后 `IsPartial` 清除、文档被替换为 bundle 版本；
  - `LoadInstalledAsync_SharesSettingsSnapshot_BetweenDetailLoads`：同一窗口两次详情加载只发一次 `settings/describe`；
  - `LoadCatalogAsync_SuccessDetail_IsReusedForFifteenMinutes` / `…NpmTimeout_UsesShortNegativeCache…` / `…CallerCancellation_DoesNotWriteNegativeCache`：npm 成功 TTL、超时负缓存与复查、取消不写负缓存。
- `PluginInventoryServiceTests`
  - `LoadInventoryAsync_CacheEnabled_ReusesSnapshot_UntilInvalidated`：30 秒窗口命中，`InvalidateInventory` 后重取；
  - `LoadInventoryAsync_CacheDisabled_AlwaysRefetches`：默认组合根行为不变；
  - `LoadInventoryAsync_ConcurrentCallers_ShareOneGatewayRoundTrip`：在途合并为一次网关往返；
  - `LoadInventoryAsync_CallerCancellation_DoesNotPoisonSharedSnapshot`：页面销毁只结束自己的等待，共享任务继续完成并写快照；
  - `GetSettingsSnapshotAsync_CacheEnabled_ReusesSnapshot_AndRestartInvalidates`：配置快照复用与重启失效。
- `PluginCatalogCacheTests`：15 分钟成功 TTL、30 秒超时负缓存、过期复查、有界淘汰、成功/失败互相清理；
- `StageTimerTests`：分段与累计输出格式、未注入委托时不输出；
- `CancellationAndFailureGateTests`：捕获 `Exception` 必须显式排除 `OperationCanceledException`（本轮据此修正了 npm 路径的 catch 守卫）。

**未覆盖（如实标注）**

- 「bundle 名称复用」只在代码层生效，没有专门用例断言 `listBundles` 调用次数；
- `IsPartial` 状态下补齐阶段抛异常的收尾没有用例（`finally` 只清 `IsLoading`，状态停在部分态是设计取舍）；
- 页面 `busy` 判定、进度条可见性、来源文案切换属于 Android 层，只有编译验证，需真机/插桩验收。

**真机（Android 17，PTP-AN10）**

2026-11-29 两次真机会话的记录（`adb logcat -d | grep -E 'perf |plugins list:'`）。第一列为前一轮（原始行未归档），第二列为本轮 **有完整日志的复测**（[PTP-AN10 记录](../migration/parity/2026-11-29-PTP-AN10-A17-sdui-device.md)）：

| 场景 | 前一轮 | 本轮复测 |
|---|---|---|
| 冷进入首屏（快照未命中） | — | **1666 ms**（inventory 1652 + local 12 + partial 2） |
| 热进入首屏（快照命中） | **8 ms** | **1 ms**（inventory 0 + local 1 + partial 0） |
| bundle 补齐 | 151 ms | **452 ms** |
| npm（15 分钟内第二次进入） | 0 ms | **0 ms**（`catalog ms=0`） |
| settings（同一窗口） | — | **0 ms** |
| 改造前基线（冷进入） | 6442 ms | — |

**如实标注**：

- 首屏「毫秒级」只对**快照命中**成立；冷进入仍要等一次 guest CLI（~1.65 s）。本 ADR 的「正面」原先只写 8 ms，已按两种情形改正；
- 前一轮数值是当轮输出的会话内记录，原始 logcat 行未归档，且设备当时断开；本轮复测的完整日志与截图在 parity 记录里；
- 另一次 npm 请求曾出现 12 s 超时，但发生在首屏发布之后，不影响首屏。

---

## 后续

1. 原始 logcat 与截图已归档（[PTP-AN10 记录](../migration/parity/2026-11-29-PTP-AN10-A17-sdui-device.md)）；后续真机复测按同一方案追加，不再以「会话内人工记录」代替；
2. 若 30 秒窗口被证明过短/过长，只调 `InventoryCacheTtl` 常量，并同步更新本 ADR 与测试；
3. 进程内缓存的可用性依赖唯一生产组合根 `AgentConnectionScope`；新增组合根时必须显式选择 `cacheEnabled` 并复用同一 `PluginCatalogCache`，否则会静默退回旧行为。
