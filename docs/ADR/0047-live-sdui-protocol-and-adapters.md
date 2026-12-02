# ADR-0047：动态 Live SDUI 协议与 Host-only 适配器架构

- **状态**：已接受，首轮真机实测通过核心主链（部分二级路由待真实账号验收）。实验性，复用 `UiPrefs.ExperimentalPluginSduiEnabled` 默认关闭开关。切片 3（协议底座）与切片 4（视图栈、表单回标、返回栈与首个 `dsh-opencode-go` 适配器）代码已完成，托管/Node 验证全绿；2026-12-02 在 Xiaomi `M2007J1SC` / LineageOS / Android 17（API 37）完成首轮真机实测：Live 首屏 `stage=ok`、3 页签、字段级错误回标、`probe_models` 无崩溃、零敏感值外泄、零崩溃、零数据残留（见 [真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)）。`/accounts/<ref>` 入栈、Back `pop`、删除账号因上游适配器拒绝测试账号**尚未在真机覆盖**。
- **关联**：[ADR-0033](0033-native-agent-client.md)（纯原生客户端、全仓零业务 WebView）、[ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md)（浏览器兼容兜底，本 ADR 明确暂不退场）、[ADR-0037](0037-experimental-native-plugin-sdui.md)（SDUI v1 文档、9 类区块、全 XML 静态渲染与安全红线）、[ADR-0038](0038-llm-free-sdui-derivation.md)（零模型派生、缓存与失败话术）、[ADR-0043](0043-ondemand-query-for-tier-two-endpoints.md)（Tier 2 按需查询）、[ADR-0046](0046-chat-third-party-plugin-slots.md)（对话流插件槽，继续独立承载聊天页展示）、[ADR-0021](0021-product-ui-material3.md)（Material 3）
- **依据**：`PluginSduiDocument` / `PluginSduiValidator` / `SduiBlockTypes` / `SduiDataSourceKinds` / `SduiActionKinds`、`PluginSduiJsonContext`、`PluginSduiStore`、`PluginSduiDerivationService`、`PluginRpcEndpointValidator`、`SecretRedactor`、`UiPrefs.ExperimentalPluginSduiEnabled`、`sduiDescribe/describe`（`SduiDescribePluginInstaller` 与 Host-only describe 服务）、`PLUGIN_UI_STATUS.md` §6 P0（S0 已完成）
- **实施路径**：
  - **切片 3（协议底座）**：本 ADR；Live 发现声明、双端点、`stateToken` / `fieldErrors` / `effect` / 内存路由栈契约；`PluginSduiValidator` L1–L6 增量校验；稳定诊断键；托管测试与构建门禁。
  - **切片 4（消费端）**：原生视图栈与首个 `dsh-opencode-go` Live 适配器；真机验收。切片 3 不接面板 UI，开关关闭时产品行为不变。

---

## 背景

### 静态 SDUI 已解决“有没有”，尚未解决“够不够用”

ADR-0037 / 0038 / 0043 建立了静态 SDUI 链路：插件作者提供 `dshmobile.sdui.json`，或 Host 从 `describe` / `.d.ts` 做零模型派生，再由宿主用既有 9 类区块渲染。`PLUGIN_UI_STATUS.md` §6 P0（S0）已完成配置容器收敛，静态文档、配置页与对话插件槽均已有托管验证；但该链路仍是**一次性生成、有限回写**的：

- 页面结构在文档生成时固定，复杂配置的“列表 → 单项编辑”、主从视图、向导式多步流程无法用单页扁平区块表达（D1 表达力断层）；
- 回写只能落在预声明的 `rpc` / `settings_mutate` / `open_form` 动作上；每次交互后无法由插件返回“下一屏是什么”，只能由 Host 重新拉数据或重新派生；
- 质量受上游契约摆布：插件不投影 `jsonSchema`、不导出 typert、包内也没有 `dshmobile.sdui.json` 时，派生只能得到通用控制台，甚至无法生成可用面板（D6 上游契约被动）。`dsh-opencode-go@0.5.2` 的 SRC codec 不投影 `jsonSchema`、包内无清单，就是已记录的实例。

### 要补的是“动态”，不是“放开 WebView”

D1 的根因不是缺少 HTML，而是缺少**宿主可验证的页面状态机**。如果为每个复杂插件开放 WebView 或插件 JS，会直接违反 ADR-0033 的零业务 WebView 约束，也无法通过 `NoBusinessWebViewGateTests` / `XmlFirstUiGateTests`。因此本 ADR 选择：

- 仍然只传 **SDUI v1 文档**，仍然只渲染既有 9 类 native 区块；
- 新增的是“当前路由 + 服务端返回的下一份文档/导航效果 + 乐观并发令牌”，而不是新的 ViewType、脚本或布局指令；
- 所有插件侧能力以 **Host-only 适配器**暴露：适配器运行在 DSH / Cordis 侧，Android UI 只通过宿主网关拿文档，不执行插件代码。

