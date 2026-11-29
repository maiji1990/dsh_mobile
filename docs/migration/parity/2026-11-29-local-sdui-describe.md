# 2026-11-29 · sduiDescribe/describe 契约通道本机真实运行时验证（Android 真机未接）

- **状态**：describe 通道修复完成；真实 DSH 运行时验证通过；**Android 17 真机未测**（本机 `adb devices` 为空，无设备）。
- **对象版本**：DSH CLI `0.2.2-rc.5`；`dsh-opencode-go@0.5.2`（npm tarball，SHA-256 `d8e1a29bcd60e40b08ae3fd6971164cda5671dcb05a0778d1296490b37a45cff`）；本地 Node `v22.23.3`；.NET SDK `11.0.100`；JDK Temurin 21。
- **关联**：[ADR-0038](../../ADR/0038-llm-free-sdui-derivation.md)、[测试方案](../../plan/SDUI-perf-and-derivation-test-plan.md)、[MIGRATION.md](../../MIGRATION.md)。
- **边界**：旁装测试 profile 曾位于 `artifacts/runtime/sdui-work/home`（仓库忽略目录，验证后已清理，避免留用户 profile 副本）；未改正式 App 数据、未清数据、未替换正式包；未创建隐藏会话、未调用模型、未触发 SDUI `actions`；日志中不记录 launch token / Cookie。

## 1. 现象与根因

真机此前点击「生成原生面板」后，`sduiDescribe/describe` 返回 `gateway/internal`。上报的 message 为：

```text
cannot get property "typert" without inject
```

根因有两层，均在 Host-only 插件侧，不在 DSH/Cordis 核心：

1. **调用上下文没有 `inject`**：Gateway 为每次 Remote 调用 `extend({ invocation })` 出独立 Context；`this.ctx.typert` 的属性读取按 Cordis 规则要求该 Context 声明过 `inject: ['typert']`，否则抛错。插件在 `describe()` 内直接读 `this.ctx.typert`，异常被 Gateway 的 `rpcFailure` 收敛为 `gateway/internal`。
2. **loader 不读 `export const inject`**：`cordis.patch.yml` 的 `insert` 条目才是 loader 的 entry options 来源；只在插件模块里 `export const inject = ["typert"]` 不足以让插件 Context 获得 `typert`。安装器旧版写入的条目没有 `inject: [typert]`，因此即使把读取移到插件 Context，仍会得到 `registry_unavailable`。

修复（`runtime-bundle/plugins/dshmobile-sdui-describe/index.js`、`src/DshMobile.Runtime/Plugins/SduiDescribePluginInstaller.cs`）：

- 在插件 `apply` 的 Context 上解析 registry，以闭包传给 Service；`describe()` 不再读调用上下文的 `this.ctx.typert`，注入缺失时返回稳定诊断 `registry_unavailable`，不再抛成 `gateway/internal`。
- 安装器写入的 `insert` 条目增加 `inject: [typert]`；对旧版已写入但缺 `inject` 的条目做幂等升级（保留其它 `inject` 项与注释），避免必须清 profile 才能修复。
- 端点归属不再只信 `record.model.services`：`dsh-opencode-go` 0.4.5/0.5.2 的 Typert 贡献是 `model.services: []` + `invocations`，旧逻辑会误判 `package_not_active`。现在模型有 services 时仍以模型为准，否则按生成式 id `<package>#<service>/<method>` 归属，再按 `ctx.get(service, true)` 过滤未激活 Service。
- codec 没有 `jsonSchema` 时补稳定 `jsonSchemaError = codec_has_no_json_schema` 并保持 `opaque: true`；不补造 Schema。

## 2. 真实运行时隔离与验证

### 2.1 常量探针（已删除，不在最终实现中）

临时把 `describe()` 改为常量 `{schemaVersion:1, package, endpoints:[], services:[], diagnostics:["probe"]}`，重启真实 DSH 后调用：

```text
POST /api/sduiDescribe/describe
{"type":"client-request","rpcId":"rpc-probe","method":"sduiDescribe/describe","payload":{"args":{"packageName":"dsh-opencode-go"}}}

=> {"ok":true,"value":{"schemaVersion":1,"package":"dsh-opencode-go","endpoints":[],"services":[],"diagnostics":["probe"]}}
```

结论：token 交换、请求 envelope、返回 envelope、`server-response` 解码均正常；`gateway/internal` 来自插件方法内部，而非传输/路由。

### 2.2 最终插件的真实契约

