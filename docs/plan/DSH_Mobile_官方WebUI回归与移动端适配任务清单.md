# DSH Mobile 官方 WebUI 回归与移动端适配任务清单

> 依据 [主方案 V1.0](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md) 第 9、10 节编排，基线为 `main @ 5246114`。勾选表示该条已有证据，整卡仍须满足所有验收项和共同门槛。W00–W19 是计划编号，实际 PR 号由仓库分配。
> 本文供拆分 PR、评审和真机验收使用。实际进度和证据以 [MIGRATION.md](../MIGRATION.md) 为准。本文不改变现行 ADR、默认配置或任何安全门禁。

## 实施对账

2026-12-21 先按 `839a7ea` 回填 11 项，从 38/140 更新为 49/140。[插件手机化首轮](../migration/parity/2026-12-21-webui-plugin-mobile.md)增加 6 项至 55/140。[OpenCode Free 复验及发布检查](../migration/parity/2026-12-21-webui-free.md)补充 W13-03、W17-A3、W19-02。[W02 ARM64 真机复测](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W02.md)补充 W02-A2、W02-A3。[W06 六类工作与租约复核](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W06.md)补充 W06-01、W06-03。[W07 门禁负例与净包扫描](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W07.md)补充 W07-A2。[W08 恢复策略与安全返回](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W08.md)补充 W08-03、W08-04。[W09 附件策略与单次结算](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W09.md)补充 W09-01、W09-03。[W10 导出分类与异常单测](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W10.md)补充 W10-01、W10-04。[W11 安全区与宿主防双扣](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W11.md)补充 W11-04。[W13 规则拆解与红线守卫](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W13.md)补充 W13-01。[W15 性能对账与门禁复算](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W15.md)补充 W15-01。[W16 远程目标隔离策略](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W16.md)补充 W16-03。[W17 升级对照审计](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W17.md)补充 W17-01。[W18 准入聚合评审](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W18.md)补充 W18-02。[HEAD `9f09057` 免账号全链路真机实测](../migration/parity/2026-12-22-M2007J1SC-A17-webui-non-account-e2e.md)补充 W12-A3。当前 W00–W19 共 **76/140**，实施 **57/80**，验收 **19/60**，尚有 **64** 项未勾选。编号项相同权重，仅表示证据覆盖，未勾选的复合项可能部分实现。整卡验收与发布准入单独判断。

| 范围 | 可核查的进展 | 未满足条件 |
| --- | --- | --- |
| W00–W06 | [迁移记录](../MIGRATION.md)和[真机联验](../migration/parity/2026-12-21-webui-guest-touch.md)覆盖真实发送、模式回退与设备拒绝 | 长会话、独立工具核对、真人审批与并发保活仍有缺口 |
| W07–W10 | [受限容器](../../diagnostics/PortalLab/PortalSurface.cs)、[文件处理](../../diagnostics/PortalLab/PortalFiles.cs)、[集中复验](../migration/parity/2026-12-21-webui-consolidated.md)。按 [ADR-0053](../ADR/0053-inline-chat-lifecycle.md) 在试用包中选择本机 Web 主模式后直接进入，空白页不再二次确认 | 只有隔离包可用。进程回收、恶意导航、真实附件与导出异常不能凭实现勾选 |
| W11–W14 | 依次为 2/7、6/7、4/7、2/7。已测真机旋转、短屏输入、长按选区、原生关增强重启零补丁差异、临时安装和卸载 [OpenCode Free](../migration/parity/2026-12-21-webui-free.md) | 仍缺分屏及完整输入法、读屏、长历史、插件成功激活与实际业务写入。真实账号延期 |
| W15–W19 | 依次为 1/7、1/7、2/7、1/7、1/7。[脱敏时序](../migration/parity/2026-12-21-webui-free-timing.json)、[候选和调用清单](../migration/parity/2026-12-21-webui-free-audit.json)、[W15 复算对账](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W15.md)、[W16 目标隔离](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W16.md)、[W17 升级审计](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W17.md)、[W18 准入评审](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W18.md)、[W19 清理门禁](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W19.md) | 性能仍未达准入条件。无独立 SSH 双目标、历史签名恢复组合和完整观察期。远程 Web 关闭，保持原默认与旧客户端 |

## 如何执行

2026-12-21 实施顺序更新　根据用户要求，将剩余代码改动集中后再统一运行测试。逐卡保留原验收条件，旧包证据不自动继承。见 [ADR-0051](../ADR/0051-webui-diagnostic-scope.md) 和[分项复验记录](../migration/parity/2026-12-21-webui-consolidated.md)。只有独立诊断包可包含实验容器。正式默认与删除仍需单独验收。

