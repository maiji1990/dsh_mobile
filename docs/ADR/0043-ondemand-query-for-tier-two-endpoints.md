# ADR-0043：Tier 2 只读端点的按需查询（表单驱动数据源）

- **状态**：已接受并实施（2026-11-30，`deriverVersion=3`）；**2026-11-30 Xiaomi M2007J1SC / Android 17 真机通过**（Tier 2 手动源 + 查询表单、必填 fail-closed 无网络调用、提交失败可见不崩溃；见 [真机记录](../migration/parity/2026-11-30-M2007J1SC-A17-sdui-async-0042-0043.md)）；Honor PTP-AN10 未覆盖
- **关联**：[ADR-0038](0038-llm-free-sdui-derivation.md)（决策 3 入参分级、决策 4 试跑、决策 6 业务空态）、[ADR-0042](0042-async-probe-after-first-frame.md)、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)（WebUI 出口）
- **依据**：`PluginSduiDeriver`（Tier 2 目前只跳过 + 说明页）、`SduiDataSource.AutoLoad`（字段已存在，默认 true，派生器只发 true）、`SduiEvalContext.Form` / `BuildFormPayload`（既有 `$bind` + `$default` 表单绑定）、`PluginSduiValidator`、`PluginSduiViewModel.SubmitFormAsync`（目前只能提交到 action）、`item_sdui_source_error.xml`
- **真机依据**：`opencodeGoAnalytics/read`（`query.accountRef` 必填）与 `opencodeGoUsage/readAccount`（`ref` 必填）在分级后显示「此页数据需要额外参数」，用户无法查询

---

## 背景

ADR-0038 的入参分级把只读端点分成 Tier 1/2/3，只有 Tier 1 自动加载。Tier 2（有必填业务参数、但没有默认值）当前的处理是：

- 不生成数据源、不参与试跑；
- 所属 namespace 保留「此页数据需要额外参数」说明横幅；
- 用户没有任何办法在面板内查询这些接口。

对 `dsh-opencode-go` 来说，这意味着 Analytics 页完全不可用、按账号查用量不可用——而这两个接口在插件自己的 WebUI 里正是靠一个账号下拉框驱动的。

### 为什么不能让派生器猜参数

`accountRef` 是业务标识（账号名或 `apiKeyEnv`），契约里没有默认值，猜 `""` 会被 `gateway/input-invalid` 拒绝；猜别的值就是伪造。正确做法是**让用户填一次**，然后把这个值作为本次查询的输入。

### 为什么不能只加一个「刷新」按钮

源必须有输入参数；空参数重试仍然是错误。需要「表单 → 参数 → 单次查询 → 渲染结果」这条链路，而现有 `open_form` 只能提交到 `action`，`open_form` 的结果也只会写 `result.*`，没有「用表单值刷新某个 source」的概念。

---

## 决策

### 1. SDUI v1 最小向后兼容扩展

只新增一个可选字段（旧文档与旧缓存缺省行为 100% 不变）：

- `open_form.submitSource?: string`：与既有 `submitAction` **严格二选一**；指向一个 `autoLoad: false` 的 rpc 源；
- 复用既有 `sources[].autoLoad`（字段已存在，默认 `true`）：本 ADR 开始由派生器实际发出 `false`；
- **不新增 `$form.` 模板语法**：source 的 `argsTemplate` 直接用既有的 `{"$bind":"form.<key>","$default":…}`，提交时用 `SduiEvalContext.Form` 物化（`BuildFormPayload` 已有同款写法）。

示例：

```jsonc
{
  "sources": [{
    "id": "accountUsage",
    "kind": "rpc",
    "endpoint": "opencodeGoUsage/readAccount",
    "autoLoad": false,
    "argsTemplate": {
      "ref": { "$bind": "form.ref", "$default": "" }
    }
  }],
  "tabs": [{
    "id": "usage",
    "blocks": [
      { "type": "action_bar", "actions": [{
          "label": "按账号查询",
          "open_form": {
            "title": "查询账号用量",
            "submitSource": "accountUsage",
            "fields": [{ "key": "ref", "label": "Account Ref", "type": "text", "required": true }]
          }
      }]},
      { "type": "key_value_list", "items": [{ "label": "套餐", "valueBind": "sources.accountUsage.plan" }] }
    ]
  }]
}
```

