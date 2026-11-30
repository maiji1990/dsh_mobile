# ADR-0038：原生面板零模型化——接口契约派生取代 Agent 生成

- **状态**：已接受并实施（2026-11-29）；B1–B5 代码完成、本机真实运行时端到端通过；**Android 17 真机（PTP-AN10）核心路径已验收**——面板生成、渲染、按源降级、来源持久化、describe 修复与安装器升级均有现场日志与截图；**飞行模式、不支持路径、表单/密码掩码未验**（如实标注）
- **关联**：[ADR-0037](0037-experimental-native-plugin-sdui.md)（本 ADR 取代其「决策 2 第三级：Agent 生成」，渲染侧决策全部保留）、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)（不支持原生面板时的 WebUI 出口）、[ADR-0033](0033-native-agent-client.md)、[ADR-0021](0021-product-ui-material3.md)
- **依据**：`PluginSduiDerivationService` / `PluginSduiDeriver` / `PluginDtsContractReader` / `PluginContract` / `PluginSduiProbe` / `PluginSduiStore` / `PluginSduiValidator`、`SduiDescribePluginInstaller`（`runtime-bundle/plugins/dshmobile-sdui-describe`）、`GuestPluginService.ReadLocalSduiManifest` / `ReadLocalDtsContracts`、`PluginRpcEndpointValidator`、`RemoteDshGatewayClient.DescribePluginContractAsync`、`PluginSduiActivity` / `PluginSduiAdapter`、`PluginDetailFragment.DeriveSduiAsync`
- **配套**：[ADR-0039](0039-plugin-detail-first-screen-fast-path.md)（详情页首屏快路径：本地优先渲染、清单/配置快照、npm TTL 缓存），与本 ADR 无强依赖、可独立回滚

---

## 背景

### 现状：第三级链路是一次完整的模型会话

ADR-0037 的获取链路是「版本化缓存 → 包内置清单 → Agent 生成」。第三级执行如下动作：

1. 创建专用会话并立即写入 `HiddenSessionStore`；
2. 发送一段约 60 行的强约束提示词（要求只读分析 `package.json`、`lib/types/**/*.d.ts`、`README.md`）；
3. 以 15 秒分片轮询 `session/wait`，总超时 5 分钟；
4. 取最后一条 `assistant/message` 的文本，剥 Markdown 围栏后反序列化；
5. 过 `PluginSduiValidator`，再做一次只读试跑；
6. 失败时在同一会话内纠偏，结构与试跑合计最多 2 轮；
7. 通过后原子写入 `sdui-cache/<包名>@<版本>.json`（≤512 KiB）；
8. 结束时尽力归档会话。

### 这笔成本换来了什么

把这一串拆开看，Agent 实际只做了两件事：

- **翻译**：把 `.d.ts` 的类型契约翻成 SDUI v1 文档（端点、参数包裹、枚举、必填、正则）；
- **取舍**：决定展示哪些指标、怎么分组、用什么标签。

第一件事是**确定性映射**，规则可以写死；第二件事是**产品取舍**，规则会变朴素，但不会错。也就是说，LLM 在这条链路里承担的是 UX 设计，而不是能力可行性。

### 为什么现在值得去掉

| 维度 | 现状（Agent 生成） | 派生 |
|---|---|---|
| 时延 | 数十秒（超时上限 5 分钟） | 毫秒级（一次 RPC 或一次文件解析） |
| 模型依赖 | `Capabilities.Prompt` 缺失即失败，离线不可用 | 零依赖 |
| 可复现 | 同包两次可能不同 | 同输入同输出，可快照 |
| 提示词面 | 第三方包内容进入模型上下文 | 不存在 |
| 维护面 | 超时/分片/纠偏/隐藏会话/失败码映射 | 映射规则 + 校验器 |
| 质量 | 语义更好 | 通用控制台，标签朴素 |

---

## 决策

### 1. 来源优先级：派生取代生成

新的四级链路，**删除 Agent 生成**：

```text
版本化缓存 (<pkg>@<ver>.json)
  → 包内置清单 (dshmobile.sdui.json)
  → 契约派生 (describe RPC，或 .d.ts 解析)
  → 如实失败（稳定诊断键 + 引导 WebUI）
```

- 前三者命中任意一级即渲染，来源写入文档元数据；
- 全部不命中时，卡片显示稳定诊断键并提供「用浏览器打开」（ADR-0036 方案 A），**不生成占位面板**；
- 不再存在“正在让 Agent 分析，可能需要数十秒”这一状态。