```bash
node tooling/sdui-describe-smoke.mjs \
  --dsh "$(command -v dsh)" \
  --dsh-home "$PWD/artifacts/runtime/sdui-work/home" \
  --package dsh-opencode-go
```

```text
SDUI_DESCRIBE_SMOKE_OK {"schemaVersion":1,"package":"dsh-opencode-go","endpoints":7,
"services":["opencodeGoAccounts","opencodeGoAnalytics","opencodeGoModels","opencodeGoUsage"],
"opaqueParameters":5,"endpointsWithResultSchema":0,"diagnostics":[]}
```

真实端点（7）：`opencodeGoUsage/read`、`opencodeGoUsage/readAccount`、`opencodeGoModels/read`、`opencodeGoModels/probe`、`opencodeGoAccounts/execute`、`opencodeGoAnalytics/read`、`opencodeGoAnalytics/exportCsv`。全部 `invocation.kind = direct`，未包含 stream / lookup 端点。

### 2.3 Agent 侧真实运行时派生

用仓库 `DshRemoteGatewayClient` + `DshRemoteConnection` 连接同一真实 DSH（`/connect` token 交换 + `POST /api`），再走 `PluginSduiDerivationService`：

```text
connected client=36
describe ok=True
contract endpoints=7 services=opencodeGoAccounts,opencodeGoAnalytics,opencodeGoModels,opencodeGoUsage
derive found=False diag=plugin_sdui.derive_empty source=- tabs=0 sources=0
errors=契约有 7 个端点，但没有可派生的只读或变更端点（结果 Schema 0 个，参数 Schema 0 个）。
```

**结论（如实）**：describe RPC 已通；但 `dsh-opencode-go@0.5.2` 的 SRC codec 没有投影 `jsonSchema`（包里 `jsonSchema:` 命中 0），也没有 `dshmobile.sdui.json`，因此派生按 ADR「缺失 Schema → opaque、不伪造区块」得到 `plugin_sdui.derive_empty`，**没有打开数据面板**。要打开 `dsh-opencode-go` 面板，需要后续的 `.d.ts` 兜底（ADR-0038 输入 B）或插件补 Typert JSON Schema；本轮未把 `.d.ts` 解析塞进 describe 通道。

## 3. 测试

| 套件 | 结果 |
|---|---|
| `DshMobile.Core.Tests` | 101/101 |
| `DshMobile.Application.Tests` | 162/162 |
| `DshMobile.Agent.Tests` | 318/318（含新增 schema-less 诊断用例） |
| `DshMobile.Runtime.Tests` | 1031 通过 / 2 既有跳过（`RemoteSshOpenSshTests`，Windows OpenSSH 相关） |
| `dotnet build DshMobile.slnx -c Debug`（Temurin 21 + Android SDK） | 0 错误 / 50 既有警告 |
| `node tooling/run-node-tests.mjs tests/guest` | 60/63；3 个失败均为既有 `startup-fs-cache-shim` 只读缓存用例（`readonly metadata ...`、`readonly .json/.yml ...`、`accessSync ...`），与本次改动无关；本机 `/tmp` 沙箱与只读前缀语义不匹配 |

新增/更新的托管用例：

- `SduiDescribePluginInstallerTests`：patch 条目含 `inject: [typert]`；旧条目缺 inject 时幂等升级；保留既有 `inject` 项；index.js 不含 `this.ctx?.typert`。
- `PluginSduiDerivationTests.Service_SchemaLessContract_ReportsMissingSchemasInsteadOfFakePanel`：真实 schema-less 契约返回 `derive_empty`，且诊断明确给出「结果 Schema 0 个」。

## 4. 未验收项

- **Android 17 真机**：`adb devices` 无设备，未安装旁装 APK、未重启设备 DSH、未从 UI 点「生成原生面板」。设备证据待有 ADB 授权后补。
- **打开 `dsh-opencode-go` 数据面板**：被 0.5.2 无 JSON Schema 阻断，需 `.d.ts` 兜底切片；本轮只验证到 describe 契约 + 派生判定。
- **零模型/飞行模式**：本机 profile 未配置模型，派生链路未创建会话；但未做真机飞行模式。
- **B-3 按端点降级、B-5 渲染回归**：未执行，依赖上一条的数据面板。

---

**2026-11-29 后续**：本条记录的「0.5.2 无 JSON Schema → derive_empty」已由 ADR-0038 输入 B（`.d.ts` 契约兜底）解决；真实包派生为 3 个只读 tab、来源 `derived-dts`。证据见 [2026-11-29-local-sdui-dts.md](2026-11-29-local-sdui-dts.md)。
