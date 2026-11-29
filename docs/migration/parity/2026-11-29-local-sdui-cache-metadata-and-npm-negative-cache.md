# 2026-11-29 · SDUI 缓存来源元数据 + npm 元数据超时负缓存（Android 真机未接）

- **状态**：两个切片均已实现并通过针对性单测；Android 项目仅做一次编译验证。**Android 17 真机未测**（ADB 环境无设备）。
- **关联**：[ADR-0038 决策 5](../../ADR/0038-llm-free-sdui-derivation.md)、[上一轮 .d.ts 证据](2026-11-29-local-sdui-dts.md)、[MIGRATION.md](../../MIGRATION.md)。
- **边界**：不重跑已验收的 DSH 0.2.2-rc.5 / dsh-opencode-go@0.5.2 通道，不重写 `.d.ts` 解析器，不改 SDUI v1 必填契约、渲染器与 512 KiB / 原子写安全限制。

## 1. 版本化 SDUI 缓存来源元数据

### 实际行为

- `PluginSduiDocument` 增加三个**可选**字段：`source`、`deriverVersion`、`contractHash`；缺失即 legacy。
- 派生成功落盘时写入真实来源（`derived-describe` / `derived-dts`）、当前 `PluginSduiDeriver.DeriverVersion` 与中间契约 SHA-256。
- 包内置清单落盘时强制写 `source=manifest`，并清掉清单里不可信的派生元数据（不能让清单冒充 derived / 触发版本失效）。
- 重新打开详情页命中缓存时不发起 describe、npm 或 guest CLI；UI 用文档持久化的 `source` 还原真实来源：
  - 首次 `derived-dts` 显示「已由包内类型声明（.d.ts）派生」；
  - 重开显示「已生成原生面板缓存（…来源：包内类型声明（.d.ts）派生）」；
  - 旧格式没有元数据时显示「版本化缓存」，不冒充 `derived-*`。
- 失效规则：
  - 缓存带 `deriverVersion` 且不等于当前派生器版本 → 删除并回退清单；
  - 调用方持有当前契约指纹、缓存也带 `contractHash` 且不一致 → 删除并回退；
  - 缓存无元数据 → 不删除、不重写，按 legacy 接受。

### 失效边界（不宣称全覆盖）

- 纯缓存首屏无法获得当前契约：不会为了比较哈希而跑 describe / npm / guest CLI。因此**同版本原地替换契约、且缓存没有当前指纹可比时不可观察**。
- 只有调用方显式把当前契约指纹传给 `PluginSduiStore.LoadAsync` 时才比较哈希；`PluginSduiDerivationService` 的缓存命中路径按首屏约束不传指纹。
- 无元数据的 legacy 文件按兼容要求不自动删写，因此不受 `deriverVersion` / `contractHash` 失效覆盖。
- 哈希只基于派生器实际消费的 `PluginContract`（确定性序列化后的 SHA-256），不持久化契约原文、路径或隐私数据。

### 变更位置

- `src/DshMobile.Agent/Sdui/PluginSduiModels.cs`：可选元数据字段。
- `src/DshMobile.Agent/Sdui/PluginContractFingerprint.cs`：契约稳定指纹。
- `src/DshMobile.Agent/Sdui/PluginSduiStore.cs`：元数据读写、manifest 来源覆盖、版本/哈希失效、legacy 兼容。
- `src/DshMobile.Agent/Sdui/PluginSduiDerivationService.cs`：派生落盘写入来源/版本/哈希。
- `src/DshMobile.Android/Plugins/PluginDetailFragment.cs`：缓存命中时显示持久化的真实来源。

## 2. npm 元数据超时负缓存

### 实际行为

- 成功详情缓存保持 15 分钟 TTL；超时失败另走默认 30 秒、最多 64 条的进程内负缓存。
- 负缓存只在 `DshFailureCode.Timeout` 时写入；用户/调用方取消原样抛出，不写负缓存；其它失败如实返回且不缓存。
- 命中负缓存时仍返回原始超时失败（UI 显示真实失败），只是短时间内不重复请求 registry。
- 过期后自动复查；成功写入会清掉同包旧负缓存；`Invalidate(packageName)` 同时清成功与失败缓存。
- 本地详情文档、README 与 settings 首屏路径不变；远端元数据仍只是增强信息。