### 2. 契约来源：同一派生器，两种输入

**输入 A：describe RPC（在线、最准）**

Host 侧新增只读能力 `sduiDescribe/describe`（Host-only Cordis 插件，`TypertRemoteService` + `Remote('describe')`），从 `ctx.typert` 读取包反射与 `InvocationDescriptor`，把每个参数/结果的 `TypertRemoteValue.jsonSchema` 原样返回。

```jsonc
{
  "schemaVersion": 1,
  "package": "dsh-opencode-go",
  "version": "0.5.2",
  "endpoints": [
    {
      "namespace": "opencodeGoModels", "method": "probe", "exportName": "probe",
      "description": "Probe the model catalog.",
      "parameters": [
        { "name": "input", "wire": "input", "source": "json", "required": true,
          "jsonSchema": { "type": "object", "properties": { "refresh": { "type": "boolean" } } } }
      ],
      "result": { "type": "object", "properties": { "items": { "type": "array" } } }
    }
  ],
  "services": [],
  "diagnostics": []
}
```

契约要求：

- `jsonSchema` 可能缺失（仅当能无损投影到 tool-schema 子集时存在），缺失时给 `jsonSchemaError`，该参数标 `opaque`，不得用于强类型表单或试跑；
- 包未注册、未激活、未导出 `./typert` 分别返回 `package_not_instrumented` / `package_not_active` / `package_unavailable`；
- 响应上限 512 KiB，超限截断并带 `truncated: true`，不把半截 JSON 交给解析器；
- `sduiDescribe` 加入 `PluginRpcEndpointValidator` 的保留命名空间，第三方 SDUI 文档永远不能调用它。

**输入 B：`.d.ts` 解析（离线兜底）**

对「已安装但未启用」「未导出 typert」的包，读取 `lib/types/**/*.d.ts`（优先 `contracts.d.ts`）做**受限语法子集**解析：`interface`/`type` 别名、属性可选性、字符串字面量联合、数值范围、JSDoc `@pattern`。解析失败即失败，不做模糊猜测。

**实施补充（2026-11-29）**：实际发布包（`dsh-opencode-go@0.5.2`）的 SRC codec 不投影 `jsonSchema`，`describe` 只能给出端点与 wire。因此输入 B 在实现中承担两件事，而不是只兜「未启用」：

1. **补齐 describe 缺失的 Schema**：`describe` 是端点集合与 wire 的权威来源，`.d.ts` 只补参数/结果 Schema，不新增端点、不改写 wire/必填/来源；补齐后来源标注为 `derived-dts`；
2. **完整兜底**：`describe` 不可用（未部署、未导出 typert）或返回空端点时，由 `.d.ts` 单独产出契约。

只读边界：仅 `<profile>/node_modules/<pkg>/lib/types/**/*.d.ts`，未命中回退只读层；≤64 文件、单文件 256 KiB、总量 2 MiB；拒绝越界符号链接；不跟随 `import`、不联网、不执行包代码。

**部署补充（2026-11-29 真机暴露）**：随包分发的 `@dshmobile/sdui-describe` 改为**每次派生前幂等安装/升级**（后台线程执行文件 I/O），内容或补丁条目变化时提示重启 DSH。原实现只在派生失败时安装，而 `.d.ts` 兜底一旦成功，describe 通道就永远不会被修复——真机上因此长期停留在 `gateway/internal`。

两种输入产出同一个中间模型 `PluginContract`，后续共用一套派生与校验。

### 3. 派生规则

`PluginSduiDeriver`（纯 C#，无网络、无模型）把 `PluginContract` 映射为 SDUI v1 文档：

| 契约形态 | 产出 |
|---|---|
| namespace | 一个 tab（超过 8 个按顺序截断） |
| 只读动词（`list/get/read/probe/info/describe`） | `sources`（`autoLoad`） |
| 变更动词（`add/create/set/update/delete/remove`） | `action_bar` + `confirm` |
| 对象标量字段 | `key_value_list` |
| 数值 + `percent/quota/limit/usage` 命名 | `quota_bar` / `metric_grid` |
| 对象数组 | `list_section`（行标题取 `label/name/id`） |
| 输入对象（变更型端点） | `open_form`，`submitAction` 指回同一端点 |
| 字段名含 `key/token/secret/password` | `password` 字段 + 既有 `SecretInputProtection` |
| `required` + 枚举 | 必填 + `select`，`$default` 取首项 |
| `*Cents/*Micros`、`*At/*Time`、`*Percent` | `format` 取 `microCentsUsd` / `relativeTime` / `number` |