这样既能把复杂交互的表达权交还给插件作者，又把校验、渲染、导航栈、超时、日志与脱敏全部留在宿主。

### 与既有 ADR 的关系

| ADR | 关系 |
|---|---|
| [ADR-0037](0037-experimental-native-plugin-sdui.md) | SDUI v1 根模型、9 类区块、全 XML 渲染与安全红线**全部保留**；Live SDUI 是同一文档格式的动态来源，不是第二套 UI 协议 |
| [ADR-0038](0038-llm-free-sdui-derivation.md) | 静态清单与契约派生**不退场**，作为 Live 不可用时的回退；缓存格式与派生器不变 |
| [ADR-0043](0043-ondemand-query-for-tier-two-endpoints.md) | 按需查询继续服务静态文档；Live 文档的 `inline` 数据不写入 Tier 2 缓存 |
| [ADR-0046](0046-chat-third-party-plugin-slots.md) | 对话流插件展示继续由 ADR-0046 + S1 承载；本 ADR **不新增聊天卡片契约**，不改变 `chatSlots`，不与 S1 争夺对话页 |
| [ADR-0036](0036-in-app-custom-tabs-and-loopback-portal-proxy.md) | 浏览器兼容模式**暂不退场**，继续保留在「更多」作为默认关闭的高级兜底；待 Live SDUI 真机跑稳后再独立评审是否收缩 |
| [ADR-0033](0033-native-agent-client.md) | 继续零业务 WebView、零插件 JS；Live 适配器不是 WebView 的替代实现 |

### 独立面板来源优先级（更新）

```text
Live SDUI（插件原生 render/dispatch 或 @dshmobile/sdui-adapters）
  → 静态清单（缓存 → dshmobile.sdui.json）
  → 契约派生（describe + .d.ts + Tier 2）
  → 如实失败（稳定诊断键 + 引导浏览器兜底）
```

- Live 是**第一优先来源**，但只在功能开关打开、插件已激活且发现声明有效时参与；不做后台扫描，不在聊天页触发。
- Live 文档首次 `render` 失败时，记录诊断并按上述顺序回退；一旦某个 Live 视图已成功展示，后续 `dispatch` 失败**不静默换成另一套契约**，而是保留当前只读视图并标注失败，避免用户在操作中途被换页。
- 三条来源产出的都是同一 `PluginSduiDocument` 结构，继续走同一个 `PluginSduiValidator` 与同一套 9 类区块渲染器；不存在“Live 专用 ViewType”。

---

## 决策

### 1. 严格沿用 SDUI v1 命名

Live 文档不另起协议前缀，字段名与既有 SDUI v1 保持一致：

| 契约点 | 决策 |
|---|---|
| 根版本 | 继续使用 `schemaVersion`，当前只接受整数 `1`；不引入 `schema_version`、`protocol` 等并行字段 |
| 数据源 | `sources[].kind` 在既有 `rpc` / `settings` 之外新增 `inline`；`inline` 源可带可选 `data` |
| 动作 | `actions[].kind` 在既有 6 类动作之外新增 `live_dispatch` |
| 区块 | **完全沿用** `SduiBlockTypes` 既有 9 类：`status_banner` / `metric_grid` / `quota_bar` / `key_value_list` / `segmented_switch` / `list_section` / `action_bar` / `external_link` / `settings_bridge` |
| 禁止 | 不新增 `markdown_summary`，不新增 ViewType，不新增布局/样式/脚本指令，不允许插件自带 XML |

`inline` 源示例：

```jsonc
{
  "schemaVersion": 1,
  "pluginPackage": "dsh-opencode-go",
  "pluginVersion": "0.5.3",
  "title": "OpenCode Go",
  "sources": [{
    "id": "live",
    "kind": "inline",
    "data": {
      "route": "/usage",
      "usage": { "weeklyRemainingUsd": 12.5 }
    }
  }],
  "tabs": [{
    "id": "usage",
    "label": "用量",
    "blocks": [{
      "type": "quota_bar",
      "label": "本周额度",
      "percentBind": "sources.live.usage.weeklyRemainingUsd"
    }]
  }]
}
```

约束：

- `inline` 只在 Live 文档中开放；静态清单、缓存与派生文档仍只接受 `rpc` / `settings`，避免把动态数据写进 `sdui-cache/`。
- `inline` 源必须省略 `endpoint`、`namespace` 与 `refreshIntervalSec`；`data` 可以缺省，缺省时绑定按空值处理。
- 单个 `inline.data` 序列化为 UTF-8 JSON 后不得超过 **128 KiB**；超出即整份文档 fail-closed。
- 绑定仍使用既有 `sources.<sourceId>.<path>` 形式，不引入新的绑定根。

`live_dispatch` 动作示例：