先做 [W00](#w00) 的现场对照和架构决策。完成一项后，用[交付模板](#handoff)记录结果。每个 PR 同时满足本卡验收项和[共同门槛](#gates)。任务编号可直接贴入 PR 描述，例如 `W04-03` 为实施项，`W04-A2` 为验收项。勾选验收项须有对应证据。

| 阶段 | 主线 | 阶段结束时必须能演示 |
|---|---|---|
| A　决策 | [W00](#w00) → [W01](#w01) | 用现有入口打开完整 Web，解释功能差异，验证旧偏好升级后选择不变 |
| B　官方 Web 独立运行 | [W02](#w02) → [W03](#w03) → [W04](#w04) → [W05](#w05) → [W06](#w06) | 原生观察协议失败时仍能使用官方页面，设备审批和停机保护有效 |
| C　受限内嵌 | [W07](#w07) → [W08](#w08) → [W09](#w09) → [W10](#w10) | 单个页面在原生壳中运行，附件可用，网页故障时能回到原生管理界面 |
| D　手机与插件 | [W11](#w11) → [W12](#w12) → [W13](#w13) → [W14](#w14) | 窄屏与中文输入可完成核心任务，关闭增强仍可用官方页面 |
| E　验证与发布 | [W15](#w15)、[W16](#w16) → [W17](#w17) → [W18](#w18) → [W19](#w19) | 量化性能、验证升级与恢复，单独评审默认切换和后续清理 |

**依赖与拆分**　以各卡“依赖”为准。W08 后可分别验证附件、输入法与远程入口。W14 汇总 W09–W13。W12、W13 若无真实缺口，提交无补丁对照记录即可关闭对应项，不能跳过 W14。涉及多个独立修复、优化或删除的编号按后缀拆分，例如 W13a、W13b。每个子 PR 只做一个可独立回退的功能，并继承父卡相关验收项。W18 的试用、默认切换与旧用户迁移需分别评审。

<a id="gates"></a>
## 共同门槛

- [ ] **G1 范围**　列明本次触及的模式、保持不变的模式、回退入口及不做的事。遵守 [AGENTS.md](../../AGENTS.md)，沿用 C#、Material 3、官方 profile、Cordis 和 `ui_*`。不修改上游内核，不引入第二套设备工具、上游源码树、旧桥或 Gradle。
- [ ] **G2 契约**　先加入正例、拒绝、超时或取消、恢复用例。改变锁定行为时同步更新 [共享向量](../../tests/TestVectors) 并在 PR 逐条解释。下文新向量名为建议名称。既有测试必须保留等价覆盖，测试项目、过滤器或产物检查执行零例不得计为通过。
- [ ] **G3 构建**　代码切片执行下方基线并记录每套用例数。涉及 APK、容器、安全或发布时另验净构建签名 APK。纯文档 PR 检查路径、链接、决策与引用，未跑项如实注明。签名、SDK、NDK 和依赖沿用仓库锁定版本。
- [ ] **G4 证据**　每卡的 T 编号对应[主方案验收矩阵](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#acceptance)。逐项区分通过、失败、受限、待验和不适用。自动测试、真机与发布准入分别记录。缺真机时可保留已验证的内部切片，不得据此翻转默认或宣称 Android 17、厂商 ROM 已通过。
- [ ] **G5 恢复与文档**　演练卡末回退路径，核对数据、进程、票据、审批、租约。更新 [迁移记录](../MIGRATION.md)，按影响同步 [架构](../ARCHITECTURE.md)、[安全](../SECURITY.md)、[功能矩阵](../FEATURES.md) 和 [来源登记](../UPSTREAMS.md)。敏感信息不进入日志、截图、提交或 CI 产物。

```powershell
pwsh native/build-native.ps1
dotnet build DshMobile.slnx -c Debug
dotnet test tests/DshMobile.Core.Tests -c Release
dotnet test tests/DshMobile.Runtime.Tests -c Release
dotnet test tests/DshMobile.Application.Tests -c Release
dotnet test tests/DshMobile.Agent.Tests -c Release
node tooling/run-node-tests.mjs tests/guest
pwsh tooling/build-clean-release-apk.ps1 -Configuration Release
```

命令供未来实施使用。先核对 [Android CI](../../.github/workflows/android-dotnet.yml) 与 [净构建脚本](../../tooling/build-clean-release-apk.ps1) 的依赖及签名条件。正式发布仍走原有签名流水线。每次检查记录命令、退出码、用例数和所验 APK 的 SHA-256，不能用增量构建替代净构建。

## 阶段 A　基线与决策

<a id="w00"></a>
### W00　基线对照与新 ADR

2026-12-21　[实测与技术评审](../migration/parity/2026-12-21-M2007J1SC-A17-webui-W00/README.md)接受当前安装的 A/B 基线。W00-03 的长会话样本缺失，补测归入 W13 / W15，Custom Tabs 和真实模型保留待验。W00-04 的显示和可输入仅有现场观测，尚非性能达标结论。

**依赖**　起点　·　**关联验收**　T01–T13

**定位**　[ADR 目录](../ADR)、[ADR-0033](../ADR/0033-native-agent-client.md)、[ADR-0036](../ADR/0036-in-app-custom-tabs-and-loopback-portal-proxy.md)、[历史性能基线](../native/PERFORMANCE_BASELINE.md)

**实施任务**

- [x] **W00-01**　先提交新 ADR 草案。逐条写明替代范围、唯一允许的内嵌边界、原生回退期、目标隔离、通知与审批所有权、默认准入和浏览器备选路线。编号按提交时分配。见 [ADR-0050 草案](../ADR/0050-official-webui-android-host.md)（`4625f16`）。[前检记录](../migration/parity/2026-12-20-webui-W00-preflight.md)列出仍需补齐的证据。
- [x] **W00-02**　登记设备、ROM、APK 哈希、Node、DSH、浏览器、WebView 与插件版本。区分 [构建输入](../../runtime-bundle/runtime-build.lock) 的 rc.3、[下载清单](../../runtime-bundle/runtime-assets.lock) 的 rc.1 和实际安装值，禁止混入同一组样本。
- [ ] **W00-03**　选一个原生端缺少的上游功能、一个真实插件表单和一个长会话。保存当前偏好，先测原生 A，再从“更多 → 完整 WebUI 与页面插件兼容模式”重启并打开浏览器测 B。对比同版本桌面官方页。
- [x] **W00-04**　记录首帧、后端就绪、可输入、内存、失败路径和工具清单。检查新增上游 CUA 能力与设备工具唯一契约，给每个差异归因并映射 T01–T13。

**验收标准**

- [x] **W00-A1**　A/B 各有可复核的启动及操作记录，支持 Custom Tabs 与普通浏览器回退分表。缺设备或凭据的项目列为待验，不能借用旧报告。
- [x] **W00-A2**　缺口表逐项列出复现步骤、版本、预期、实际、所属层和后续编号。完成原生→完整→原生切换，工作区、会话和配置可再次读取。
- [x] **W00-A3**　新 ADR 明确接受范围且有评审结论才放行 W01。若仅接受浏览器路线，明确冻结 W07 及相关内嵌任务。

**交付证据**　ADR、A/B 原始样本、脱敏截图、差异清单、用例覆盖表和工具清单。

**回退**　恢复原兼容开关并核验实际启动配置，关闭测试页面，确认旧票据不可复用。

<a id="w01"></a>
### W01　模式契约与旧偏好迁移

**依赖**　[W00](#w00)　·　**关联验收**　T01、T02、T11

**定位**　[UiPrefs](../../src/DshMobile.Android/Ui/UiPrefs.cs)、[BridgeHost](../../src/DshMobile.Android/Bridge/BridgeHost.cs)、[RuntimeCoordinator](../../src/DshMobile.Application/Runtime/RuntimeCoordinator.cs)

**实施任务**

- [x] **W01-01**　定义原生裁剪、过渡兼容、浏览器主模式、内嵌主模式与远程目标的合法组合。拆开运行配置、页面容器和连接目标。
- [x] **W01-02**　分别记录用户意图、当前运行实况、上次成功组合。旧开关两值均保留原语义，缺失键、未知值和升级中断有可用原生入口。
- [x] **W01-03**　设计预检、用户确认、冻结旧入口、撤销、必要时重启、认证、成功提交和恢复流程。串行操作期间禁止阻塞 UI 或持锁等待用户。
- [x] **W01-04**　新增 `webui-mode.json`，列出状态、事件、预期动作、稳定错误码与用户提示。覆盖请求乱序、重复点击、取消和代次失效。保留零 WebView 门禁。

**验收标准**

- [x] **W01-A1**　干净安装、旧开关关、旧开关开、损坏值四组分别命中预期，重复迁移结果一致。旧开关开不会自动转为内嵌。
- [x] **W01-A2**　在确认前取消不改偏好，停机失败不启动第二进程，新页面未成功不覆盖上次成功组合，迟到回调不改变当前状态。
- [x] **W01-A3**　持久化清单没有启动地址、令牌、Cookie、草稿或网页历史。远程选择不重写本机启动配置。

**交付证据**　状态表、向量、偏好迁移前后对照和 `RuntimeCoordinatorTests` 结果。2026-12-22 补充：`ReadWebUiPreferences` 双键独立 `ClassCastException` 容错修复与 Application 221/221 单元测试；真机 `4bf97d61` / M2007J1SC / Android 17 四组复测（干净安装、旧开关关、旧开关开、双键/单键损坏）与 W01-A2 取消不改偏好、W01-A3 持久化清单核对、测试后卸载清理，见[真机记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W01.md)。

**回退**　停止消费新选择，按旧偏好与进程实况显示原入口，保留原键和数据。

## 阶段 B　官方 Web 独立运行

<a id="w02"></a>
### W02　分离完整 Web 和原生裁剪启动配置

**依赖**　[W01](#w01)　·　**关联验收**　T01、T06、T08、T12

**定位**　[ProotCommandBuilder](../../src/DshMobile.Runtime/Guest/ProotCommandBuilder.cs)、[DshHost](../../src/DshMobile.Runtime/Hosting/DshHost.cs)、[裁剪补丁](../../src/DshMobile.Runtime/Guest/Assets/dsh-web-trim-patch.yml)

**实施任务**

- [x] **W02-01**　从 W01 的已确认配置解析本次启动参数。首启和健康循环原地重启共用构建入口，运行中修改偏好不能暗中更换本次配置。
- [x] **W02-02**　分离 `--no-open` 和 Web 裁剪条件。两个本机模式均抑制自动开页，完整模式不加载裁剪补丁。保留链接垫片、文件缓存、`--preserve-symlinks`、用户覆盖项和 Relay 顺序。
- [x] **W02-03**　追加 `guest-command-line.json` 相关向量，比较两模式、两次启动、补丁存在或缺失和更新探测的参数。只通过 argv 和 `GuestCommandLine` 处理输入。
- [x] **W02-04**　扩展 `ProotCommandParityTests`、`WebTrimPatchContractTests`、`ProductionTrimmedWebGateTests`，保留原生默认和共用入口断言，复核完整模式模块清单。

**验收标准**

- [x] **W02-A1**　原生行为符合原向量，完整模式可加载 `modules`、响应式服务、聊天、审批和插件。两种配置均无意外开页，自动重启后参数未漂移。
- [x] **W02-A2**　逐项比对设备工具清单，唯一设备工具前缀为 `ui_*`。遇到意外工具或插件依赖缺失则阻止该配置进入发布。
- [x] **W02-A3**　独立健康探测无需打开页面，结束后进程数回到原值。带空格和引号的测试参数按预期传递。

**交付证据**　脱敏参数差异、模块与工具清单、首启及重启的向量结果。[ARM64 真机双模式启动、工具全集与独立探测复测](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W02.md)。宿主回归全绿：`tests/guest` 77/77、`tests/tooling` 131/131、`DshMobile.Runtime.Tests` 1252/1255（0 失败，3 项既有 Windows 跳过）。

**回退**　切回原配置解析并重启验证，禁止更改用户插件覆盖文件。

<a id="w03"></a>
### W03　分离进程存活、门户就绪和原生握手

**依赖**　[W02](#w02)　·　**关联验收**　T01、T03、T11、T12

**定位**　[HttpHealthProbe](../../src/DshMobile.Runtime/Supervision/HttpHealthProbe.cs)、[DshHost](../../src/DshMobile.Runtime/Hosting/DshHost.cs)、[AgentConnectionScope](../../src/DshMobile.Android/Bridge/AgentConnectionScope.cs)

**实施任务**

- [x] **W03-01**　区分 HTTP 存活、同代令牌可用、可签票、门户已认证、页面可交互及原生观察可用。仅持久化运行时事实。
- [x] **W03-02**　在原生模式保留现有握手失败处理。完整 Web 主模式将原生握手移出必需链路，失败单独提示并退避，不干扰进程监管。
- [x] **W03-03**　限定令牌等待预算，区分延迟、超时、取消和进程退出。启动、停止或令牌换代后忽略旧回调。保留更新探测和 journal 恢复行为。
- [x] **W03-04**　扩展 `DshHostProtocolHandshakeTests` 及 `dsh-health-policy.json` 对应测试。加入模拟时间、401、5xx、令牌迟到、可选握手失败、退出及并发停止。

**验收标准**

- [x] **W03-A1**　401 或 5xx 可按旧策略证明 HTTP 存活，均不会直接显示“页面可用”。令牌缺失时不签发入口，超时显示可恢复错误。
- [x] **W03-A2**　同一握手失败样例下原生模式仍按原约定失败，Web 主模式保留健康进程并允许后续开页。实际开页与发送在 W05 复验。
- [x] **W03-A3**　真实进程退出必须反映失败，前台服务按进程所有权释放或保留。更新探测和取消均无遗留进程，旧代次不会触发成功回调。

**交付证据**　各场景的事件顺序、进程数、状态码、向量结果和前台服务记录。

**回退**　关闭新主模式，恢复原握手路径，不把网页加载失败记成层损坏。

<a id="w04"></a>
### W04　绑定门户目标、票据和代次

**依赖**　[W03](#w03)　·　**关联验收**　T07、T09、T10、T11

**定位**　[LoopbackPortalProxy](../../src/DshMobile.Runtime/Hosting/LoopbackPortalProxy.cs)、[CustomTabsPortalLauncher](../../src/DshMobile.Android/Plugins/CustomTabsPortalLauncher.cs)、[代理测试](../../tests/DshMobile.Runtime.Tests/LoopbackPortalProxyTests.cs)

**实施任务**

- [x] **W04-01**　将票据绑定到目标、本次进程、令牌代次和开页请求。确认后即时签发，保留 60 秒、单次、最多 16 张待用限制。预热不签票。
- [x] **W04-02**　限定回环监听、Host、Origin、端口、路径和方法，定义来源缺失时导航、资源、写请求及 WebSocket 的不同准入规则。对照上游认证契约。
- [x] **W04-03**　检查中间响应、最终响应和 101 升级中的认证头、Cookie、重定向和引用来源。仅代理持有上游凭据。停止、撤销、令牌更换和断连须中止关联双向转发。
- [x] **W04-04**　建立 `webui-portal.json` 正反例。覆盖并发兑换、过期、重放、错误目标、吊销中断、部分请求、分块上传和 WS 取消。

**验收标准**

- [x] **W04-A1**　有效票据兑换一次后 303 到干净入口，并发同票仅一个成功。过期和重放拒绝且不再向上游兑换。吊销后旧 HTTP 会话和 WS 均不可用。
- [ ] **W04-A2**　正常 GET、POST、分块和 WS 数据完整，异常来源或外部重定向无法越过代理。重复点通知不复用历史票据。
- [ ] **W04-A3**　合成敏感标记在 Intent、日志、历史与诊断中不出现为可复用秘密。门户只下发预期会话，上游 Cookie 不透传。

**交付证据**　代理正反例、脱敏头部字段清单、重放拒绝计数和 WS 断开记录。[2026-12-21 主机记录](../migration/parity/2026-12-21-webui-W04.md)、[2026-12-22 真机回环边界与脱敏记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W04.md)。宿主已验全绿：`LoopbackPortalProxyTests` 46/46、`DshMobile.Agent.Tests` 607/607、`DshMobile.Android` Debug 0 错误。`W04-A2`/`W04-A3` 暂不勾选：真机尚未装入含 `Fragment`/精确 `nonce` 与通知 `PendingIntent` 加固的新包，也未在真机复验分块/WS/撤销后 `401` 与已消费真实票据重放；远程 SSH 真实断连归 W16。

**回退**　吊销问题门户并关入口，恢复原生页。不得通过直接暴露启动令牌恢复访问。

<a id="w05"></a>
### W05　浏览器主模式与单写者审批

[命令沙箱复验](../migration/parity/2026-12-21-webui-guest-touch.md)已确认该设备缺少可用后端。未新增模型调用，DSH 真人审批仍不能以设备审批或后端拒绝替代。

2026-12-22　[W05 真机只读对账与代码补强](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W05.md)。补强 W05-03 防线（`AgentConnectionScope` 拒绝 `WebPrimary` 原生握手与令牌重连、`ChatFragment` 禁止浏览器主模式确认补发）与显式只读/停机标注（`ChatsFragment`/`HostQuickControlSupport`/`RuntimeActivity`/`strings.xml` 映射 `WEB_OBSERVER_OFFLINE` 并在网页任务未知时暂停空闲自动停机）；新增 5 个单测（`RelayApprovalParkingTests` 4 个、`ChatViewModelAndMarkdownTests` 1 个）。真机 `4bf97d61`（`webcheck` / `0.3.0-rc.3`）只读核实单 `node` 进程 `5446` 运行 `--profile web --no-open` 且 `DSH_PERMISSION_MODE=workspace-write`、Firefox 与 Jelly 共存、无重复客户端与意外重启、`dshmobile-ui.xml` 哈希不变。宿主已验全绿（Runtime Relay/Launcher 定向 `127/127`、`GovernancePolicyTests` `14/14`、全量 `DshMobile.Agent.Tests` `608/608`、`DshMobile.Android` Debug `0 错误`）；因新包尚未装入真机且 `workspace-write` 下真机双审批联验与网络中途丢包未实测，`W05-04`、`W05-A1`、`W05-A2` 继续保留未勾选。

2026-12-21　[账号与真机审批](../migration/parity/2026-12-21-M2007J1SC-A17-webui-live/README.md)接续[浏览器复测](../migration/parity/2026-12-21-M2007J1SC-A17-webui-recheck/README.md)。Firefox 真实发送、回环中断后恢复、取消切换、前台与悬浮拒绝、通知转前台、过期和无障碍关闭均有记录。通知试验仅模拟没有悬浮提供方。已修复晚到答复覆盖拒绝及到期边界。真实 DSH 审批与设备写审批的独立性仍待联验。

2026-12-21　[隔离包实测](../migration/parity/2026-12-21-M2007J1SC-A17-webui-W05/README.md)之后，[设备审批补验](../migration/parity/2026-12-21-webui-W05-W06-relay.md)增加了逐次审批和中继切换保护。W05-04 的真机双通道场景仍未完成。

**依赖**　[W04](#w04)　·　**关联验收**　T03、T08、T09、T11

**定位**　[MoreFragment](../../src/DshMobile.Android/More/MoreFragment.cs)、[PluginBrowserDialogs](../../src/DshMobile.Android/Plugins/PluginBrowserDialogs.cs)、[通知](../../src/DshMobile.Android/Notifications/AgentRequestNotifications.cs)、[Relay](../../src/DshMobile.Android/Automation/Relay)

**实施任务**

- [x] **W05-01**　新增显式浏览器主模式入口，显示实际状态、切换影响与取消选项。保留过渡兼容入口。优先使用 Custom Tabs，缺失时允许确认后用系统浏览器，无可用浏览器时显示恢复入口。
- [x] **W05-02**　仅在切换运行配置时串行重启。切换容器时保护草稿、任务和上传，先吊销旧入口再签新票。拒绝忙时重复切换。
- [x] **W05-03**　官方 Web 独占会话发送、取消、审批和问答。原生观察只发提醒，不重复注册答复客户端。只读能力不可用时明确标注，任务未知时阻止自动停机。
- [ ] **W05-04**　按 `relay-approval.json`、`relay-gate.json`、`relay-surface.json` 复验前台、通知、悬浮与拒绝路径。分别触发 DSH 审批和设备写审批。

**验收标准**

- [ ] **W05-A1**　模拟握手失败仍能浏览、创建并恢复会话。真实模型下试发一次并核对仅一条消息，网络中断后不自动补发。未验证真实发送须单列。
- [ ] **W05-A2**　通知、页面同时操作只能结算一次。DSH 批准不能跳过设备授权。拒绝、过期、无障碍关闭均不发生写入，错误可见。
- [x] **W05-A3**　两种浏览器路径分别验收，明确停机后不会自动重启，用户取消切换仍能使用原入口。

**交付证据**　[2026-12-22 W05 真机只读对账与代码补强报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W05.md)。浏览器与回退提供方、操作录像、请求结算次数、去敏审批记录和停止后的进程清单。宿主已验全绿：Runtime Relay/Launcher 定向 `127/127`、`GovernancePolicyTests` `14/14`、全量 `DshMobile.Agent.Tests` `608/608`、`DshMobile.Android` Debug `0 错误`。尚未关闭的真机缺口：新改动 APK 尚未装入真机，真实 DSH 审批卡与 Relay 写授权在 `workspace-write` 下未联验，网络中途丢包恢复未在新包实测，三端并发与无障碍关闭不写入由主机新单测与既有真机记录分别覆盖。

**回退**　关闭浏览器主模式、撤销门户，按上次成功组合回到原生或旧兼容入口。

<a id="w06"></a>
### W06　停用重复原生工作并保留租约保护

2026-12-22　[六类原生工作审计修补、租约复核单测与真机只读核查](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W06.md)完成代码修补与 4 个新增单测：`BridgeHost` 在过渡期也向 `AgentConnectionScope` 传入浏览器主模式判断，`ChatFragment` 本地 Web 主模式跳过聊天槽订阅/刷新与 `StartupAttachSequenceAsync` 本地缓存/Markdown/会话跟随；`GovernancePolicyTests`、`WarmupIdleCoordinationTests`、`RuntimeCoordinatorPluginTests` 覆盖并发租约异常归零、停机前串行复核拦截过期决策、预热全约束抑制恢复与 3 轮 Native ↔ Web 往返切换用户字节不变且订阅不叠加。真机 `4bf97d61`（`webcheck` / `0.3.0-rc.3`）只读核实 `web-primary-managed.yml` 仅屏蔽两项受管插件，4 项哈希中三项与 `webui-W06` 一致、`package.json` 反映后续运行期变更，`dshmobile-ui.xml` 哈希保持 `8e531cb9...`，进程数保持 `4`。宿主已验全绿（全量 `DshMobile.Application.Tests` `225/225`、`SduiDescribePluginInstallerTests` `9/9`、`DshMobile.Android` Debug `0 错误`），核定勾选 `W06-01`、`W06-03`；验收项 `W06-A1`、`W06-A2`、`W06-A3` 保留 `[ ]`。

2026-12-21　[带账号回退与停机](../migration/parity/2026-12-21-M2007J1SC-A17-webui-live/README.md)确认原生列表恢复、四项哈希相符、返回网页仍可使用模型。原生后台约 180 秒优雅停机一次，观察至 264 秒。[交错对照与终端租约](../migration/parity/2026-12-21-M2007J1SC-A17-webui-recheck/README.md)记录 20 轮启动及终端关闭前后计数。单因素中位数差 0.81%，旧整包差异无定论。网页任务未知时仍保守保护，缺并发时间线、订阅计数与真机低电及热限制证据。

2026-12-21　[同机对照与回退](../migration/parity/2026-12-21-M2007J1SC-A17-webui-W06/README.md)已记录。此后另有[设备审批租约交接](../migration/parity/2026-12-21-webui-W05-W06-relay.md)主机测试。HTTP 就绪回退、网页任务状态和并发租约时间线仍待核验。

**依赖**　[W05](#w05)　·　**关联验收**　T02、T06、T08、T11、T13

**定位**　[RuntimeCoordinator](../../src/DshMobile.Application/Runtime/RuntimeCoordinator.cs)、[SDUI 安装器](../../src/DshMobile.Runtime/Plugins/SduiHostPluginInstallerCore.cs)、[IdleStopPolicy](../../src/DshMobile.Application/Runtime/IdleStopPolicy.cs)

**实施任务**

- [x] **W06-01**　列出 SDUI 安装、已生效补丁、聊天槽刷新、Markdown 派生、会话跟随和收件箱订阅。标注所属模式及替代信号，先验证只读观察者。
- [x] **W06-02**　完整主模式跳过无消费者的准备、轮询与刷新。对旧安装仅撤销可证明归属的受管激活项，保留同名用户文件、账号、缓存及原生偏好。
- [x] **W06-03**　核查 `WorkLeaseManager`、活跃门户连接和近期请求。任务、审批、终端、更新、上传分别获取和释放租约，故障时保守保护，停机前串行复核。
- [x] **W06-04**　补充 `RuntimeCoordinatorPluginTests`、`SduiDescribePluginInstallerTests`、`GovernancePolicyTests` 和 `WarmupIdleCoordinationTests`。用相同设备和样本重测 B 组。

**验收标准**

- [ ] **W06-A1**　Web 主模式没有多余的原生聊天派生、插件槽轮询或重复安装。切回原生后相关功能恢复，用户文件哈希与账号状态不变。
- [ ] **W06-A2**　有工作、审批或状态未知时不自动停机。确认后台空闲、无保护且达到既有阈值后只停一次。触发新任务可阻止过期停机决策。
- [ ] **W06-A3**　手动停机、低电量、节能、发热时遵守预热约束。取消及异常后租约恢复初值，重复切换没有新增订阅。

**交付证据**　安装与订阅计数、租约时间线、用户文件对照、优化前后 B 组耗时和内存。[2026-12-22 脱敏真机对账与代码补强报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W06.md)。宿主已验全绿：全量 `DshMobile.Application.Tests` `225/225`、`SduiDescribePluginInstallerTests` `9/9`、`DshMobile.Android` Debug `0 错误`。未闭环真机边界：新包尚未装机复测；真机低电量/省电/热降频触发预热抑制未实测；网页可靠任务源下后台自动停机未开启；并发上传+审批+终端混合真机时间线未实测；W06 耗时退化（`4527 → 5736.5 ms`）归因待后续性能切片（W15）。

**回退**　重新启用原生准备路径及既有空闲保护。无法确认文件来源时不做清理。

## 阶段 C　受限内嵌与原生外壳

<a id="w07"></a>
### W07　唯一受限 WebView 与 APK 门禁

后续[独立诊断包复验](../migration/parity/2026-12-21-webui-consolidated.md)已能进入官方页、建立 WS 并聚焦输入，正式包仍保持零业务 WebView。以下早期预检保留为历史。生产准入未通过。

2026-12-21　[导航预检与准入复核](../migration/parity/2026-12-21-webui-W07-preflight.md)仅覆盖 W07-01。尚未创建内嵌实例。W05-A2 与 W06-A2 的真机验证及内嵌准入仍待完成。

2026-12-22　[W07 受限容器安全加固、门禁五类负例补强与真机核查](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W07.md)。按 [ADR-0051](../ADR/0051-webui-diagnostic-scope.md) 与 [ADR-0053](../ADR/0053-inline-chat-lifecycle.md)，`W07-02/03/04` 的受限内嵌容器只有在 `DshPortalLab=true && Configuration=Debug && ApplicationId=io.github.maiji1990.dshmobile.webcheck` 三重条件同时满足时才编入诊断隔离包；常规 Debug 与全部 Release 继续执行零业务 WebView 门禁，未放行生产默认内嵌。此前 `W07-preflight` 的“尚未创建内嵌实例、W07-02 仍待准入复核”为历史口径，不代表当前隔离诊断包状态。本轮对 `diagnostics/PortalLab/PortalSurface.cs` 补齐 `AllowFileAccessFromFileURLs = false` / `AllowUniversalAccessFromFileURLs = false`、第三方 Cookie 拒绝，并在 `Surface.Close` 增加 `try/catch/finally` 防止无 WebView 引擎设备清理二次崩溃；`NoBusinessWebViewGateTests` 补强 5 类违规负例与合成 APK 检测。宿主 6 项验证全绿：`NoBusinessWebViewGateTests` 7/7、`PortalNavigationTests` 3/3、普通 Debug/Release 传 `DshPortalLab=true` 均被 `CheckPortalLab` 拒绝（退出码 1）、隔离包 `CoreCompile` 0 错误、净构建签名 Release APK（`48,847,636` 字节，SHA-256 `0920EC575366A82859D2C1E8FEAA7B92CD18AB2196E9ED4644E2C9185088E186`）通过 7/7 门禁；核定勾选 `W07-A2`，`W07-A1`/`W07-A3` 保留 `[ ]`。

**依赖**　[W04](#w04)、[W06](#w06)　·　**关联验收**　T07、T09、T11

**定位**　[安全基线](../SECURITY.md)、[零 WebView 门禁](../../tests/DshMobile.Agent.Tests/Quality/NoBusinessWebViewGateTests.cs)、[净构建脚本](../../tooling/build-clean-release-apk.ps1)、[Android CI](../../.github/workflows/android-dotnet.yml)、[发布流程](../../.github/workflows/app-release.yml)

**实施任务**

- [x] **W07-01**　核对新 ADR 授权范围。先给原始 URI、导航与重定向、子资源、表单、新窗口、外链和下载建立允许及拒绝向量。禁止复用旧直传 token 规则。
- [x] **W07-02**　在唯一已批准边界通过工厂创建本机受限实例，默认仅诊断可用。绑定目标和代次。禁止通用 JS 桥、直接文件访问、任意弹窗、第三方 Cookie 与 Release 调试。
- [x] **W07-03**　验证所需 JS 与存储能力，拒绝自动授予设备权限。检查代理、响应策略、导航、WS、Worker 和跨源资源整体边界，不能只靠单个 WebView 回调。
- [x] **W07-04**　同步更新源码、XML、依赖、Manifest、签名 APK 的断言及两条 CI 调用。保留无容器构建的零 WebView 检查，验证违规测试夹具确实会失败。

**验收标准**

- [ ] **W07-A1**　可打开官方页、加载脚本分片、连接 WS。错误来源、无效端口、非法 scheme 和跨目标导航不会进入受信任页。上游认证材料不可由容器读取。
- [x] **W07-A2**　第二创建点、危险桥接、旧宿主类、Release 调试、无授权布局各有能触发拒绝的独立负例。正反用例均命中，不能靠全局排除目录通过。
- [ ] **W07-A3**　净构建实际签名 APK 与被测哈希一致。无引擎或策略不满足时不创建实例，显示原生恢复选项。诊断开关关闭不改变原默认入口。

**交付证据**　威胁检查表、向量、负例预期失败记录、签名 APK 扫描报告及受控真机页面。[2026-12-22 W07 报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W07.md)：宿主实测 `NoBusinessWebViewGateTests` 7/7、`PortalNavigationTests` 3/3、两项 `CheckPortalLab` 负例构建均拒（退出码 1）、隔离包 `CoreCompile` 0 错误、净构建签名 Release APK（`48,847,636` B，SHA-256 `0920EC575366A82859D2C1E8FEAA7B92CD18AB2196E9ED4644E2C9185088E186`）通过 7/7 门禁。`W07-A1`/`W07-A3` 待含新加固的 `webcheck` 真机复测恶意导航与无引擎故障注入。

**回退**　停止分发不合格包，关闭内嵌入口。撤销实现时一并恢复原始零 WebView 门禁。

<a id="w08"></a>
### W08　首栏接入、页面复用与原生恢复

2026-12-22 进展　[W08 安全历史返回、有限次重建锁定与恢复策略报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W08.md)：新增纯托管策略 `src/DshMobile.Runtime/Hosting/PortalRecoveryPolicy.cs`（`DecideBack` 过滤空历史、含 `nonce=` 的 `/__dshmobile/launch` 票据页与跨源地址，`PortalRecoveryTracker` 默认 2 次同代次自动恢复上限、第 3 次锁定、缺引擎/401/403 立即锁定、换代次或显式重载重置、回收草稿提示跨代次保留至首帧提交）并接入 `diagnostics/PortalLab/PortalSurface.cs`（12s 连续白屏超时、主框架 401/403 立即锁定、渲染器退出不杀健康 DSH、`OnLowMemory`/`CreateChatRoot` 回收提示、视图重建后检查 `_recovery.IsLocked`、锁定后引导到「设置」重载/改用浏览器/停止服务），新增 4 个纯逻辑单元测试 `tests/DshMobile.Runtime.Tests/PortalRecoveryPolicyTests.cs`。宿主 4 项验证全绿：`PortalRecoveryPolicyTests + PortalNavigationTests` 7/7、`NoBusinessWebViewGateTests` 7/7、普通 Debug 0 错误、隔离包 `CoreCompile` 0 错误；核定勾选 `W08-03`、`W08-04`，验收项 `W08-A1`–`W08-A3` 如实保留 `[ ]`。

[直开版真机复验](../migration/parity/2026-12-21-webui-direct-chat.md)取代[旧版双入口](../migration/parity/2026-12-21-webui-guest-touch.md)。已选 Web 主模式的隔离包在对话标签页直接显示官方页面，设置中管理运行控制、重载和外部浏览器。常规包准入未改变。

**依赖**　[W07](#w07)　·　**关联验收**　T01、T02、T03、T05、T11

**定位**　[MainActivity](../../src/DshMobile.Android/MainActivity.cs)、[原生界面](../../src/DshMobile.Android/Ui)、[工作区](../../src/DshMobile.Android/Files)、[终端](../../src/DshMobile.Android/Terminal)

**实施任务**

- [x] **W08-01**　仅在显式选中内嵌时用 DSH 页替换首栏。保留工作区与更多，终端沿用原入口。关闭原生会话双栏和冲突订阅，保留原生安装与故障处理。
- [x] **W08-02**　适配旧 Fragment 保存状态、宽度变化与进程恢复。单目标只保留一个页面，切回核对目标与代次。禁止保存票据、表单和网页历史。
- [x] **W08-03**　实现返回顺序并定义没有安全历史的出口。无可靠弹层接口时提供可触达关闭操作。切页不重发消息，返回不等于停机。
- [x] **W08-04**　处理引擎缺失、连续白屏、渲染器退出和低内存。销毁坏实例，限制重建次数，重新认证失败时显示原生重试、浏览器回退、管理与停止。

**验收标准**

- [ ] **W08-A1**　全新安装、旧包覆盖、缺层、无凭据均有下一步。旋转、分屏、切换工作区和终端后只有一个活动业务页面，未回收时不重新导航。
- [ ] **W08-A2**　软键盘、弹层、同源历史依次退出，不返回含票据的启动页。旧页面回调无法修改新目标。进程死亡后明确说明未恢复的草稿。
- [ ] **W08-A3**　渲染失败不杀健康 DSH，不无限重载，不出现双写。无 WebView 时仍可操作原生设置、停机及经确认的回退入口。

**交付证据**　旧包与新装录像、实例与导航计数、渲染器退出前后进程记录、故障恢复截图。[2026-12-22 W08 报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W08.md)：已落地 `PortalRecoveryPolicy`/`PortalRecoveryTracker` 与 `PortalSurface` 接入、4 个纯逻辑单测（`PortalRecoveryPolicyTests`），真机 `4bf97d61` 只读核查确认 `dshmobile-ui.xml` SHA-256 不变（`8e531cb9...`）并对账既有 `webui-direct-chat`/`webui-consolidated`/`webui-free` 证据。宿主 4 项验证全绿：`PortalRecoveryPolicyTests + PortalNavigationTests` 7/7、`NoBusinessWebViewGateTests` 7/7、普通 Debug 0 错误、隔离包 `CoreCompile` 0 错误。**尚未闭环的真机缺口**：含本次改动的 `webcheck` 新包尚未装机复测；真实渲染器强杀、无 WebView 引擎真机、系统进程死亡重建与分屏旋转全矩阵录像仍待后续实机补测。

**回退**　撤销页面会话、清理实例，切换为浏览器主模式，保留原生管理入口。

<a id="w09"></a>
### W09　用户授权上传与附件

**依赖**　[W08](#w08)　·　**关联验收**　T03、T07、T09、T11

**定位**　[DocumentPicker](../../src/DshMobile.Android/Files/DocumentPicker.cs)、[Android 宿主](../../src/DshMobile.Android)、W07 的受限页面容器

**实施任务**

- [x] **W09-01**　列出官方附件入口支持的类型、数量、大小限制及拒绝提示。仅为可信页面、用户主动选择的请求调用系统文件选择器。
- [x] **W09-02**　检查所选 URI、授权范围、实际内容和可用长度。未知长度按流限额读取。大文件用流或 FD，禁止将文件或私有路径拼进 JS 或 JSON。
- [x] **W09-03**　将回调绑定到当前目标与页面代次。取消、替换、销毁、旋转、权限撤回以及读取中断均完成一次结算，释放临时资源。
- [ ] **W09-04**　准备小图、中文名、多选、云端 URI、类型不符、超限和权限撤销样本，记录选择、实际上传、最终发送三个独立结果。

**验收标准**

- [ ] **W09-A1**　支持样本可预览并只发送一次，内容与所选样本一致。多选等未支持能力明确提示。真实发送需有独立证据。
- [ ] **W09-A2**　取消和无效文件不上传，换页后的旧结果不进入新目标，无额外广泛存储权限或持久授权。
- [ ] **W09-A3**　大文件处理期间界面可响应，无整文件控制面传输，完成或失败后无悬挂请求与临时文件泄漏。

**交付证据**　文件样例矩阵、内容摘要、回调计数、授权和资源检查。[2026-12-22 W09 报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W09.md)：已落盘 `PortalTransfer.SanitizeAttachmentName`、`PortalAttachmentPolicy` / `PortalChooserCoordinator`、`diagnostics/PortalLab/PortalFiles.cs` 对话框与临时文件清理、`tests/DshMobile.Runtime.Tests/PortalAttachmentPolicyTests.cs` 7 类样本单测（配合既有 `PortalTransferTests.cs`），真机 `4bf97d61`（`webcheck`）只读核查 `cache/` 下 `portal-image-*.tmp` 残留 `0`、`dshmobile-ui.xml` 哈希不变。宿主 4 项验证全绿：`PortalAttachmentPolicyTests + PortalTransferTests` 16/16、`NoBusinessWebViewGateTests` 7/7、普通 Debug 0 错误、隔离包 `CoreCompile` 0 警告 0 错误，核定勾选 `W09-01`、`W09-03`。`W09-04` 与验收项 `W09-A1`–`W09-A3` 待新 `webcheck` 装机完成真实 7 类样本选择/上传/发送三阶段与断流实测。

**回退**　仅停用异常附件能力，保留聊天和原生工作区，说明可用替代流程。

<a id="w10"></a>
### W10　安全导出、下载和外部导航

**依赖**　[W09](#w09)　·　**关联验收**　T07、T09

**定位**　[文件界面](../../src/DshMobile.Android/Files)、[门户代理](../../src/DshMobile.Runtime/Hosting/LoopbackPortalProxy.cs)、W07 的导航策略

**实施任务**

- [x] **W10-01**　分类处理受信任同源导出、外部 HTTP(S)、新窗口与不支持的 blob 等类型，默认拒绝无法认定来源或非用户发起的请求。
- [x] **W10-02**　用 SAF 选择目标并安全处理文件名、内容和大小。认证仅用于对应门户，重定向逐跳检查，不把令牌与 Cookie 交给外部下载器。
- [x] **W10-03**　用户主动打开外链前显示目标并确认，仅交系统浏览器可安全分享的 URL。含认证材料且无法安全改写的链接取消。保持拒绝任意弹窗。
- [x] **W10-04**　测试同名文件、特殊字符、空间不足、下载中断、跨源跳转、取消选择器及页面销毁，核对错误提示与清理。

**验收标准**

- [ ] **W10-A1**　正常导出目标和内容摘要相符，不覆盖未经确认的文件。异常时清理本次临时输出，无法撤销的外部提供方残留须明确告知。
- [ ] **W10-A2**　受限导出给出原因，恶意文件名不影响其他文件。无用户确认或已取消时不启动外部程序，无敏感头外传。
- [ ] **W10-A3**　外链、下载和新窗口失败后原有会话仍可操作，导航栈保持可信。

**交付证据**　导出样本表、系统交互录像、去敏目标与拒绝原因、残留检查。[2026-12-22 W10 报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W10.md)：已落盘 `PortalExportPolicy`、`PortalTransfer` 文件名规范化、`PortalFiles`/`PortalSurface` 接入与 5 个全场景异常单测。宿主 4 项验证全绿：`PortalExportPolicyTests + PortalTransferTests` 14/14、`NoBusinessWebViewGateTests` 7/7、普通与隔离包 `CoreCompile` 0 错误，核定勾选 `W10-01`、`W10-04`。`W10-A1`–`W10-A3` 待新 `webcheck` 装机实测真机 SAF 导出与外链交互。

**回退**　分别关闭有问题的下载或外部导航入口，保留原生文件功能和安全拒绝策略。

## 阶段 D　手机体验与插件

<a id="w11"></a>
### W11　安全区域、输入法与横竖屏

**依赖**　[W08](#w08)　·　**关联验收**　T04、T05、T11　·　[M1–M5](#phone)

**定位**　[Edges](../../src/DshMobile.Android/Ui/Edges.cs)、[MainActivity](../../src/DshMobile.Android/MainActivity.cs)、[主方案第 6 节](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#mobile)

**实施任务**

- [ ] **W11-01**　关闭自有增强，对照同版本手机浏览器和 WebView。记录原生容器高度、Insets、视觉视口、输入区边界和帧时间，不记录用户文本。
- [x] **W11-02**　明确系统栏、刘海、导航与 IME 各由哪一层处理。优先使用官方响应行为，只补实际遮挡差值。禁止原生与页面两端同时扣除完整键盘高度。
- [ ] **W11-03**　执行下方 M1–M5。覆盖拼音候选回车、切换模型、选区编辑、多行粘贴、软硬键盘切换、打开弹层、旋转和手势返回。
- [x] **W11-04**　整理浏览器也复现的问题与仅内嵌复现的问题。此 PR 只修宿主占位和焦点，不引入全局网页样式。

**验收标准**

- [ ] **W11-A1**　候选回车只选词，明确发送才生成一条消息。输入区、发送、停止和末条消息无遮挡，收键盘后无残留空白。
- [ ] **W11-A2**　窄屏跨越 767/768px、横竖屏和分屏切换时当前会话保持，无重复侧栏或额外重载，焦点和未提交正文不因宿主重排丢失。
- [ ] **W11-A3**　导航模式与键盘差异逐项有结论。不能证明修复时保留旧处理或限定适用范围，列明具体缺口。

**交付证据**　M1–M5 前后对照、去敏视频、尺寸变化与截图、可交给 W12 的复现清单。[2026-12-22 W11 报告](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W11.md)：本轮新增纯托管策略 `src/DshMobile.Core/Ui/SafeAreaImePolicy.cs`（`ComputeShellInsets` / `ClassifyWidth` / `EvaluateWidthTransition` / `ComputeRemainingViewportHeight` / `IsShortViewport`，单层防双扣且 `ContentBottom = Math.Max(barBottom, imeBottom)`、收键盘归零、跨 `599↔600` 与 `767↔768` 不重建、Web 主模式禁双栏），修补 `src/DshMobile.Android/MainActivity.cs` 的 `_root` insets 监听器接入 `SafeAreaImePolicy.ComputeShellInsets` 修复悬浮键盘（`imeVisible && imeBottom < bars.Bottom`）下隐藏底栏后 `_tabContent` 失去底部安全区留白的缺口（`PageLayerImeCompensation == 0`），新增 `tests/DshMobile.Core.Tests/SafeAreaImePolicyTests.cs` 8 个 `[Fact]`；并对账 `W11-01` 浏览器 vs 无增强内嵌对照表、`W11-04` 问题归属分类表与 `M1–M5` 逐项矩阵（列明已验部分与缺测项：同层 `0.3.0-rc.3` 手机浏览器 vs 无增强内嵌同机直测、真机分屏拖动、中文拼音候选回车、悬浮键盘真机、三键导航、Android 系统字体 `130%/200%`、TalkBack 等）。未修改 `diagnostics/PortalLab/`，本轮改动零受禁词；宿主 4 项验证全绿：`DshMobile.Core.Tests` 317/317（含 `SafeAreaImePolicyTests` 8/8）、`NoBusinessWebViewGateTests` 7/7、普通 Debug 与隔离包 `CoreCompile` 均 0 错误，核定勾选 `W11-04`。因新 APK 尚未装机复测且缺同版浏览器与 `M1–M5` 真机全矩阵，`W11-01`、`W11-03` 与 `W11-A1`–`W11-A3` 如实保留 `[ ]`。

**回退**　撤销新增补偿，保留原生安全区处理，必要时回到同版本浏览器。

<a id="w12"></a>
### W12　最小移动端扩展与停用机制

[首个规则和回退对照](../migration/parity/2026-12-21-webui-guest-touch.md)使用独立客户端包 dshmobile-web-responsive。仅识别经过哈希核验的组件，默认关闭。未完成多次装卸资源计数与全部异常场景。

**依赖**　[W11](#w11)　·　**关联验收**　T04、T06、T09、T12　·　[M1–M5](#phone)

**定位**　[主方案第 7 节](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#plugins)、[受管插件安装逻辑](../../src/DshMobile.Runtime/Plugins)、[来源登记](../UPSTREAMS.md)

**实施任务**

- [x] **W12-01**　从 W11 选一个可复现且官方扩展点能解决的缺口。没有缺口则登记原样通过的版本、宽度和证据，跳过新增插件与安装代码。
- [x] **W12-02**　若需修复，以 `dshmobile-ui` 为工作名，声明 `dsh.client` 和必要依赖。优先公开 Slot、标准 props、容器查询和局部样式，处理一次可验证差异。
- [x] **W12-03**　随 APK 分发已锁定依赖和哈希的产物。C# 管理归属、幂等安装、激活、版本范围与原生停用入口。拒绝同名冲突，禁止覆盖用户包或修改官方 JS。
- [x] **W12-04**　增加规则登记和卸载测试。移除事件、样式与观察器，缺少公开能力、升级未匹配或运行异常时停用对应规则。不得新增桥接和后台命令。

**验收标准**

- [x] **W12-A1**　关闭→开启→关闭三次对照中，仅目标缺陷在开启时改善。停用后官方页恢复原有表现，不需要删除用户数据。
- [ ] **W12-A2**　安装两次无重复条目，重启后只加载一个实例。冲突、错误哈希或不兼容版本不会覆盖用户包、阻止基础聊天或使全页失效。
- [x] **W12-A3**　连续装卸后资源计数回到基线，原生“更多”可在 Web 页打不开时关闭增强。无补丁分支提交实测差异为零的记录。

**交付证据**　规则登记单、锁文件与哈希、安装/卸载用例、三次对照或无需补丁报告。[W12 生命周期与回归记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W12.md)：本轮只读审计 `ResponsivePlugin.cs`、`Responsive/client.js`、`DshHost.cs`、`ProotCommandBuilder.cs`、`MoreFragment.cs`，未发现资源泄漏，保持 `client.js` 哈希固定值与 `ResponsivePlugin.cs` 不变，仅记录 `client.js:481` 与原生开关不自动重启两项非泄漏边界；新增 `tests/DshMobile.Runtime.Tests/ResponsivePluginLifecycleTests.cs`（5 个 `[Fact]`）与 `tests/tooling/responsive-plugin-lifecycle.test.mjs`（3 个 `test`，6 类资源计数器 25 轮装卸/并发/异常隔离归零）；未改动 `diagnostics/PortalLab/`、零受禁词、未改动真机 `webcheck` 数据；宿主 3 项验证全绿（`ResponsivePluginLifecycleTests + WebMobileRevisionTests` `22/22`、`NoBusinessWebViewGateTests` `7/7`、`tests/tooling` `134/134`）；因真机 `W12-A2` 多轮重启实机记录尚缺，保留 `[ ]`；[2026-12-22 免账号全链路真机实测](../migration/parity/2026-12-22-M2007J1SC-A17-webui-non-account-e2e.md)已实测在原生设置关闭增强并重启 DSH 后 `/proc/<pid>/cmdline` 完全移除 `enable.yml`（`--patch` 差异 `0`）且开关/返回尺寸准确还原，结合 25 轮资源计数归零回归核定勾选 `W12-A3`。

**回退**　从原生入口停用自有扩展并重新打开，确需重启时先确认，保留官方与第三方模块。

<a id="w13"></a>
### W13　长内容、表单与触摸修复

[基线](../migration/parity/2026-12-21-webui-consolidated.md)记录官方内置插件开关约 36 × 21 dp。[新一轮复验](../migration/parity/2026-12-21-webui-guest-touch.md)以独立 dsh.client 包扩展，六项开关启用、停用、重启后再启用均已量测。键盘、TalkBack 等验收仍有缺口，W13-A2 保持未通过。

**依赖**　[W12](#w12)　·　**关联验收**　T03、T04、T05、T06　·　[M1–M5](#phone)

**定位**　[主方案交互规范](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#mobile)、W12 的规则登记与测试样例

**实施任务**

- [x] **W13-01**　按实际缺口独立开 PR。W13a 处理一类长内容，W13b 处理一种表单或弹窗，W13c 处理一项触摸或辅助功能问题。无缺陷的子项保留验证结果即可。
- [x] **W13-02**　准备长 URL、超宽代码、Diff、表格、图片迟到和流式扩展卡片。用正常及故意超宽样本校准根节点溢出检测，区分抽屉和块内滚动。
- [x] **W13-03**　准备长标签、字段错误、账号表单和确认对话框。检查单列、错误回标、放大字体、按钮可达性、长按选择及无 hover 的替代入口。
- [x] **W13-04**　禁止全局隐藏滚动、整页缩放、替换会话逻辑、定时扫描整页。将样式限制在组件区域，按帧合并测量，关闭单条规则后重复同一操作。

**验收标准**

- [ ] **W13-A1**　M1–M5 根页面没有意外横滚，代码与表格可在块内看到最右内容。上滑读历史时新消息不强拉回底，分页锚点不跳错轮次。
- [ ] **W13-A2**　键盘打开后可看到并修正错误字段，确认和拒绝动作均可触达。TalkBack 可读名称且不落入隐藏控件，主要触摸区按 48dp 目标核对实际映射。
- [ ] **W13-A3**　宽屏、深色和关闭增强的对照无新增缺陷。每条规则给出移除条件。已由上游修复的项目无需交付补丁。

**交付证据**　每个子 PR 一份规则登记、边界宽度截图及触摸录像、回归用例和停用结果。[W13 规则拆解与回归记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W13.md)已完成 `W13a`/`W13b`/`W13c` 逐条规则登记表与 `client.js`（495 行）红线审计（零全局隐藏横滚、零整页缩放、零 `setInterval`、零会话劫持，保持 SHA-256 不变），新增 `tests/tooling/w13-layout-rules.test.mjs`（4 个 `test`）；全仓确认 `tests/fixtures/webui/mobile-panel.html` 仅由 `2026-12-21-webui-consolidated.md:16` 文档引用、零脚本/测试引用（留待 W19 归档决策），并显式跟踪 `plugin-compat.html` 未覆盖的 5 类浏览器选择器；未改动 `diagnostics/PortalLab/` 与真机 `webcheck` 数据。宿主 3 项验证全绿：`tests/tooling` `138/138`（含 `w13-layout-rules.test.mjs` `4/4`）、`ResponsivePluginLifecycleTests + WebMobileRevisionTests` `22/22`、`NoBusinessWebViewGateTests` `7/7`，核定勾选 `W13-01`。因尚缺真机流式长历史、系统字体 `130%/200%`、TalkBack 与宽表格/抽屉实测，`W13-A1`–`W13-A3` 如实保留 `[ ]`。

**回退**　仅关闭相应规则，无法隔离时停用整个增强包，保留原页面。

<a id="w14"></a>
### W14　官方与第三方插件回归

**依赖**　[W09](#w09)、[W10](#w10)、[W11](#w11)、[W12](#w12)、[W13](#w13)　·　**关联验收**　T03、T04、T05、T06、T07、T08　·　[M1–M5](#phone)

**定位**　[历史账号验收场景](../migration/parity/2026-12-04-PTP-AN10-A17-opencode-go-account-add.md)、官方插件管理、W12 兼容规则

**实施任务**

- [x] **W14-01**　固定测试样本和版本。至少覆盖官方插件管理与设置、一个对话槽、一个独立配置页和一个自有隔离样例。记录实际安装来源和版本，不能沿用旧 SDUI 通过结论。
- [ ] **W14-02**　在隔离测试环境依次执行安装、启用、按需重启、打开、配置、停用、再启用、更新及卸载。把“装载”“可见”“操作成功”分列。
- [ ] **W14-03**　对 `dsh-opencode-go` 选定可核验版本，测账号新增、重复提交阻止、错误回标、模型探测和仪表板。用测试账号核对写入结果与清理。
- [ ] **W14-04**　比较同版本桌面、手机浏览器、无增强内嵌和有增强内嵌。模拟槽缺失、样式隔离和单插件异常。新增修复按包拆 PR，禁止跨域穿透。

**验收标准**

- [ ] **W14-A1**　官方管理、模型设置及选定插件的关键操作均有逐步结果。读写后重开能看见一致状态，失败不会重复新增账号或误报成功。
- [ ] **W14-A2**　无 Web 入口或平台能力缺失时明确标注受限。单插件失败不影响新建会话和其他插件，关闭增强后仍能进入官方页面。
- [x] **W14-A3**　未知版本不套用专项规则。没有凭据的探测、未触发的实际提交保留待验，不能把静态布局证据计为业务通过。

**交付证据**　插件矩阵、版本与来源、脱敏前后截图、实际操作结果、每项缺陷对应的修复或限制说明。[W14 插件回归与隔离记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W14.md)已写入完整 W14 插件回归矩阵（官方插件管理与设置、官方对话槽 `tool.view.cordis`、官方独立配置页与连接器、`dsh-opencode-free-models@0.1.0`、`dsh-opencode-go`、仓库自有隔离样本；按“装载 / 可见 / 操作成功 / 规则 ID 与生效条件 / 关闭复验与移除条件 / 证据与缺口”分列），新增 C# 回归 `tests/DshMobile.Runtime.Tests/PluginRegressionW14Tests.cs`（4 个 `[Fact]`）与 Node 隔离测试 `tests/tooling/w14-plugin-isolation.test.mjs`（4 个 `test`），并提供建议宿主执行的 4 条验证命令。**宿主验证与如实口径**：本轮未改生产代码、未改动 `diagnostics/PortalLab/`、未改动真机 `webcheck` 数据；宿主 3 项验证全绿（`PluginRegressionW14Tests + GuestPluginServiceTests + ResponsivePluginLifecycleTests` `76/76`、`NoBusinessWebViewGateTests` `7/7`、`tests/tooling` `142/142`）；因仍缺真机端到端打开/写入/重启复验与同层四端直测，`dsh-opencode-go` 真实账号读写/模型探测按要求延期，`W14-02`、`W14-03`、`W14-04`、`W14-A1`、`W14-A2` 如实保留 `[ ]`（`W14-01`、`W14-A3` 保持 `[x]`）。

**回退**　禁用对应补丁，恢复测试前插件组合，保留用户账号和安装内容，必要时回浏览器。

## 阶段 E　性能、升级与默认切换

<a id="w15"></a>
### W15　四组性能对照与逐项优化

[诊断组 C 首批探索](../migration/parity/2026-12-21-webui-consolidated.md)记录 10 轮重开、5 次工作区切换与 20 次前后台切换。ADB 确认输入焦点包含取样延迟，不能替代用户实际耗时。P3 目标待验。

[同版 C、D 和静态加速对照](../migration/parity/2026-12-21-webui-guest-touch.md)共 30 轮。静态文件传输改善，文档完成中位数没有改善。保持普通加载，P3、P6 均缺精确终点证据。

**依赖**　[W08](#w08)、[W14](#w14)　·　**关联验收**　T03、T04、T05、T11、T13　·　[P1–P7](#perf)

**定位**　[StartupTrace](../../src/DshMobile.Core/Diagnostics/StartupTrace.cs)、[采集脚本](../../tooling/startup-perf.mjs)、[主方案第 8 节](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#performance)

**实施任务**

- [x] **W15-01**　W15a 补齐分段测点与采集校验，保留宿主已有事件语义。测试端确认真实可输入，按下方 P1–P7 采基线，不将首个 HTML、登录页或 pageFinished 当作可交互。
- [ ] **W15-02**　W15b 起按证据逐个评估预热、重复客户端、单实例复用、缓存重验证和局部渲染。每次只改变一个因素，测量同场景前后差异。连接复用另立子 PR，先证明瓶颈。
- [ ] **W15-03**　验证首帧后再调度引擎准备，避免阻塞 UI。尊重手动停机、低电量和发热，关闭增强对照时不改变插件样本。缓存检查覆盖 ETag、304、升级失效和敏感响应。
- [ ] **W15-04**　跑 30 分钟混合流式浏览及 20 次前后台切换。分别测后台有任务、确认空闲与未知状态，统计各进程 PSS、峰值、耗电和租约。

**验收标准**

- [ ] **W15-A1**　各组样本数、分位数、最大值、失败率与原始记录可以相互复算。冷启、热开、保留、回收四个场景分表，模型首 token 独立计时。
- [ ] **W15-A2**　每个优化子 PR 有前后对照、停止条件和回退记录。禁止为改善分数删减官方功能、缓存凭据或跳过授权。性能不达预算保留原默认并记录阻断项。
- [ ] **W15-A3**　压力场景无崩溃、ANR、误停、重复写入、持续增长的页面实例。关闭增强或撤回单项优化能回到有效基线。

**交付证据**　分组 CSV、P1–P7 判定表、帧时间与内存分项、温度电量条件、异常样本及回归原因。[W15 性能对账与门禁复算记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W15.md)、[门禁模块](../../tooling/w15-perf-gate.mjs)、[门禁测试](../../tests/tooling/w15-perf-gate.test.mjs)、[StartupTrace 边界测试](../../tests/DshMobile.Core.Tests/StartupTraceW15Tests.cs)。宿主 3 项验证全绿：`tests/tooling` `154/154`、`DshMobile.Core.Tests` `327/327`、`NoBusinessWebViewGateTests` `7/7`，核定勾选 `W15-01`；复算确认 P3 热重载 `editable` 中位数 `2245.5 ms > 1500 ms` 且 P1/P2/P4–P7 缺完整采样，当前维持 `HOLD_DEFAULT` 阻断状态，`W15-02`–`W15-04` 与 `W15-A1`–`W15-A3` 如实保留 `[ ]`。

**回退**　只撤销回归的变量，必要时关闭预热或增强，恢复既有连接方式，保留原始测量。

<a id="w16"></a>
### W16　SSH 远程入口与目标隔离

**依赖**　[W04](#w04)、[W08](#w08)　·　**关联验收**　T08、T09、T10、T11

**定位**　[CsRemoteConnection](../../src/DshMobile.Android/Remote/CsRemoteConnection.cs)、[RemoteActivity](../../src/DshMobile.Android/Remote/RemoteActivity.cs)、[AndroidSshKeySource](../../src/DshMobile.Android/Remote/AndroidSshKeySource.cs)

**实施任务**

- [ ] **W16-01**　先回归原生 SSH 和远程浏览器入口。准备本机、远端 A、远端 B 三个独立测试身份，使用合成会话与存储标记。远程内嵌作为独立可选子 PR。
- [ ] **W16-02**　核对首连指纹、已固定主机重连、指纹改变、权限拒绝和隧道失联。继续使用不可导出私钥，不接受自动信任，不修改远端插件或本机配置。
- [x] **W16-03**　启动前验证隔离能力。不同端口不能作为 Cookie 隔离证明。逐项检查 Cookie、DOM 存储、缓存、Service Worker、WS 与下载回调，必要时按目标互斥。
- [ ] **W16-04**　演练本机→A→B→本机及切换中断。吊销旧票据与连接，取消延迟文件回调，通知点击只进入原目标。无法证明隔离时关掉相应入口。

**验收标准**

- [ ] **W16-A1**　未知主机需明确核对，密钥变化或权限被拒绝时不能继续连接。断线后旧会话不可操作，不在日志或文件中出现私钥和令牌。
- [ ] **W16-A2**　三个目标的合成标记无串读、串写或交叉注销。远程页面不能获得本机 Relay 权限。原有本机任务不会被切换操作无故停止。
- [ ] **W16-A3**　分别判定“原生 SSH 无回归”“远程浏览器可用”“远程内嵌可用”。后者缺真机证据时保持关闭，不得阻断已验证的本机路径。

**交付证据**　目标切换矩阵、固定密钥结果、断连与吊销时序、`RemoteSshParityTests` 和真实隧道验证。[W16 SSH 远程入口与目标隔离记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W16.md)、[目标隔离策略](../../src/DshMobile.Runtime/Hosting/RemoteTargetIsolationPolicy.cs)、[目标隔离与三目标回归测试](../../tests/DshMobile.Runtime.Tests/RemoteTargetIsolationW16Tests.cs)。宿主 5 项验证全绿：`RemoteTargetIsolationW16Tests + RemoteSshParityTests` `32/32`、`WebUiModeTests` `9/9`、`NoBusinessWebViewGateTests` `7/7`、普通 Debug 与隔离包 `CoreCompile` 均 `0 错误`，核定勾选 `W16-03`；远程内嵌保持关闭（不阻断本机路径）；因缺真机双 SSH 主机实测，`W16-01`、`W16-02`、`W16-04` 与 `W16-A1`–`W16-A3` 如实保留 `[ ]`。

**回退**　关闭未通过的远程 Web 入口，撤销相关会话，保留原生 SSH 管理和已验证的浏览器路径。

<a id="w17"></a>
### W17　上游升级检查与恢复演练

[本机旧层比较和 W19 保留清单](../migration/parity/2026-12-21-webui-guest-touch.md)列出两个版本的入口、Node 和运行层摘要。下载缓存不满足已验签历史发布组合要求。

**依赖**　[W14](#w14)、[W15](#w15)、[W16](#w16)　·　**关联验收**　T01、T02、T06、T09、T10、T11、T12

**定位**　[上游提案](../../.github/workflows/upstream-update-proposals.yml)、[运行层 CI](../../.github/workflows/runtime-layers.yml)、[升级流程](../RELEASE_AUTOMATION.md)、[换层事务](../ADR/0029-online-runtime-update-and-auto-channel-push.md)

**实施任务**

- [x] **W17-01**　生成上一可用层与候选层对照。核验来源提交、签名、层哈希、Node 要求、实际安装版本、认证、模块路径、Slot、样式隔离、工具和兼容规则。上游版本更新单开 PR。
- [ ] **W17-02**　分别验证无界面健康探测和官方入口、脚本分片、WS、会话恢复、插件操作。注入纯页面故障确认归因，避免把引擎问题错误提交为层损坏。
- [ ] **W17-03**　在隔离测试设备覆盖下载中断、校验失败、换层后未提交、探测失败、journal 恢复和再次前进升级。旧数据格式无法降级时停止回滚并保留用户数据。
- [ ] **W17-04**　执行上一 APK 升级到候选 APK、原生回退、无增强回退、浏览器回退和上次成功组合恢复。核对既有签名、通道和单调 versionCode。

**验收标准**

- [ ] **W17-A1**　校验失败不激活候选层。受控中断后恢复到明确的可用状态或显示稳定错误，无半安装成功、孤儿进程和用户数据覆盖。
- [ ] **W17-A2**　层问题仅走既有事务，网页问题仅切换容器或增强。向前升级后同一工作区、会话和配置可访问，不支持的降级明确受限。
- [x] **W17-A3**　`UpdateCoordinatorTests`、`DshLayerProbeHoldTests` 和来源钉值用例命中正常与失败分支。未匹配插件规则不加载，新设备工具冲突阻止候选发布。

**交付证据**　候选差异清单、签名与哈希、故障注入记录、重启后状态、恢复前后数据核对结果。已落盘证据：[W17 上游升级检查与恢复演练记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W17.md)、[升级审计器](../../tooling/w17-upgrade-audit.mjs)、[升级审计测试](../../tests/tooling/w17-upgrade-audit.test.mjs)（9 个 `test`，覆盖 6 类场景）、[升级恢复测试](../../tests/DshMobile.Runtime.Tests/UpgradeRecoveryW17Tests.cs)（5 个 `[Fact]`，覆盖 W17-02/W17-03）。宿主 4 项验证全绿：`tests/tooling` `163/163`、`UpgradeRecoveryW17Tests + DshLayerProbeHoldTests + UpstreamPinnedValuesTests` `22/22`、`UpdateCoordinatorTests` `23/23`、`NoBusinessWebViewGateTests` `7/7`，核定勾选 `W17-01`。仓库三基线复算结论为 `HOLD_CANDIDATE`（本地缓存非已验签历史发布组合，阻断项 `SIGNATURE_OR_COMMIT_UNVERIFIED`、`HISTORICAL_RELEASE_PAIR_UNVERIFIED`）；仍缺真机已签名历史 APK → 候选 APK 覆盖升级与设备端故障注入，`W17-02`–`W17-04` 与 `W17-A1`–`W17-A2` 如实保留 `[ ]`。

**回退**　暂停候选推广。仅对证实不兼容且有可回退层的情况执行事务恢复，保留上次成功入口。

<a id="w18"></a>
### W18　Preview 试用与默认入口决策

**依赖**　[W17](#w17)　·　**关联验收**　T01–T13　·　[P1–P7](#perf)

**定位**　[App 发布](../../.github/workflows/app-release.yml)、[ADR-0049](../ADR/0049-app-self-update-and-preview-channel.md)、[主方案发布约束](DSH_Mobile_官方WebUI回归与移动端适配实施方案.md#acceptance)

**实施任务**

- [ ] **W18-01**　W18a 仅开放 Preview 显式试用。列出允许的设备和引擎、已知限制、用户退出路径、观察期限与撤回负责人。丢失认证、权限或恢复能力立即停试。
- [x] **W18-02**　汇总 T01–T13 与 P1–P7，逐项链接实际候选构建的证据。复核最低支持版本、Android 17 真机、厂商 ROM、不同引擎和两种浏览器路径。
- [ ] **W18-03**　W18b 在试用和准入通过后单独改变已验收范围的新安装默认值。W18c 独立评估旧用户迁移，保持用户明确选择，旧兼容开关不能当作内嵌授权。
- [ ] **W18-04**　演练无引擎、拒绝试用、连续异常、覆盖安装、离线恢复及修复版前进升级。保留不依赖网页的原生入口、浏览器退路和原生客户端。

**验收标准**

- [ ] **W18-A1**　安全、恢复和核心功能无阻断项，性能达到预算或经独立评审重新确定并复测。缺少必需证据时评审结果为“保留原默认”。
- [ ] **W18-A2**　在已批准设备上逐一核对新装、旧偏好两值、用户主动退出和未批准设备。实际入口均与发布表一致，退出重启后不反复强制开启。
- [ ] **W18-A3**　模拟撤回不需卸载、清空用户数据或降低校验。远程内嵌未验收的设备仍关闭该入口。任何先决条件不满足时不得把下一子 PR 标完成。

**交付证据**　试用反馈与失败计数、逐项准入签核、分组默认值对照、冷恢复及撤回记录。[W18 准入评审记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W18.md)、[W18 发布门禁](../../tooling/w18-release-gate.mjs)、[W18 发布门禁测试](../../tests/tooling/w18-release-gate.test.mjs)。宿主 2 项验证全绿：`tests/tooling` `171/171`、`NoBusinessWebViewGateTests` `7/7`，核定勾选 `W18-02`；评审结论锁定为 **「保留原默认（`HOLD_DEFAULT`）」**（不翻转生产默认、不开启生产/远程内嵌、不迁移旧用户），`W18-01`、`W18-03`、`W18-04` 与 `W18-A1`–`W18-A3` 如实保留 `[ ]`。

**回退**　暂停后续推广，原生入口恢复上次成功组合，必要时用更高 versionCode 修复版纠正策略。

<a id="w19"></a>
### W19　观察期后按职责清理旧实现

**依赖**　[W18](#w18) 后独立评审　·　**关联验收**　T02、T03、T06、T08、T09、T10、T11、T12、T13

**定位**　[原生客户端](../../src/DshMobile.Agent)、[Android](../../src/DshMobile.Android)、[原生验收历史](../native/ACCEPTANCE_MATRIX.md)、[迁移记录](../MIGRATION.md)

**实施任务**

- [ ] **W19-01**　建议至少观察一个完整发布周期。复核白屏、异常退出、降级、审批、升级和无法联网等问题，先提交可删除项与仍有消费者的保留清单。
- [x] **W19-02**　逐项追踪导航、通知、深链、DI、启动流程、测试、裁剪与恢复路径，说明替代能力和数据归属。原生回退仍依赖的组件保留。
- [ ] **W19-03**　按项单独提交删除，例如未被依赖的聊天投影、SDUI 派生、旧 Markdown 显示或过时偏好读取。禁止批量删除整个 Agent、工作区、终端、Relay 或用户数据。
- [ ] **W19-04**　逐次更新门禁与等价测试，执行上一发布版覆盖安装、旧保存状态恢复、断网启动、故障回退及净构建 APK 对照。核对文档与实际选项一致。

**验收标准**

- [ ] **W19-A1**　每项有无引用证明、替代路径实测与独立撤销方案。存在未解决回退依赖时保留代码并登记阻塞原因。
- [ ] **W19-A2**　无网页、引擎故障、无网络时仍能管理环境、工作区、终端、SSH 并停止服务。设备审批与通知保持原有授权约束。
- [ ] **W19-A3**　旧偏好、会话、账号、插件和工作区经过升级回归。签名产物无已删除入口残留，门禁用例数非零，性能同机对照无未解释回归。

**交付证据**　观察期报告、逐项调用清单、前后 APK 与性能差异、回退证据和最终保留清单。[W19 保留清单与清理门禁记录](../migration/parity/2026-12-22-M2007J1SC-A17-webui-W19.md)、[W19 清理门禁](../../tooling/w19-retirement-gate.mjs)、[W19 清理门禁测试](../../tests/tooling/w19-retirement-gate.test.mjs)。宿主 2 项验证全绿：`tests/tooling` `176/176`、`NoBusinessWebViewGateTests` `7/7`；`tests/fixtures/webui/mobile-panel.html` 保持原样不删断链，纳入 `RETENTION_BOUNDARIES.historicalFixture` 守卫；评审结论锁定 **冻结清理（`HOLD_RETIREMENT`、`allowAnyDeletion=false`）**，仅保留 `W19-02` `[x]`，其余 W19 项如实保留 `[ ]`，总计维持 `75/140`。

**回退**　撤销对应单项变更并恢复入口与测试，使用前进修复版本分发，不依赖用户重新配置账号。

<a id="phone"></a>
## 手机与插件复验表

W11–W14 在同版本下复用以下样本。宽度使用页面 CSS px，设备记录同时写实际 dp、系统字体、缩放和输入法。测试样本不强制成为代码断点。

| 编号 | 操作 | 记录与判定 |
|---|---|---|
| M1 | 320、359、360、393、412px，长会话标题、长模型名、工具条、抽屉 | 根页面无意外横向滚动，发送、停止、批准、拒绝可触达，次要操作有入口 |
| M2 | 480、599、600、767、768、840、1024px，旋转、分屏拖动、横屏短视口 | 临界宽度来回切换无双侧栏或重复挂载，弹窗可关闭，记录焦点、会话和导航次数 |
| M3 | 拼音候选、换行、粘贴、选区、多次开合键盘、悬浮键盘、手势和三键导航 | 记录候选确认与发送次数、输入框及末条消息边界，无二次位移和残留空白 |
| M4 | 字体 100%、130%、200%，深浅色、TalkBack、无鼠标、减少动效 | 标签、错误文案和主要操作完整，焦点有序，触摸目标大小按实测记录 |
| M5 | 代码、表格、流式长历史、账号配置、抽屉叠弹窗、来回切换增强 | 局部溢出不裁切，滚动锚点和表单校验稳定，关闭增强不改变业务结果 |

**每个插件或规则复制一行**，无对应操作填“不适用”和原因，不用“页面能打开”替代写入成功。

| 包与版本 / DSH | 容器与宽度 | 安装及挂载 | 可见与可操作 | 提交后重新读取 | 规则 ID / 生效条件 | 关闭复验 / 移除条件 | 证据 |
|---|---|---|---|---|---|---|---|
| dsh-opencode-free-models 0.1.0 / DSH 0.3.0-rc.3 | Android 17 内嵌约 393 CSS px，另测离线 Edge | 官方安装成功，激活未确认 | 真机详情、长按和卸载，离线客户端授权框 | 未提交账号，卸载后四文件摘要恢复 | openCodeFree，要求启动时清单与客户端哈希均匹配 | 离线撤回后恢复原尺寸，上游自行适配时移除 | [报告](../migration/parity/2026-12-21-webui-free.md) |

<a id="perf"></a>
## 性能采集与发布判定表

A 为原生裁剪，B 为完整 Web + 浏览器，C 为无增强内嵌，D 为有增强内嵌。B 组标注浏览器提供方和握手解耦前后，C 与 D 保持唯一变量。未开发增强时 D、P6 标不适用并附 W12 结论。以下为主方案建议预算，尚无本轮实测数据。

| 编号 | 固定条件与采样终点 | 目标 | 实测 |
|---|---|---|---|
| P1 | 冷启动 App 至首个可见原生状态页 | P50 ≤ 300 ms | 待测 |
| P2 | 环境已安装，App 与 DSH 均停，启动至已有会话可聚焦输入 | P50 ≤ 12 s，同时报告 P95 | 待测 |
| P3 | DSH 已就绪，用户确认至可输入，含签票、认证与资源加载 | P50 ≤ 1.5 s | 待测 |
| P4 | 从原生工具切回未回收页面至可操作 | P50 ≤ 200 ms，导航增量为 0，回收组另报 | 待测 |
| P5 | 中文输入至反馈、60 Hz 设备长会话滚动 | 输入 P95 ≤ 100 ms，超帧比例 ≤ 5%，报告最长停顿 | 待测 |
| P6 | 同样本 D 对 C，按 `(D − C) / C` 计算各项增幅 | 可交互时间 P95 与稳态总 PSS 增幅各 ≤ 10% | 待测 |
| P7 | 30 分钟混合使用、20 次前后台切换，再分别测后台空闲与运行中 | 无崩溃、ANR、重复发送、误停或持续增长的实例数。峰值与耗电上限由同机基线评审确定 | 待测 |

启动和切换每组先做 10 次探索，候选发布每个关键场景建议至少 30 次。记录总数、成功、超时、失败、最大值、P50 与 P95。每组固定版本、签名配置、设备、会话和插件，交替测试，标注冷暖缓存、存储压力、网络、温度、电量与刷新率。统一测试端单调时钟，用户确认与模型耗时单列。缺失或零分母不能计算增幅，须补测。App、渲染器、Node、其他 guest 的 PSS 分列，浏览器共享进程说明增量口径，不叠加 RSS。

<a id="handoff"></a>
## PR 交付模板与准入核对

复制下列字段到每个实施 PR。处理前置卡时只对本次能证明的范围作结论。PR 包含多项候选优化或删除时，另列每个子 PR 及证据链接。

```text
计划编号 / 子项 / 实际 PR
父卡依赖及已接受的 ADR
当前行为、目标行为、明确不变的模式
改动路径 / 向量差异与原因 / 受影响的权限
构建 SHA / APK SHA-256 / 签名类型 / 安装层与插件版本
设备、ROM、API、引擎、浏览器、运行配置与显示容器
命令、退出码、实际用例数、通过与失败数
验收编号 / 前置条件 / 操作 / 预期 / 实际 / 结果 / 脱敏证据
回退触发条件、操作、回退后数据与进程状态
未覆盖范围 / 风险 / 负责人 / 后续编号
合入结论 / 真机结论 / 默认入口准入结论
```

- [ ] 按 `docs/migration/parity/<日期>-<机型>-webui-Wxx.md` 登记真机结果并在迁移记录中链接。最低版本依据实际 APK，另覆盖 Android 17 真机、厂商 ROM、不同引擎与两种浏览器路径。
- [ ] 将 T01–T13 每项对应到具体 PR、设备和证据。T10 分开标示已有远程能力和新增远程内嵌，后者未通过时保持关闭。未完成真实模型操作的 T03 不得标完整通过。
- [ ] 出现秘密泄露、隔离失效、越权、重复写入、数据丢失、正常任务误停、原生恢复不可达、关键测试零例或缺少必需真机证据时，保留原默认并登记阻断项。
- [ ] 性能预算未达成时列明差值、分段耗时和复测安排。确认用户能从原生入口撤回，才可继续相应发布评审。