**只读端点的入参分级（2026-11-29，`deriverVersion = 2`）**

只读动词不能无条件变成 `autoLoad` 数据源：真机上 `analytics/read`、`usage/readAccount` 因为必需账号标识被合成成空字符串，试跑与首屏都拿 `""` 硬调，得到 `gateway/input-invalid` 的假“不可用”。规则改为：

| 分级 | 判定 | 产出 |
|---|---|---|
| **Tier 1 AutoLoadable** | 无必填参数；或每个必填参数的 Schema 能确定性合成：`default` / `const` / 非空 `enum` 取首项；对象只递归合成其 `required` 子属性（如 `probe` 的 `{"input":{}}`） | 生成 `autoLoad` 源，参与只读试跑；**可选参数一律省略** |
| **Tier 2 OnDemand** | 存在无默认值的必填标量/单层对象属性：不猜 `""` / `0` / `false` | **生成 `autoLoad=false` 手动源 + 查询表单 + 结果区块**（ADR-0043，`deriverVersion=3`）；不参与试跑，由用户填参数后手动查询 |
| **Tier 3 Unsatisfiable** | 必填参数没有可读 Schema（opaque），或结构无法用表单表达（数组/多态/更深嵌套） | 不生成源；记录稳定诊断（含缺失字段名/原因） |

- Tier 2 的三件套放不进配额时整端点原子跳过（不留下有源无表单/有表单无结果块的半残文档）；
- 整份文档没有任何非横幅区块时，按 **derive_empty** 处理，不落一份什么都看不到的缓存；
- 分级只影响只读源；变更动作的 `PayloadTemplate` 仍走原逻辑，避免改变写操作入参；
- 需要按需查询的 Tier 2 端点（填参数后手动触发）不在本版范围内，见「未决问题」。

硬约束（不变）：

- 产出一律通过 `PluginSduiValidator`：tabs 1..8、blocks ≤64、sources ≤16、actions ≤32、`refreshIntervalSec ≥15`、`*Bind` 至少两段、`open_form.submitAction` 必须引用既有 action；
- 视图仍然是全 XML 静态槽位 + 固定 18 个 ViewType，派生器**只产出数据，不产出视图**；
- `$bind` 白名单与 `$gen` 白名单不变。

### 4. 试跑：从门禁降级为诊断

现状是「任一 rpc 数据源试跑失败 → 整份文档失败」。派生器无法保证业务参数全对（例如 `accountRef` 必须先存在），继续当门禁会让派生永远过不了。

改为：

**2026-11-30 更新（ADR-0042）**：应用组合根默认**先落盘、后台试跑**（`PluginProbeCoordinator`），同步门禁只在未注入协调器的组合根保留；试跑有界并发 3，单源 4 s / 整体 10 s 预算不变。

- 试跑仍然只读、仍然不执行 `actions`；
- 单个数据源失败 → 记入 `PluginSduiLoadResult.Diagnostics`，文档照常落盘，面板内该源显示「不可用」行；
- **仅当全部 rpc 数据源都失败**时才 fail-closed（避免落一份全坏的面板）；
- 业务错误（`opencode-go/usage-unavailable` 等）继续静默放行，协议/输入错误才计入诊断；
- **时间预算（2026-11-29 实施补充）**：单次试跑调用上限 **4 s**、整次试跑预算 **10 s**；超时与传输失败同等对待（静默、不计数），预算耗尽后剩余数据源不再试跑。真机实测 `opencodeGoModels/probe` 单次即接近 4 s 上限，见「验证 · 真机」。

### 5. 缓存与来源标注

缓存路径与 512 KiB 上限不变；文档新增**可选**元数据，向后兼容旧缓存：

```jsonc
{
  "source": "cache" | "manifest" | "derived-describe" | "derived-dts",
  "deriverVersion": 1,
  "contractHash": "<sha256>"
}
```

- 缺字段视为 legacy，不删除、不重写；
- `deriverVersion` 或 `contractHash` 变化即失效重建；
- 详情页展示来源（「已生成原生面板缓存（插件 v0.5.2，来源：契约派生）」），便于诊断。