```jsonc
{
  "id": "save-account",
  "kind": "live_dispatch"
}
```

- `live_dispatch` 只允许出现在 Live 文档中；静态文档出现该 kind 直接拒绝。
- 动作目标固定为**当前 Live 命名空间**的 `<ns>/dispatch`，动作自身不得声明任意 `endpoint` / `url`。
- 表单值来自当前文档 `open_form` 的 `form.*` 绑定；Host 不把未声明字段透传给插件。
- 只有用户显式点击/提交才触发 `dispatch`；不得在页面加载、轮询、聊天流更新中自动派发。

### 2. 发现声明：`liveSdui`

`sduiDescribe/describe` 的响应可以**可选**增加：

```jsonc
{
  "liveSdui": {
    "namespace": "opencodeGo",
    "protocolVersion": 1,
    "initialRoute": "/usage"
  }
}
```

`liveSdui` 的出现必须同时满足以下条件之一：

1. **插件原生**：插件已经激活，并同时提供可调用的 `render` 与 `dispatch` 服务；
2. **官方适配器**：已激活的 `@dshmobile/sdui-adapters` 注册了 service key `dshmobileLiveSdui`，且对当前包名满足 `supportsPackage(packageName) === true`。

规则：

- 只有 `render` 或只有 `dispatch` 的服务**不构成** Live 声明；发现阶段即视为不可用，回退静态来源。
- `namespace` 必须是当前插件自身的命名空间，并通过 `PluginRpcEndpointValidator` 的命名空间/保留命名空间规则；不得指向 `sduiDescribe`、`settings`、`session` 等宿主保留命名空间。
- `protocolVersion` 当前只接受整数 `1`。它与文档根 `schemaVersion` 是两个层次：前者约束 `render` / `dispatch` 信封，后者约束 SDUI 文档。
- `initialRoute` 必须通过路由校验；缺省按 `/` 处理。
- 发现只发生在“功能开关打开 + 用户打开该插件面板 + 插件已激活”时；聊天页、后台任务与插件列表**不触发** Live 探测。
- `liveSdui` 缺失、格式非法或服务未激活时，视为“无 Live”，继续走静态清单/派生；不展示“即将支持”的假入口。

### 3. 双端点契约：`render` 与 `dispatch`

```text
Android 原生视图栈（只认 9 类区块与既有 XML 布局）
        ↑ document / effect
PluginSduiLiveCoordinator（DshMobile.Agent，Host-only）
        ↑ JSON RPC（8s / 15s 硬超时）
DSH 插件服务或 @dshmobile/sdui-adapters（guest 侧）
```

| 项 | `render` | `dispatch` |
|---|---|---|
| 端点 | `<ns>/render` | `<ns>/dispatch` |
| 触发 | 首次打开、路由切换、显式重试、冲突后重同步 | 用户点击/提交 `live_dispatch` 动作 |
| 硬超时 | **8 秒** | **15 秒** |
| 自动重试 | 无 | 无 |
| 并发 | 同一 `namespace` 串行，最多一个在途请求 | 同一 `namespace` 串行，不与 `render` 重叠 |
| 持久化 | 无 | 无 |

**`render` 请求/响应**

```jsonc
// 请求
{
  "route": "/usage",
  "stateToken": null
}

// 响应
{
  "document": { "schemaVersion": 1, "pluginPackage": "dsh-opencode-go", "...": "..." },
  "stateToken": "opaque-token"
}
```

- 首次 `render` 的 `stateToken` 可以缺省；之后 Host 带上当前令牌请求刷新。
- 响应 `document` 必须是完整、可独立校验的 SDUI v1 文档；不允许“补丁文档”或增量 JSON Patch。
- 响应令牌由 Host 原样保存，视为不透明字符串；不得把密钥、表单值或插件内部路径编码进令牌。

**`dispatch` 请求/响应**

```jsonc
// 请求
{
  "route": "/accounts",
  "actionId": "save-account",
  "stateToken": "opaque-token",
  "form": {
    "accountId": "abc",
    "apiKey": "***"
  }
}

// 响应
{
  "stateToken": "next-opaque-token",
  "fieldErrors": {
    "accountId": "该账号已存在"
  },
  "effect": {
    "kind": "replace",
    "route": "/accounts",
    "document": { "schemaVersion": 1, "...": "..." }
  }
}
```

- `form` 的键必须来自当前文档已声明的 `open_form` 字段；未知字段不进入请求。
- `fieldErrors` 是字段级回标：键必须是当前表单声明过的字段键，值为可直接展示的短文本；空对象/缺省表示清除旧错误。字段级错误显示在对应输入项下方，同时在表单顶部汇总一条可读提示，**不弹伪造成功的 Toast**。
- `effect` 缺省时按 `noop` 处理；任何无法识别的 `effect.kind` 都按无效文档拒绝。
- `document` 只在 `replace` / `push` 中可选携带；缺省时 Host 对目标路由调用 `render`。`pop` 不得携带 `document`。