### 2. 派生器（`deriverVersion` 2 → 3，已实施）

- 先为 Tier 1 分配 `sources`（≤16）与 `blocks`（≤64）配额，再处理 Tier 2；
- Tier 2 端点生成**三件套**：手动源 + `action_bar(open_form.submitSource)` + 结果展示块（`key_value_list` / `list_section` / `metric_grid`，按结果 Schema）；
- 配额不够放三件套时**整端点原子跳过**，绝不留下「有源无表单」或「有表单无结果块」的半残文档；
- 表单字段来自必填参数的 Schema：
  - 字符串 → `text`；字符串字面量联合 → `select`；数值 → `number`；布尔 → `bool`；
  - 字段名命中 `key/token/secret/password` → `password`（走 `SecretInputProtection`），**禁止默认值**；
  - `wire` 包裹原样保留（`{"query":{"accountRef":…}}` 不能拍平成顶层参数）；
- 仍保留 Tier 2 的说明横幅，但改为挂在表单按钮下方（解释为什么需要填参数）；
- Tier 3（必填 opaque）维持跳过；只读端点仍然全部过 `PluginRpcEndpointValidator`。

### 3. `PluginSduiValidator` 新规则（fail-closed，已实施 8 类）

| 编号 | 规则 |
|---|---|
| V1 | `submitAction` 与 `submitSource` 严格 XOR，均为空或同时存在都拒绝 |
| V2 | `submitSource` 必须命中 `sources[]`，且目标 `kind == rpc`、`autoLoad == false` |
| V3 | 同一 tab 内至少有一个展示块通过 `*Bind` 绑定该 source（提交后必须看得到结果） |
| V4 | 表单字段 `key` 在表单内唯一；source 的 `argsTemplate` 中出现的每个 `form.<key>` 都必须由该表单声明 |
| V5 | `select` 必须有非空 `options`，`$default`（若有）必须命中 options |
| V6 | 敏感字段强制 `password` 且禁止 `$default` |
| V7 | `autoLoad == false` 的源禁止 `refreshIntervalSec`；`autoLoad == true` 的源不得 `$bind` 到手动源 |
| V8 | 每个手动源至少被一个 `open_form.submitSource` 引用（禁止孤儿源）；空 tab 仍按既有规则裁掉 |

错误文案沿用「中文原因 + 稳定码后缀」，由现有 `plugin_sdui.derive_invalid` 展示前 3 条。

### 4. ViewModel 与渲染

**实施细节**：`PendingSduiFormRequest` 增加 `SubmitSourceId`；`SubmitFormAsync` 分支到新 `ExecuteSourceQueryAsync`（物化 `argsTemplate` → 调用只读 RPC → 写回源状态 → 重建渲染项）。表单值仍只在调用栈内。

- 首屏只加载 `AutoLoad == true` 的源；手动源初始为 `Idle`，不触发请求、不报红；
- `SubmitFormAsync` 增加 `submitSource` 分支：用表单值构造 `form` JSON → 物化目标源的 `argsTemplate` → 调 `InvokePluginRpcAsync` → 成功写 `_sourceData[sourceId]`、失败按 ADR-0038 决策 6 分类（业务/空态 vs 协议错误）→ `RebuildRenderItems`；
- 表单值只存在于本次调用栈；password 字段提交后立即清除，不写状态、不写日志、不落盘（与现有 `SubmitFormAsync` 一致）；
- 不新增 ViewType / XML：结果仍用既有 `key_value_list` / `list_section` / `metric_grid` 槽位；`Idle` 源的空态复用 `SduiListEmptyRenderItem` 或现有空态文案。

### 5. Probe 与缓存

- `PluginSduiProbe` 只探测 `AutoLoad == true` 的 rpc 源；手动源永远不进试跑；
- 0 个自动源时 `AllFailed` 仍为 false（现有公式已满足）；
- `deriverVersion` 3 让真机旧缓存自动失效；旧文档没有 `submitSource` 仍合法（Validator V1 接受纯 `submitAction`）。