### 6. 失败与产品话术

| 诊断键 | 含义 | 用户可见文案 |
|---|---|---|
| `plugin_sdui.describe_unavailable` | describe 通道不可用（未部署/未启用） | 当前环境不支持自动描述该插件 |
| `plugin_sdui.package_not_active` | 插件未启用 | 启用插件后可生成原生面板 |
| `plugin_sdui.derive_empty` | 契约可读但没有可展示端点 | 该插件没有可声明的数据或操作 |
| `plugin_sdui.derive_invalid` | 派生文档未过校验 | 生成的界面定义不完整（含前 3 条校验错误） |
| `plugin_sdui.probe_failed` | 全部数据源试跑失败 | 插件接口当前不可用 |
| `<插件命名空间>/*-unavailable` / `*-not-configured` / `*-unauthorized` / `*-empty` | 插件自身报告的业务/空态（未配置凭据、无权限、暂无数据），不是契约或协议错误 | 中性卡片「暂无可用数据」+ 可读解释（不展示技术错误码，不再显示红色「数据加载失败」） |

业务/空态判定按诊断键**后缀**匹配（`usage-unavailable` 也算），协议层（`gateway/`、`typert/`、`transport`）与面板自身诊断（`plugin_sdui.` / `sdui.`）保持技术展示；实现复用既有 `SduiSourceErrorRenderItem` 与错误卡布局，只切换标题、容器色与一个静态「去配置」按钮，**不新增 ViewType**。

「去配置」指向文档中**含 `settings_bridge` 的页签**（ViewModel 在渲染项里给出 `SettingsTabId`），点击调用 `SelectTab` 切页；没有配置桥或已经在该页时不显示，避免无效跳转。协议错误卡不提供该入口。

所有失败都必须可见、可重试，且提供「用浏览器打开」。

### 7. 删除清单

删除：

- `PluginSduiGeneratorService`（含提示词、纠偏、超时、会话等待）；
- 生成路径对 `HiddenSessionStore` 的使用；
- `gateway.Capabilities.Prompt` 门禁与 `sdui.generator_unavailable` 语义；
- 生成中/生成失败的字符串与状态（`plugin_detail_sdui_generating` 等）；
- `PluginSduiCoreTests` 中与生成会话相关的用例。

保留并改造：

- `PluginSduiStore`（增加来源元数据、派生缓存键）；
- `PluginSduiGenerationCoordinator` → 简化为 `PluginSduiLoadCoordinator`（只做 in-flight 合并与快照）；
- `PluginSduiValidator` / `PluginSduiViewModel` / `PluginSduiActivity` / `PluginSduiAdapter` / 18 个 ViewType：**一行不动**。

### 8. 明确不做

- 不做通用插件 UI 引擎，不引入 WebView / JS 运行时；
- 不保留 LLM 兜底（否则会话、提示词、超时、隐藏会话仍然存在，删除目标不成立）；
- 不改 SDUI v1 的必填字段与渲染契约，只增加可选元数据；
- 不为“看起来支持”给失败的面板造占位数据。

---

## 安全

1. **提示词面消失**：第三方包内容不再进入模型上下文，SDUI 生成不再有提示词注入路径。
2. **describe 只读**：只返回已注册的公共契约（JSDoc + JSON Schema），不读 session/credentials，不写文件，不调用业务方法。
3. **命名空间保留**：`sduiDescribe` 进保留集合；第三方文档无法探测内部能力。
4. **不可信输入**：派生结果仍视为不可信，必须过 `PluginSduiValidator`；失败即 fail-closed。
5. **不伪造成功**：任何一级来源失败都返回稳定诊断键，UI 可见；测试 0 用例不算通过。
6. **零业务 WebView**：`NoBusinessWebViewGateTests` / `XmlFirstUiGateTests` 不放宽。

---

## 后果与权衡

### 正面

- 时延从数十秒降到毫秒级，且不再需要模型可用；
- 完全可复现，可用黄金向量锁定；
- 删除一整套会话/超时/纠偏状态机，故障面显著缩小；
- 离线、无模型、headless 部署都能出面板。

### 负面（如实标注）

