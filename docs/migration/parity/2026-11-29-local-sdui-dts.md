# 2026-11-29 · ADR-0038 输入 B：.d.ts 契约兜底本机真实包验证（Android 真机未接）

- **状态**：`.d.ts` 受限子集解析、运行时安全读取、describe 补齐与 `derived-dts` 来源标注完成；真实 `dsh-opencode-go@0.5.2` 已从 `plugin_sdui.derive_empty` 变为可落盘的 3 个只读 tab。**Android 17 真机未测**（本机 `adb devices` 为空）。
- **对象版本**：DSH CLI `0.2.2-rc.5`；`dsh-opencode-go@0.5.2` npm tarball，SHA-256 `d8e1a29bcd60e40b08ae3fd6971164cda5671dcb05a0778d1296490b37a45cff`；本地 Node `v22.23.3`；.NET SDK `11.0.100`；JDK Temurin 21。
- **关联**：[ADR-0038](../../ADR/0038-llm-free-sdui-derivation.md)、[上一轮 describe 证据](2026-11-29-local-sdui-describe.md)、[MIGRATION.md](../../MIGRATION.md)。
- **边界**：真实包仅解压到 `artifacts/` 临时目录用于读取声明和本机验证，验证后已删除；未把 tarball 或声明提交进仓库；未读凭据、未执行包源码（DSH 启动时会加载已安装插件，这是本机运行时验证的一部分）；未创建隐藏会话、未调用模型；未触发 SDUI `actions`。

## 1. 实际发布包的公开声明

`dsh-opencode-go@0.5.2` 的 tarball 中共 **45 个 `lib/types/**/*.d.ts`（约 348 KiB）**，其中 `lib/types/contracts.d.ts` 是契约主文件。实际声明提供了运行时所需的可确定信息：

```ts
declare module '@deepseek-ai/dsh-typert-protocol' {
  interface TypertRemoteNamespaceMap {
    opencodeGoModels: {
      read(): Promise<RemoteResult<GoModelCatalog>>;
      probe(input: ConnectionProbeInput): Promise<RemoteResult<ConnectionProbeResult>>;
    };
    opencodeGoUsage: {
      read(): Promise<RemoteResult<GoUsage>>;
      readAccount(ref: string): Promise<RemoteResult<GoUsage>>;
    };
    opencodeGoAccounts: {
      execute(command: AccountCommand): Promise<RemoteResult<SettingsWriteResult>>;
    };
    opencodeGoAnalytics: {
      read(query: AnalyticsQuery, signal?: AbortSignal): Promise<RemoteResult<AnalyticsReport>>;
      exportCsv(query: AnalyticsQuery, signal?: AbortSignal): Promise<RemoteResult<AnalyticsExport>>;
    };
  }
}
```

声明文件还给出 `GoModelCatalog` / `GoUsage` / `AnalyticsReport` / `AnalyticsQuery` / `ConnectionProbeInput` / `ConnectionProbeResult` 等接口、`extends`、`readonly` 数组、字符串字面量联合与可选属性。**没有**在声明里找到 `sduiDescribe` 的 JSON Schema；Schema 由 C# 从这些类型确定性投影，而不是从包源码或网络获取。

## 2. 真实 describe 与 .d.ts 的对应关系

在隔离的 `DSH_HOME` 中安装 0.5.2 与 `@dshmobile/sdui-describe`，启动真实 DSH 后调用 `sduiDescribe/describe`：

```text
schemaVersion=1 package=dsh-opencode-go endpoints=7
services=opencodeGoAccounts,opencodeGoAnalytics,opencodeGoModels,opencodeGoUsage
diagnostics=[]
resultSchemaError=codec_has_no_json_schema（全部 7 个端点）
opaqueParameters=5
```

实际 describe 的 5 个参数 wire 与 `.d.ts` 方法形参逐一相同：

| 端点 | describe wire | .d.ts 形参 | C# 结果 |
|---|---|---|---|
| `opencodeGoUsage/readAccount` | `ref` | `ref: string` | string schema |
| `opencodeGoModels/probe` | `input` | `input: ConnectionProbeInput` | object schema |
| `opencodeGoAccounts/execute` | `command` | `command: AccountCommand` | `oneOf` 8 变体 |
| `opencodeGoAnalytics/read` | `query` | `query: AnalyticsQuery` | object schema（accountRef/range/refresh） |
| `opencodeGoAnalytics/exportCsv` | `query` | `query: AnalyticsQuery` | object schema |