**网关形参名与接收者约束（2026-12-02 真机踩坑后固化）**

- 宿主网关按源码参数名重建签名再校验，因此两个端点的服务实现必须使用**纯标识符形参**：
  - `render(packageName, route, params, locale)`
  - `dispatch(packageName, route, actionId, stateToken, payload)`
- 不使用 `package` 作为形参名：它是 ESM 严格模式保留字，模块顶层无法绑定。
- 不使用解构形参或带默认值的形参：与调用方键名失配会得到 `gateway/signature-invalid`，并在 UI 被折叠为 `Unsupported · plugin_sdui.live_render_failed`。对应 DTO（`LiveSduiRenderRequest` / `LiveSduiDispatchRequest`）以 `[property: JsonPropertyName("packageName")]` 固定线上键名。
- 适配器**不得使用 ECMAScript `#private` 成员/方法**：Cordis `getTraceable` 会把服务包装成 Proxy，`Reflect.apply` 的接收者是 Proxy 而非真实实例，访问私有字段会抛 `TypeError`，最终被网关归入 `gateway/internal`。需要共享逻辑时改用模块级函数（例如 `addAccount(tokenStore, accountsService, values)`），并由源码门禁禁止 `#` 私有成员声明。

### 4. `stateToken`、字段错误与内存路由栈

**`stateToken` 乐观锁**

- `render` 成功即签发新令牌；`dispatch` 必须回传当前令牌。
- 令牌缺失、过期或与 Host 当前值不一致时，返回稳定诊断 `plugin_sdui.live_dispatch_conflict`。
- 冲突时 Host **丢弃本次 dispatch 结果**，不自动重放写操作；只允许重新 `render` 同步一次，再由用户决定是否重新提交。这样避免重复扣费、重复保存或重复删除。

**路由栈**

- 路由栈只存在于 Host 内存，最大深度 **5**（含当前页）；进程退出、面板关闭或功能开关关闭即清空。
- 栈帧保存 `{ route, document, stateToken }`；不写 `sdui-cache/`，不写数据库，不写 SharedPreferences。
- `push` 在第 5 层再入栈时拒绝，返回 `plugin_sdui.live_stack_limit`，当前页面保持不变。
- `pop` 在根路由执行时视为无效 effect；不得把用户留在空白页或伪造上一页。
- 路由切换不得跨插件：当前栈只属于一个 `namespace` / package。

**`effect.kind` 五项枚举**

| `kind` | 语义 | 路由要求 | Host 行为 |
|---|---|---|---|
| `replace` | 替换当前栈顶 | 可省略；缺省保持当前 `route` | 用返回文档替换栈顶；无文档则对目标路由重新 `render` |
| `push` | 入栈新页面 | **必填**且必须通过路由校验 | 检查深度 ≤5 后入栈；无文档则 `render` |
| `pop` | 返回上一页 | 禁止携带 | 弹出栈顶，恢复上一帧的内存文档与令牌 |
| `pop_and_refresh` | 返回上一页并刷新 | 禁止携带 | 先弹出，再对恢复后的 `route` 调用 `render` |
| `noop` | 不导航，仅更新令牌/字段错误 | 禁止携带 | 保留当前文档与路由，只应用 `stateToken` / `fieldErrors` |

### 5. `PluginSduiValidator` 增量校验（L1–L6，fail-closed）

L1–L6 是 Live 文档的**增量层**，不替代既有 SDUI 全量校验（版本、包名、数量上限、绑定路径、RPC 白名单、表单、外链等）。任一层失败都整份拒绝，绝不“只渲染合法的部分”。

| 层级 | 校验内容 | 失败结果 |
|---|---|---|
| **L1 文档与上下文** | `schemaVersion == 1`；Live 文档必须由当前激活插件/适配器签发；`pluginPackage` 与发现来源一致；文档不得同时混用静态来源标记 | `plugin_sdui.live_invalid_document` |
| **L2 `inline` 源** | `kind == "inline"`；禁止 `endpoint` / `namespace` / `refreshIntervalSec`；`data` 为合法 JSON 值；单个 `data` 序列化 ≤**128 KiB**；`inline` 只允许 Live 文档 | `plugin_sdui.live_invalid_document` |
| **L3 `live_dispatch` 动作** | 只允许 Live 上下文；只允许当前发现声明的 `namespace` 白名单；不得声明任意 `endpoint` / `url`；动作 ID 必须被当前文档区块引用且唯一；静态文档出现即拒绝 | `plugin_sdui.live_invalid_document` |
| **L4 路由安全** | `/` 开头；总长度 **1..128**；字符集 `[A-Za-z0-9/_.-]`；禁止 `..`、控制字符、连续空白；不得为空或仅空白 | `plugin_sdui.live_invalid_document` |
| **L5 effect / 令牌 / 字段错误** | `effect.kind` 必须命中五枚举；`route` 仅允许出现在 `replace` / `push`；`push` 深度不得超 5；`fieldErrors` 键必须属于当前表单；`stateToken` 必须是字符串；冲突另报诊断 | `plugin_sdui.live_invalid_document` 或 `plugin_sdui.live_stack_limit` |
| **L6 敏感字段保护** | `secret_input` / `password` 的值、`render` / `dispatch` 原始载荷、`inline.data` 原文、`stateToken` 原文不得进入日志、崩溃报告、状态快照或磁盘；字段错误禁止回显提交值 | `plugin_sdui.live_invalid_document`（泄漏形态）或按安全策略直接拒绝 |