1. **语义质量下降**：分组、优先级、中文标签由规则决定；`opencode-go` 这类控制台仍然成立，但不会再有“这张卡放这三个指标”的判断。
2. **覆盖率取决于契约可读性**：无 `.d.ts` 且未导出 `./typert` 的包，只能靠作者清单或直接不支持。
3. **上游耦合**：describe 依赖 `ctx.typert`（上游内部 API），需钉 DSH 版本并加契约测试；升级时先跑对照。
4. **标签本地化**：JSDoc 多为英文，中文界面会出现英文标签；只能靠内置词典或作者清单改善。
5. **业务前置条件**中的「静态参数」已能在派生期拦截（见决策 3 分级），Tier 2 端点已可填参数后查询（ADR-0043）；但**可观测状态**（未配置密钥、账号列表为空）与**隐式业务前置**（外部订阅、初始化顺序）仍不可知：只能靠运行时暴露，面板用业务空态展示。
6. **试跑已移出首帧关键路径**（ADR-0042）：应用组合根先落盘再后台探测，首次派生不再等试跑；但探测本身仍会压插件（并发 3、预算 10 s），且「全部失败」现在只在后台完成后以页级横幅呈现，用户可能先看到一份稍后才发现不可用的面板。

---

## 验证

**托管测试（实际执行，2026-11-29）**

- `PluginSduiDerivationTests`：describe fixture → 黄金文档（`Deriver_DescribeFixture_ProducesValidGoldenDocument`）；确定性、契约指纹、未知动词/opaque 不造块、保留命名空间与非法段丢弃、tab 截断、非法包名不假装成功；
- 入参分级 6 例：外层必填对象内层全可选 → `{"input":{}}`；必填枚举取首项；必填标识无默认值 → 不建源 + 说明页 + 诊断；可选 opaque 仍自动加载；只剩说明页 → `derive_empty`；`deriverVersion` 钉在 2；
- `PluginSduiProbeTests`（同名文件内）：单端点失败仅诊断、全失败 fail-closed、业务/传输错误静默、**永不执行 action 端点**；
- `PluginSduiStoreTests`（`PluginSduiCoreTests` 内）：来源元数据、`deriverVersion`/契约哈希失效、legacy 缓存兼容；
- `PluginDtsContractReaderTests`：`dsh-opencode-go@0.5.2` 等价声明的 7 端点、缺 Typert 命名空间、畸形声明、不支持类型保持 opaque、JSDoc 投影、**只补缺失 Schema 不改写 wire**；
- `SduiDescribePluginInstallerTests`：补丁条目含 `inject: [typert]`、旧条目幂等升级、保留既有 inject；
- 既有 `PluginSduiViewModelTests` / `PluginRpcEndpointValidatorTests` / `NoBusinessWebViewGateTests` / `XmlFirstUiGateTests` 保持通过。

**如实标注的偏差**：ADR 原计划「≥3 个真实包的黄金向量」，实际只有 `dsh-opencode-go@0.5.2` 一个真实包（另有合成 fixture 覆盖边界）；「9 类区块与 6 类表单字段至少各覆盖一次」由派生器规则测试 + 既有渲染测试分别覆盖，**没有**一整份文档同时覆盖全部区块。

**本机真实运行时（Linux，非真机）**

- DSH CLI `0.2.2-rc.5` + `dsh-opencode-go@0.5.2` + 隔离 `DSH_HOME`：`sduiDescribe/describe` 返回 7 端点 / 4 services / 0 个结果 Schema；
- 生产 `PluginSduiDerivationService` 经真实 `DshRemoteGatewayClient` 派生：`Found=True Source=derived-dts`、3 个 tab（Usage/Models/Analytics）、5 个只读 rpc 源 + settings、`actions=[]`；
- 证据：[describe](../migration/parity/2026-11-29-local-sdui-describe.md)、[.d.ts 兜底](../migration/parity/2026-11-29-local-sdui-dts.md)、[缓存元数据](../migration/parity/2026-11-29-local-sdui-cache-metadata-and-npm-negative-cache.md)。

**真机（Android 17，PTP-AN10）— 核心路径通过**