### 生产构造路径核查

只存在一个实际组合根，且已显式启用清单/配置快照：

- `src/DshMobile.Android/Bridge/AgentConnectionScope.cs:94`：`new PluginInventoryService(..., cacheEnabled: true)`。
- `src/DshMobile.Android/Bridge/AgentConnectionScope.cs:35`：应用级 `PluginCatalogCache`（成功 + 超时负缓存共享）。
- `src/DshMobile.Android/Bridge/AgentConnectionScope.cs:119`：`CreatePluginDetailViewModel()` 复用同一 inventory service 与 catalog cache。
- `src/DshMobile.Android/Bridge/BridgeHost.cs:65`：应用级 `AgentConnectionScope`；远程 SSH 只替换网关/会话，插件详情仍走该作用域。
- 未发现第二处生产 `new PluginInventoryService`；测试中的默认 `cacheEnabled=false` 构造不属于生产组合根。

### 变更位置

- `src/DshMobile.Agent/Engines/PluginCatalogCache.cs`：短 TTL、有界负缓存与失效。
- `src/DshMobile.Agent/Presentation/PluginDetailViewModel.cs`：统一 `GetCatalogDetailAsync`，成功/超时缓存接入，取消不缓存。

## 3. 测试与构建

| 命令 | 结果 |
|---|---|
| `dotnet test tests/DshMobile.Agent.Tests -c Debug --filter "FullyQualifiedName~PluginSduiCoreTests|FullyQualifiedName~PluginSduiDerivationTests|FullyQualifiedName~PluginCatalogCacheTests|FullyQualifiedName~PluginDetailViewModelTests"` | **74/74 通过** |
| `dotnet test tests/DshMobile.Agent.Tests -c Debug --filter "FullyQualifiedName~PluginCatalogCacheTests|FullyQualifiedName~PluginDetailViewModelTests|FullyQualifiedName~PluginInventoryAndViewModelTests|FullyQualifiedName~PluginInventoryServiceTests"` | **46/46 通过** |
| `dotnet build src/DshMobile.Android/DshMobile.Android.csproj -c Debug -p:JavaSdkDirectory=/home/wangbc/.jdks/temurin-21` | **0 错误 / 46 既有警告** |

新增用例：

- 旧格式无元数据缓存加载、且不重写文件；
- 缓存命中时按持久化 `source` 展示真实来源，legacy/伪造来源回退为 cache；
- manifest 缓存持久化 `source=manifest`，清掉不可信派生元数据；
- `deriverVersion` 不匹配 → 失效回退清单；
- `contractHash` 不匹配 → 失效；同指纹命中；legacy 无哈希仍接受；
- 契约指纹同输入稳定、输入变化即变化、输出不含契约原文；
- 成功详情 15 分钟 TTL、超时负缓存 30 秒 TTL、过期复查、有界淘汰、成功/失败互相清理；
- 详情页超时后短 TTL 内不重复请求、过期后复查；调用方取消不写负缓存。

## 4. 未验证 / 受限制

- **Android 17 真机未测**：未安装/启动旁装 APK，未从详情页观察 `derived-dts` 首次与重开来源文案，无截图或 logcat。
- **UI 来源映射只经编译**：`PluginDetailFragment` 的分支没有 Android 仪器测试或截图级验收。
- **负缓存为进程内**：App 进程重启后不保留；只有超时进入负缓存，其它网络错误不缓存。
- **缓存哈希失效需调用方提供当前指纹**：派生编排的纯缓存命中不重跑 describe，因此不承诺发现同版本原地契约替换。
- 未重跑真实 DSH / dsh-opencode-go 端到端；沿用 2026-11-29 已验收的 describe / derived-dts 证据。