路由校验的正则表达为：

```text
^/[A-Za-z0-9/_.-]{0,127}$
```

该正则约束“总长 1..128（含前导 `/`）”；`..`、控制字符、连续空白另行显式拒绝。长度与字符集检查在 UTF-16 字符串上进行，避免代理对绕过。

### 6. 稳定诊断键

Live 链路只对外暴露以下 5 个稳定键；UI、日志与测试都不得临时造同义键：

| 诊断键 | 触发 | 用户可见行为 |
|---|---|---|
| `plugin_sdui.live_render_failed` | `render` 网络/服务/解析失败（非超时） | 保留上一份可用视图为只读，显示失败提示与“重试”；无可用视图则回退静态来源 |
| `plugin_sdui.live_timeout` | `render` >8s 或 `dispatch` >15s | 取消在途请求；不自动重试；提示超时并允许手动重试 |
| `plugin_sdui.live_invalid_document` | L1–L6 或既有全量校验失败 | 不渲染该文档；记录脱敏后的层级/计数，不记录原文；回退或保留上一份只读视图 |
| `plugin_sdui.live_dispatch_conflict` | `stateToken` 缺失/过期/不匹配 | 丢弃本次写结果，不重放；重新 `render` 同步后由用户重新提交 |
| `plugin_sdui.live_stack_limit` | `push` 超过深度 5 | 不改变当前页；提示无法继续深入；不自动替换栈底 |

诊断详情只允许包含层级、字段名、计数、耗时等**非敏感元数据**；不得包含表单值、令牌、插件返回的原始 JSON 或异常堆栈中的请求体。

### 7. Host-only 适配器边界

- 适配器是 DSH / Cordis 侧的服务，可由插件原生提供，也可由 `@dshmobile/sdui-adapters` 包装既有能力；Android UI 不加载、不执行适配器代码。
- Host 只通过既有插件扩展网关调用 `<ns>/render` / `<ns>/dispatch`，不开放任意 RPC 通道；`live_dispatch` 不是“任意方法调用”的别名。
- 适配器必须自行遵守上游权限、审批与配置写入规则；Live 协议不绕过 `settings` 审批、Accessibility 写门禁、SSH 主机密钥固定等既有安全约束。
- 适配器只返回 SDUI v1 文档与上述 effect 信封；不得返回 HTML、脚本、CSS、XML、图片二进制或任意布局指令。
- 一个适配器只能服务其声明支持的包；跨插件引用、跨命名空间路由与嵌套 Live 栈均不支持。

### 8. 安全与红线

1. **零 WebView / 零插件 JS**：不加载插件前端，不执行插件脚本或通用表达式；所有动态能力都收敛为“文档 + 导航效果”。
2. **零动态 ViewType**：只渲染 `SduiBlockTypes` 既有 9 类；不因 Live 文档新增控件、布局或 `markdown_summary`。
3. **文档不可信**：Live 文档与静态文档同级对待，L1–L6 + 既有全量校验全部通过才渲染；任一失败整份拒绝。
4. **不落盘**：Live 文档、`inline.data`、`stateToken`、表单值、`fieldErrors` 与路由栈**严禁写入 `sdui-cache/`** 或任何磁盘位置；静态缓存路径保持不变。
5. **不记录敏感载荷**：`render` / `dispatch` 请求与响应原文不入日志、不入快照、不入崩溃报告；仅记录脱敏计数、层级、耗时与诊断键。
6. **显式用户动作**：`dispatch` 只能由用户点击/提交触发；不在加载、轮询、聊天流更新或后台任务中自动派发；不自动重放冲突请求。
7. **资源上限**：单 `inline.data` ≤128 KiB、路由 1..128 字符、栈深 ≤5、`render` 8s、`dispatch` 15s、同命名空间串行；超限即失败，不放宽门禁。
8. **命名空间隔离**：只允许发现声明中的当前 `namespace`；不跨插件、不引用宿主保留服务、不接受文档自带命名空间覆盖。
9. **不伪造成功**：无文档、超时、冲突、栈满都显示稳定诊断；不用旧值冒充新值，不显示“已保存”而实际未写入。
10. **实验性默认关闭**：继续复用 `UiPrefs.ExperimentalPluginSduiEnabled`，默认 `false`；关闭时 Live 发现、`render` / `dispatch`、路由栈与 UI 全不启用，产品行为与 ADR-0046 / 静态 SDUI 现状一致。
11. **聊天页不扩权**：ADR-0046 + S1 的 `chatSlots` 不因本 ADR 获得 `live_dispatch` 或动态路由能力；对话流不发起 Live RPC。
12. **浏览器兜底不删除**：ADR-0036 继续保留在「更多」中且默认关闭；Live 真机跑稳前不做退场评审，不以“已有 Live”为由移除兼容模式入口。