- **describe 通道**：设备原有旧插件 + 补丁缺 `inject` 时 `describe=gateway/internal`；派生前主动安装器写入当前插件（SHA-256 与仓库一致）并把 `cordis.patch.yml` 升级为 `inject: [typert]`；重启 DSH 后 `describe=ok:7`。
- **面板生成**：`dsh-opencode-go@0.5.2` 派生 `source=derived-dts`、3 tab、5 个只读 rpc 源 + settings；首次派生 **2.8–5.7 s**（预算后 **4.2 s**）。
- **按端点降级**：
  - 分级前（`deriverVersion` 1）：`analytics/read` 与 `usage/readAccount` 返回 `gateway/input-invalid`、`usage/read` 返回业务错误 `opencode-go/usage-unavailable`，面板照常渲染；
  - 分级后（`deriverVersion` 2，重装复测）：两个需要账号标识的端点被**静态跳过**（`skipped=2`），两张 `gateway/input-invalid` 红卡消失；Analytics tab 显示「此页数据需要额外参数 / 需要：query.accountRef」说明页；`usage-unavailable` 进一步改为中性「暂无可用数据」卡（非红色、无错误码），卡内「去配置」在非配置页签显示、点击切到配置页签后隐藏；Models tab 仍渲染真实模型列表。
- **来源持久化**：重进详情页显示「已生成原生面板缓存（插件 v0.5.2，来源：包内类型声明（.d.ts）派生）」；缓存 JSON 带 `source/deriverVersion/contractHash`。
- **缓存版本失效**：升级到 `deriverVersion=2` 后，真机旧缓存自动失效，详情页回到「尚未生成原生面板」并重建为 4 个数据源（usage/read、models/read、models/probe、settings）。
- **未验**：飞行模式（B-2）、无契约插件的诊断路径（B-4）、密码/表单掩码（B-5，本面板无此类字段）。

证据：[PTP-AN10 真机记录](../migration/parity/2026-11-29-PTP-AN10-A17-sdui-device.md)（含 5 张截图）。

---

## 实施切片

1. **B1** 试跑降级为诊断（不改文档 schema）— **完成**：`PluginSduiProbe`，单源失败只记诊断、全失败 fail-closed；
2. **B2** `sduiDescribe/describe` 插件 — **完成（运行时安装 PoC）**：`runtime-bundle/plugins/dshmobile-sdui-describe`（内嵌资源）+ `SduiDescribePluginInstaller`；进 runtime layer 的收口方式仍未决；
3. **B3** `PluginSduiDeriver` + 黄金向量 — **完成**：`PluginSduiDeriver` / `PluginDtsContractReader` / `PluginContract` + `PluginSduiDerivationTests`；
4. **B4** 链路切换与 UI 文案 — **完成**：`PluginSduiDerivationService` 让位于 `PluginDetailFragment.DeriveSduiAsync`，`plugin_sdui.*` 文案与来源标签已替换；
5. **B5** 删除 `PluginSduiGeneratorService` 与相关状态 — **完成**：连同 `PluginSduiGenerationCoordinator`、隐藏会话使用与生成期文案一并删除。

回滚粒度：B1–B5 均已合并进同一分支，代码层按「`PluginSduiDerivationService` 换回旧服务 + 恢复生成器」需要 revert 整组提交（B5 删除后无法单独回退）。

**与原计划的顺序偏差（如实标注）**：原计划「B5 最后执行，且必须在 B4 真机验收通过之后」未遵守——B5 与 B4 同批完成，原因是旧的生成器与新的派生链路共用同一批状态字段与字符串，分批保留会留下两套互斥 UI 状态。代价是**真机未验收就已删除旧路径**，回滚只能靠 revert。

---

## 未决问题

1. **describe 的部署方式**（未决）：已按 PoC 采用运行时安装（写 profile `node_modules` + `cordis.patch.yml` 幂等条目）；**收口仍需在「运行层内置」与「推上游」之间选择**，当前实现对用户 profile 有可见写入。
2. **是否保留 `.d.ts` 派生**（已决：保留）：`PluginDtsContractReader` 只支持受限语法子集，无法解析的声明保持 opaque；维护成本已用单一解析器 + 6 个用例锁定。
3. **标签策略**（未决）：目前直接用端点/字段名与英文 JSDoc，中文界面会出现英文标签；词典/作者清单的优先级需产品确认。
4. **是否需要显式的「Agent 润色」入口**（已决：不做）：本轮已删除生成链路，不再保留会话/提示词/超时面。
5. **作者清单的推广**（未决）：`dshmobile.sdui.json` 仍是第一优先级来源，发布者文档与校验示例尚未补齐。
6. **`execute` 类端点是否算「变更动作」**（新增，未决）：`dsh-opencode-go` 的 `opencodeGoAccounts/execute` 不在只读/变更动词白名单，派生器不猜测为 action，因此面板目前没有账号增删改入口。