合并规则：**describe 是端点集合与 wire 的权威来源；`.d.ts` 只补缺失的 `jsonSchema`/`result`**。不新增 describe 未声明的端点，不改写 wire、必填、来源。

## 3. 真实端到端派生

用仓库生产类型 `PluginSduiDerivationService` + 真实 `DshRemoteGatewayClient`/`DshRemoteConnection` 连接同一真实 DSH，`.d.ts` 由本机安全读取路径提供：

```text
Found=True Source=derived-dts DiagnosticKey=null
tabs=opencodeGoUsage, opencodeGoModels, opencodeGoAnalytics
sources=usage/read, usage/readAccount, models/read, models/probe, analytics/read, settings
actions=[]（execute/exportCsv 不在 ADR 只读/变更动词白名单，未猜测为动作）
```

只读试跑实际调用了 5 个只读端点；`usage/readAccount`（空 `ref`）与 `analytics/read`（空 `accountRef`）返回 `gateway/input-invalid`，按 ADR 决策 4 降级为诊断，**其余源可用，文档仍落盘**，没有伪造数据、没有执行任何 action。`opencodeGoModels/read` 未进入失败诊断。

生成的 3 个 tab：

- Usage：`key_value_list` ×2 + `settings_bridge`；
- Models：`list_section` + `key_value_list`；
- Analytics：`list_section` ×2 + `key_value_list`。

## 4. 安全边界

- 只读 `<profile>/node_modules/<pkg>/lib/types/**/*.d.ts`，未命中时回退只读 DSH 层；路径逐段校验并拒绝越界符号链接（含 `lib/types` 内部文件链接）。
- 最多 64 个文件、单文件 256 KiB、总量 2 MiB；任一超限 fail-closed，不把截断内容交给解析器。
- 解析器不跟随 `import`、不访问文件系统、不联网、不执行包代码；只接受 ADR 的受限语法子集，无法确定的类型保持 opaque 或跳过。
- opaque 参数不再写入只读试跑/动作参数模板（避免把“不可确认”当成可调用输入）。

## 5. 测试与构建

| 命令 | 结果 |
|---|---|
| `dotnet test tests/DshMobile.Agent.Tests -c Debug --filter "FullyQualifiedName~PluginDtsContractReaderTests|FullyQualifiedName~PluginSduiDerivationTests"` | **31/31 通过** |
| `dotnet test tests/DshMobile.Runtime.Tests -c Debug --filter "FullyQualifiedName~ReadLocalDtsContracts"` | **3/3 通过** |
| `dotnet build src/DshMobile.Android/DshMobile.Android.csproj -c Debug -p:JavaSdkDirectory=/home/wangbc/.jdks/temurin-21` | **0 错误 / 50 既有警告** |

新增用例覆盖：

- 等价真实声明 → 7 端点、7 个结果 Schema、5 个参数 Schema；
- 畸形声明 → `dts_parse_incomplete`，不抛异常、不造端点；
- 缺少 `TypertRemoteNamespaceMap`、`keyof`/`unknown` → 稳定诊断、opaque；
- JSDoc `@pattern`/`@minimum`/`@maximum` → JSON Schema；
- describe 无 Schema + `.d.ts` → `derived-dts`、只读试跑只打读端点、写缓存；二次命中 `cache`；
- opaque 参数不进入 `ArgsTemplate`；
- Runtime 只读 `lib/types/**/*.d.ts`、`contracts.d.ts` 优先、拒绝越界符号链接、拒绝 256 KiB 以上文件。

## 6. 未验收 / 继续项

- **Android 17 真机**：`adb devices` 无设备；未安装/启动旁装 APK，未从详情页点「生成原生面板」，无截图或 logcat。真机证据待有 ADB 授权后补。
- **Account 动作**：`opencodeGoAccounts/execute` 的动词不在 ADR 的只读/变更白名单，面板目前不提供账号增删改动作；这是安全取舍，不是失败。是否把 `execute` 纳入 ADR 需要单独决策。
- **缓存来源元数据持久化 / npm 超时缓存 / 生产组合根审核**：按本轮范围未做。