---

## 后果与权衡

### 正面

- **补上 D1**：复杂配置、主从编辑、向导流可以拆成多个路由与文档，由插件返回下一屏，而不必为每种形态新增原生控件。
- **缓解 D6**：插件通过 `@dshmobile/sdui-adapters` 或原生服务即可提供 Live 契约，不再完全依赖 `jsonSchema` / `.d.ts` / 包内清单；上游不投影 schema 的插件也有表达路径。
- **不破坏既有边界**：仍是零 WebView、零插件 JS、9 类 native 区块、全 XML 布局；Host 统一校验/渲染/超时/脱敏。
- **静态链路可回退**：Live 是增量第一优先来源，失败时仍可走缓存/清单/派生；不要求所有插件一次迁移。
- **聊天与面板解耦**：对话流继续由 ADR-0046 + S1 负责，Live 只服务独立面板，避免两套卡片契约互相侵入。
- **可审计**：5 个稳定诊断键、固定超时、固定栈深、显式 effect 枚举，使故障定位与安全评审有确定边界。

### 负面（如实标注）

1. **插件作者成本上升**：需要提供 `render` / `dispatch` 或适配器声明；没有适配器的插件仍只能用静态文档，D1 不会自动消失。
2. **两套来源的维护面**：Live、缓存、清单、派生四层优先级需要在发现、回退与诊断上保持一致；任何一层行为漂移都会造成“同一插件不同入口不同页面”。
3. **状态不持久**：路由栈只在内存，进程重建/面板关闭即回到 `initialRoute`；不适合承载长事务草稿。
4. **延迟与失败面**：8s / 15s 是硬超时，弱网下 Live 首屏可能慢于静态缓存；失败时必须诚实降级或保留只读视图。
5. **写操作风险**：`live_dispatch` 可能触发插件侧写入；即使 Host 不绕过权限，仍需依赖插件正确实现幂等与授权，冲突重放被禁止但无法完全消除插件副作用。
6. **校验仍不能理解语义**：L1–L6 能挡住结构、路由、体量与敏感泄漏，但不能判断插件返回的“已保存”是否真实；不伪造成功是宿主底线，不是协议保证。
7. **适配器版本兼容**：`protocolVersion` 目前只有 1；未来扩展必须新增版本协商，不能靠字段试探。
8. **真机覆盖不完整**：2026-12-02 首轮真机已通过核心主链（Live 首屏 `stage=ok`、3 页签、字段级错误回标、`probe_models`、零敏感值外泄、零崩溃、零残留），但 `/accounts/<ref>` 二级路由、`push`/`pop`、冲突、超时、弱网、深色/横屏/大字体与进程重建仍无真机证据；不得以托管测试替代真机结论。

---

## 明确不做

- 不做插件自定义 JS / Canvas / 自绘 View / HTML / CSS，不做 WebView 内嵌面板。
- 不新增 `markdown_summary` 或任何第 10 类区块；不改 `SduiBlockTypes` 既有语义。
- 不把 Live 文档写入 `sdui-cache/`，不做离线 Live 回放，不做跨进程路由栈恢复。
- 不让 `live_dispatch` 变成任意 RPC 代理，不做跨插件动作、跨命名空间路由或嵌套 Live 栈。
- 不在聊天页、插件列表、后台任务中触发 Live 发现/`render`/`dispatch`；不改 ADR-0046 的 `chatSlots` 契约。
- 不以 Live 为由删除 ADR-0036 浏览器兼容模式；不在真机跑稳前做退场评审。
- 不做插件品牌化视觉；继续使用 Material 3 语义样式与既有 XML 布局。
- 不自动重放 `dispatch`，不在冲突后替用户重新提交写操作。

---

## 切片实施进度