---

## 安全

1. 仍然只允许 `PluginRpcEndpointValidator` 白名单内的两段式端点；`sduiDescribe` 等保留命名空间不可达；
2. 提交只执行**只读 rpc 源**，不执行 `actions`；手动源不得指向 `settings` 等本地源；
3. 表单值不落盘、不进状态快照、不进日志；密码字段强制掩码且无默认值；
4. 手动源的参数由用户输入，仍受 Schema 类型/枚举/正则约束；服务端错误如实展示，不伪造结果；
5. WebUI 出口（ADR-0036）继续作为「表单也不够用」时的兜底。

---

## 后果与权衡

### 正面

- Analytics / 按账号查用量这类 Tier 2 端点真正可用，且仍然零模型；
- 复用既有表单与绑定机制，没有引入新的模板语法或 ViewType；
- 向后兼容：旧文档、旧缓存、第三方 `dshmobile.sdui.json` 不受影响。

### 负面（如实标注）

1. **用户必须知道参数**：面板无法列出可用账号（`opencodeGoAccounts/execute` 不在只读白名单），只能靠用户输入 `accountRef`；填错会得到业务/输入错误。
2. **Schema 与校验面扩大**：新增 XOR、目标源、字段覆盖、配额优先级等规则，Validator 与派生器的测试矩阵都要扩。
3. **配额竞争**：Tier 2 会挤占 `sources`/`blocks` 配额；「整端点原子跳过」可能导致部分端点静默消失。
4. **交互变重**：从「打开即看」变成「点按钮 → 填表 → 查询」，对只读数据是额外一步。
5. **与异步试跑（ADR-0042）叠加时**：手动源不参与探测，但页级「全部不可用」判定要明确排除手动源，否则会出现假的全坏。
6. **表单回填体验**：`$default` 只能来自 Schema 默认值/枚举，不能记住上次输入（除非另加 UI 状态持久化）。

---

## 验证

**托管测试**

- Validator：V1–V8 各一正一反（至少 12 例），含旧文档兼容；
- Deriver：`opencode-go` 的 `analytics/read`、`usage/readAccount` 黄金文档（手动源 + 表单 + 结果块），配额不足时原子跳过，空 tab 裁剪；
- ViewModel：首屏不请求手动源；`submitSource` 提交后写对 source 并重建；密码不落状态/日志；业务错误走中性卡、协议错误走技术卡；
- Probe：手动源不参与探测；只有手动源时不会误报 `probe_failed`。

**真机（Android 17）**

- Analytics 页填写真实 `accountRef` → 返回报告并渲染；填错 → 业务/输入错误可读；
- `usage/readAccount` 同理；
- 表单含密码字段时，`uiautomator dump` 明文 0 命中、弹窗 `FLAG_SECURE`；
- 旧缓存（`deriverVersion` 2）自动失效并重建为 3。

---

## 实施切片

1. **C2-1** Schema/模型 + Validator 规则（可独立合并，旧文档全绿）；
2. **C2-2** 派生器 Tier 2 三件套 + 黄金向量；
3. **C2-3** ViewModel `submitSource` 执行与渲染；
4. **C2-4** 文档、真机验收、ADR-0038 决策 3 的修订。

---

## 未决问题

1. **账号选择器**：能否从 `settings` 源的账号列表做确定性下拉（需要插件暴露只读列表或白名单扩展 `execute`）？本 ADR 先不做，避免把写端点拉进只读面板。
2. **表单记忆**：是否把上次输入存进 `ui.*` 状态（会落盘），还是每次重填（当前选择：不存）。
3. **多参数/嵌套对象**：本 ADR 只覆盖「顶层标量 + 单层 wire 包裹」；更深的对象数组/多态维持 Tier 3。
4. **与 ADR-0042 的关系**：若先做异步试跑，本 ADR 的 V8/探测排除规则仍需保留；两案可先后落地，但不能同时改 Schema 与探测时序。
5. **配额策略**：Tier 2 挤占配额时优先保留哪些端点，需要产品确认（当前：按端点顺序，先到先得）。