| 切片 | 内容 | 状态 |
|---|---|---|
| **3.1 协议与 ADR** | 本文件：命名、发现声明、双端点、令牌/字段错误/effect/栈、L1–L6、诊断键、安全红线 | **完成（文档）** |
| **3.2 模型与校验** | `liveSdui` / `inline` / `live_dispatch` 模型与 JSON 源生成；`PluginSduiValidator` L1–L6；正反例与 128 KiB / 路由 / effect 边界测试 | **代码与单测已落地** |
| **3.3 Host 网关** | 发现合并、`render` / `dispatch` 超时与串行、`stateToken` 冲突、内存路由栈、5 个诊断键；托管测试与四类门禁 | **代码与单测已落地** |
| **4.1 视图栈与首个适配器** | Android 原生视图栈（复用 9 类区块与既有 XML）；表单字段级错误回标、内存返回栈；`dsh-opencode-go` Live 适配器与安装器；开关接线；无动态造控件 | **代码与单测已落地，托管验证全绿**（`PluginSduiLiveViewModelTests`、`SduiAdaptersPluginInstallerTests`） |
| **4.2 真机验收** | Android 17 / 厂商 ROM：默认关闭零回归、Live 首屏、主从/向导、冲突、超时、弱网、深色/横屏/大字体、进程重建 | **部分完成（2026-12-02，Xiaomi M2007J1SC / Android 17）**：Live 首屏 `stage=ok`、3 页签、字段级错误回标、`probe_models`、零泄漏/零崩溃/零残留通过；`/accounts/<ref>` 入栈与 Back `pop`、删除账号、冲突、超时、弱网、深色/横屏/大字体、进程重建**未真机覆盖** |

切片 3–4 的代码与新增单测已落地。2026-12-02 托管验证实测：全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（均为既有告警）；四套 .NET 测试合计 **2123 通过 / 0 失败 / 3 跳过**——`DshMobile.Core.Tests` 262 通过 / 0 失败 / 0 跳过、`DshMobile.Runtime.Tests` 1132 通过 / 0 失败 / 3 跳过（既有环境/平台条件跳过）、`DshMobile.Application.Tests` 189 通过 / 0 失败 / 0 跳过、`DshMobile.Agent.Tests` 540 通过 / 0 失败 / 0 跳过。同日首轮真机实测通过核心主链，但二级账号路由未覆盖，因此**不宣称 D1 已在产品上解决**，状态为「已接受 + 首轮真机通过核心主链」，不是「已交付」。

真机验收清单（2026-12-02，Xiaomi `M2007J1SC` / LineageOS / Android 17；证据见[真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)）：

- [x] 功能开关默认关闭时不触发 Live 发现（E3a 前序 `04a-pre-live.*` 为静态来源）
- [x] 打开面板后命中 Live 发现：`plugin_sdui.live pkg=dsh-opencode-go stage=ok ns=dshmobileLiveSdui route=/`
- [x] `render` 首屏按文档渲染 3 个页签（账号 / 用量 / 模型），无自动挂载的 `settings` 页签
- [x] Live 文档不落盘：`sdui-cache/` 未被改写（仅 `dsh-opencode-go@0.5.3.json`，mtime 早于本轮操作）
- [x] `dispatch` 字段级错误 `fieldErrors` 回标到输入框下方（`textinput_error`），表单不关闭
- [x] 敏感值不外泄：提交的密钥在 XML dump 与 logcat 中命中 0 次
- [x] `probe_models` 动作不伪造成功、点击后无崩溃
- [x] 崩溃扫描：`FATAL EXCEPTION` / `UnhandledException` / `MissingMethodException` 各 0
- [x] 数据面清理：`.dsh` 内无 `demo_live_0047` 残留
- [ ] `/accounts/<ref>` `push` 入栈（上游拒绝测试账号，未覆盖）
- [ ] 系统 Back 键 `pop` / 删除账号 `pop_and_refresh`（同上）
- [ ] `plugin_sdui.live_dispatch_conflict`（`stateToken` 冲突不重放）
- [ ] `render` 8s / `dispatch` 15s 超时与弱网行为
- [ ] 深色模式 / 横屏 / 大字体 / 进程重建后的栈与页面恢复

---

## 验证

### 托管与构建门禁（切片 3 的验收口径）

- `PluginSduiValidator`：L1–L6 每条至少一正一反；覆盖 `inline` 的 128 KiB 边界、禁止字段、静态文档拒绝 `inline` / `live_dispatch`、命名空间不匹配、路由长度 1/128/129、`..`、控制字符、`push` 第 5/6 层、非法 effect、未知 `fieldErrors` 键、敏感字段不回显。
- 协议层：`render` 8s / `dispatch` 15s 超时（假时钟/假网关）；同命名空间串行；冲突不重放；`pop` 恢复内存帧；`noop` 不导航；`pop_and_refresh` 重新 `render`。
- 序列化：`PluginSduiJsonContext` 对新增字段的 camelCase 往返与 Trim/AOT 注册；不得引入反射序列化。
- 回归（2026-12-02 实测）：全仓 `dotnet build DshMobile.slnx -c Debug -m:1 -p:UseSharedCompilation=false -p:BuildInParallel=false` **0 错误 / 0 警告**（均为既有告警）；四套 .NET 测试合计 **2123 通过 / 0 失败 / 3 跳过**（`Core` 262/0/0、`Runtime` 1132/0/3、`Application` 189/0/0、`Agent` 540/0/0）。`ToolOutputFormatterTests`、`ChatPluginSlotServiceTests` 随套件全绿；门禁 `XmlFirstUiGateTests` 3/3、`NoBusinessWebViewGateTests` 4/4、`TrimAndSerializationGateTests` 3/3、`ArchitectureBoundaryTests` 3/3、`CancellationAndFailureGateTests` 2/2；聊天主路径不新增 RPC/解析。
- 专项与 Node（2026-12-02 实测）：`PluginSduiLiveViewModelTests` 13/13、`SduiAdaptersPluginInstallerTests` 4/4；`node --check runtime-bundle/plugins/dshmobile-sdui-adapters/index.js` 通过；`node tooling/run-node-tests.mjs tests/guest` **74 通过 / 0 失败**。
- 当前进度：切片 3–4 的代码、新增单测与上述托管/Node 验证均已落地；2026-12-02 首轮真机实测通过核心主链（见下节「真机」）。托管测试与 Node 结果不能替代 Android 17 / 厂商 ROM 的真机结论；二级账号路由等未覆盖项如实保留为未验收。

### 真机

**首轮已执行（2026-12-02），核心主链通过；二级账号路由未覆盖。** 设备 Xiaomi `M2007J1SC` / LineageOS / Android 17（API 37）/ arm64-v8a、非 root；旁装包 `io.github.maiji1990.dshmobile.perf`（`install -r`，未 `pm clear`）；插件 `dsh-opencode-go@0.5.3`；宿主组件 `@dshmobile/sdui-describe@0.1.0` + `@dshmobile/sdui-adapters@0.1.0`。

- **通过**：Live 发现与首屏（`plugin_sdui.live pkg=dsh-opencode-go stage=ok ns=dshmobileLiveSdui route=/`，3 页签、无自动 `settings` 页签）；`sdui-cache/` 未被 Live 文档改写；`dispatch` 字段级 `fieldErrors` 回标且表单不关闭；提交密钥在 XML 与 logcat 命中 0 次；`probe_models` 点击无崩溃；`FATAL EXCEPTION` / `UnhandledException` / `MissingMethodException` 各 0；`.dsh` 无测试账号残留。
- **修复后复测**：本轮真机先暴露 2 个真实 Bug（SRC 形参签名拒绝解构/默认值形参 → `gateway/signature-invalid`；`getTraceable` Proxy 接收者下 `#private` 方法抛 `TypeError` → `gateway/internal`），修复为纯标识符形参与模块级 `addAccount(...)`，并补 Proxy 接收者回归与源码无 `#private` 门禁；另加 `plugin_sdui.live` 分阶段结构化日志（无载荷、无密钥）。
- **未覆盖（不得表述为真机通过）**：`/accounts/<ref>` `push` 入栈、系统 Back `pop`、删除账号 `pop_and_refresh`（上游 `opencodeGoAccounts` 拒绝测试账号，仅由 `sdui-adapters.test.mjs` 与 `PluginSduiLiveViewModelTests` 覆盖）、`stateToken` 冲突、8s/15s 超时、弱网、深色/横屏/大字体、进程重建、Honor PTP-AN10。
- 证据与逐项结论：[2026-12-02 真机报告](../migration/parity/2026-12-02-M2007J1SC-A17-s0-and-live-sdui-0047.md)、`artifacts/screenshots/live-sdui-2026-12-02/`。

---

## 未决问题

1. **`protocolVersion` 演进**：未来 2 版是否要求 `render` / `dispatch` 同时协商，还是按端点分别协商？当前只接受 1，先不引入协商失败矩阵。
2. **`inline` 的静态复用**：是否允许静态清单使用 `inline` 以减少 RPC？当前禁止，优先保证“动态数据不落盘”；若未来开放，必须单独评审缓存污染与陈旧态。
3. **`dispatch` 幂等键**：是否在协议层增加客户端幂等键，以降低网络重试导致的重复写？当前通过“禁止自动重放 + 冲突重同步”控制，未新增字段。
4. **字段错误长度与本地化**：`fieldErrors` 目前只约定“短文本、可展示”，未定死最大长度与语言；实现时应复用既有文本边界与 `SecretRedactor`，不另造规则。
5. **多窗口/多面板**：同一插件同时打开两个面板时，路由栈与令牌是否共享？当前按单面板内存栈设计，多窗口行为待切片 4 明确。
6. **适配器发布与签名**：`@dshmobile/sdui-adapters` 的版本、来源与完整性校验如何与插件安装器联动？本 ADR 只定义 service key 与 `supportsPackage`，发布链路另议。
