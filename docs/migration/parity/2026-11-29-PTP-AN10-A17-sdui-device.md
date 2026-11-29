# 2026-11-29 · PTP-AN10 / Android 17 真机：SDUI 契约派生端到端（A 线首屏 + B 线面板）

- **状态**：真机核心路径**通过**——契约派生生成面板、面板渲染、按源降级、缓存来源标注、describe 通道修复与安装器升级全部有现场日志/截图；**B-2 飞行模式、B-5 无障碍掩码、B-4 不支持路径未执行**（如实标注）。
- **设备**：PTP-AN10（HONOR），Android 17（API 37），USB ADB。
- **对象版本**：DSH CLI `0.2.2-rc.5`；`dsh-opencode-go@0.5.2`；旁装包 `io.github.maiji1990.dshmobile.perf`（Debug、`EmbedAssembliesIntoApk=true`，原 App 数据未动）；JDK Temurin 21、.NET SDK 11.0.100。
- **关联**：[ADR-0038](../../ADR/0038-llm-free-sdui-derivation.md)、[ADR-0039](../../ADR/0039-plugin-detail-first-screen-fast-path.md)、[测试方案](../../plan/SDUI-perf-and-derivation-test-plan.md)、[MIGRATION.md](../../MIGRATION.md)。
- **边界**：只旁装 Debug 包、只在测试 profile 内安装 `@dshmobile/sdui-describe`；未改正式 App 数据、未清数据；未创建隐藏会话、未调用模型；面板 actions 为空（未执行任何写操作）；日志不记录令牌与 Cookie（令牌在 App 日志中已掩码为 `***`）。
- **构建差异（如实标注）**：真机安装的 APK 建于 20:27，与最终代码只差「派生前安装器调用移到后台线程」这一处（Android 项目编译通过、未再重装），不影响本页的派生/渲染结论。

## 1. 首屏（A 线，ADR-0039）

同一页面、同一进程内的两次进入（`adb logcat -d | grep 'perf plugin_detail'`）：

```text
# 冷进入（App 刚启动，清单快照未命中）
20:06:06.550  plugins list: 1 packages (gate 0 ms, exec 748 ms)
20:06:06.623  perf plugin_detail.inventory ms=1652 total=1652
20:06:06.636  perf plugin_detail.local ms=12 total=1664
20:06:06.637  perf plugin_detail.partial ms=2 total=1666
20:06:07.114  perf plugin_detail.bundle ms=476 total=2142

# 热进入（列表 → 详情，快照与 npm 缓存命中）
20:10:09.256  perf plugin_detail.inventory ms=0 total=0
20:10:09.257  perf plugin_detail.local ms=1 total=1
20:10:09.257  perf plugin_detail.partial ms=0 total=1
20:10:09.709  perf plugin_detail.bundle ms=452 total=453
20:10:09.709  perf plugin_detail.catalog ms=0 total=453
20:10:09.709  perf plugin_detail.settings ms=0 total=454
```

结论：**首屏 = inventory + local + partial**。快照命中时 **1 ms** 发布首屏（此前会话记录 8 ms，同量级）；未命中时首屏受 guest CLI 影响为 **1666 ms**（相对改造前 6442 ms 仍有数量级改善，但**不是** 8 ms——ADR-0039 已按两种情形分别标注）。bundle 稳定在 ~450 ms，catalog/settings 命中缓存后为 0 ms。

截图：`04_detail_cache_source.png`（详情页，含来源文案）。

## 2. 面板生成（B 线，ADR-0038）

### 2.1 第一次点击「生成原生面板」：describe 失败 → .d.ts 兜底成功

设备当时安装的是上一轮遗留的旧插件（`index.js` 13,272 B，SHA-256 `cdf5a832…4f01`），`cordis.patch.yml` 条目也缺 `inject: [typert]`。点击后：

```text
20:22:13.393  plugin_sdui.derive pkg=dsh-opencode-go version=0.5.2 found=True source=derived-dts              diag=- describe=gateway/internal endpoints=7 ms=2829
```

- 面板**成功生成**（`.d.ts` 兜底），来源 `derived-dts`，3 个 tab；
- `describe=gateway/internal` 证明 describe 通道当时确实不可用（旧插件 + 缺 `inject` 的叠加效果），且失败没有被吞掉，而是降级并留痕；
- 本次点击同时触发**主动安装器**：写入当前插件（SHA-256 `008fe479…1a54c`，与仓库 `runtime-bundle/plugins/dshmobile-sdui-describe/index.js` 一致），并把补丁条目升级为：

```yaml
- insert:
    - id: dshmobile-sdui-describe
      name: '@dshmobile/sdui-describe'
      inject: [typert]
```

- UI 如实提示：「已安装接口描述组件；当前面板由包内类型声明派生，重启 DSH 后可改用接口契约。」（旧实现的提示只在派生失败时出现；本轮把安装提前到派生前，否则 `.d.ts` 一成功就永远不会修复 describe 通道。）

### 2.2 重启 DSH 后：describe 通道恢复

强制停止 App 后重新启动（DSH `gen=13`，`host: ready in 3.8 s`），清除缓存再派生：

```text
20:24:02.376  plugin_sdui.derive pkg=dsh-opencode-go version=0.5.2 found=True source=derived-dts              diag=- describe=ok:7 endpoints=7 ms=5692
```

- `describe=ok:7`：**真机上 describe 通道可用**，返回 7 个端点（与 2026-11-29 本机真实 DSH 结论一致）；
- 来源仍为 `derived-dts`：`dsh-opencode-go@0.5.2` 的 SRC codec 不投影 JSON Schema，describe 只给端点与 wire，Schema 必须由 `.d.ts` 补齐——与 ADR-0038 决策 2 的实施补充一致，不是故障；
- 未再出现重启提示（安装器判定 `UpToDate`）。

### 2.3 试跑时延：预算生效，但目标未达成

同一构建加入「单源 4 s / 整体 10 s」试跑预算后再派生：

```text
20:32:34.381  plugin_sdui.derive pkg=dsh-opencode-go version=0.5.2 found=True source=derived-dts              diag=- describe=ok:7 endpoints=7 ms=4194
```

- 派生总耗时 **2.8–5.7 s**（预算前）、**4.2 s**（预算后），主要耗在顺序只读试跑（`opencodeGoModels/probe` 走外部模型列表，最慢）；
- 测试方案里「首次 <500 ms」的目标**未达成**，已按实测改写：缓存命中/重开 <50 ms，首次派生 = describe + `.d.ts` 解析 + 只读试跑。

### 2.4 面板渲染与按源降级

```text
标题：dsh-opencode-go
来源：包内类型声明（.d.ts）
tabs：opencodeGoUsage / opencodeGoModels / opencodeGoAnalytics
Models：真实模型列表（HungerG Free、DeepSeek V4.1 Flash 1017、DeepSeek V4 Pro、GLM-5.3、Grok 4.7、Muse Spark 1.2 Contributor）
失败源（红色卡片，逐条）：
  opencodeGoAnalytics_read  gateway/input-invalid
  opencodeGoUsage_read      opencode-go/usage-unavailable
  opencodeGoUsage_readAccount gateway/input-invalid
设置桥：配置 / opencode-go / Enabled（开）、Free Enabled（关）
```

- **B-3 通过**：3 个数据源失败，面板整体照常渲染，Models 真实数据可用，其余 tab 可切换；
- `settings_bridge` 在真机渲染为开关行（只读展示，未做写操作）；
- 3 条失败卡片同屏置顶，视觉上偏吵；这是现状（每个失败源一条），不是缺陷但可优化。

截图：`01_panel_models.png`、`02_panel_usage.png`、`03_panel_analytics.png`、`05_panel_after_restart.png`。

### 2.5 缓存与来源持久化（ADR-0038 决策 5）

```text
文件：files/user-data/.dsh/dshmobile/sdui-cache/dsh-opencode-go@0.5.2.json（2.7 KiB）
{"source":"derived-dts","deriverVersion":1,"contractHash":"f8eaccba…f790b",
 "tabs":["opencodeGoUsage","opencodeGoModels","opencodeGoAnalytics"]}
```

重进详情页（非本次内存结果）：

```text
已生成原生面板缓存（插件 v0.5.2，来源：包内类型声明（.d.ts）派生）。
```

- 来源元数据落盘并在重开时还原，未冒充 `derived-describe`；
- 同版本第二次进入不再触发 describe / guest CLI（见 §1 热进入的 `catalog 0 ms`、`settings 0 ms`）。

## 3. 未执行 / 未验证（如实标注）

- **B-2 零模型/飞行模式**：本轮未切飞行模式；证据仅为「面板生成链路无会话创建、无提示词请求」（`logcat` 无 `session` 相关行）。守门用例在托管测试中覆盖，但**没有真机飞行模式证据**。
- **B-4 不支持路径**：未挑选无 typert 且无 `.d.ts` 的插件实测诊断键与「用浏览器打开」。
- **B-5 渲染回归**：面板只有 `list_section` / `key_value_list` / `settings_bridge`，没有表单与密码字段，因此**无障碍掩码、`FLAG_SECURE`、`uiautomator` 明文检查本轮不适用**，沿用 ADR-0037 的真机证据。
- **首次派生时延**：4.2 s（预算后），未达到原 <500 ms 目标；见 §2.3。
- **Actions**：`opencodeGoAccounts/execute` 不在动词白名单，面板没有动作按钮；未执行任何写操作。

## 2.6 入参分级复测（`deriverVersion` 2，2026-11-29 22:04）

同一设备、同一插件，重装含分级规则的 Debug 包后复测。缓存按版本自动失效（详情页直接回到「尚未生成原生面板」），重新派生：

```text
22:04:19.329  plugin_sdui.derive pkg=dsh-opencode-go version=0.5.2 found=True source=derived-dts              diag=- describe=ok:7 endpoints=7 skipped=2 ms=5250
```

落盘文档（`files/user-data/.dsh/dshmobile/sdui-cache/dsh-opencode-go@0.5.2.json`）：

```text
deriverVersion: 2
sources: opencodeGoUsage/read, opencodeGoModels/read, opencodeGoModels/probe, settings
tabs:    opencodeGoUsage[key_value_list,settings_bridge]
         opencodeGoModels[list_section,key_value_list]
         opencodeGoAnalytics[status_banner]
```

面板现场：

- **两张 `gateway/input-invalid` 红卡消失**（`analytics/read`、`usage/readAccount` 不再自动加载），只剩 1 张 `opencode-go/usage-unavailable`（未配置 API key，业务状态，按设计保留）；
- Analytics tab 显示「此页数据需要额外参数 / 需要：query.accountRef；当前版本暂不支持按需查询。」（`status_banner`，无假数据）；
- Models tab 仍渲染真实模型列表；
- 首次派生 **5250 ms**，与修复前同量级——最慢的 `models/probe` 仍是 Tier 1，红卡消失不代表性能问题已解。

截图：`06_panel_after_tier_gating.png`、`07_analytics_needs_params.png`、`08_models_after_tier_gating.png`。

## 2.7 业务/空态中性展示复测（2026-11-29 22:32）

同一面板重新打开后，`opencode-go/usage-unavailable` 不再是红色「数据加载失败（opencode-go/usage-unavailable）」：

```text
暂无可用数据
暂时没有可用数据。可能尚未配置账号，或服务当前不可用。
```

- 容器色为中性 surface（非 errorContainer），标题与正文均无技术错误码；
- 协议/输入错误（如 `gateway/input-invalid`）仍走红色技术诊断，由 `PluginSduiViewModelTests.InitializeAsync_BusinessStateFailure_RendersNeutralEmptyStateWithSettingsShortcut` 锁定；
- 截图：`09_business_empty_state.png`。

### 「去配置」跳转复测（22:55）

- Usage tab（本身含 `settings_bridge`）：业务卡**不显示**「去配置」（已在该页）；
- 切到 Models tab：业务卡显示「去配置」；点击后**切回 Usage tab**，可见「配置 / opencode-go / Enabled …」，按钮消失；
- 截图：`10_settings_shortcut_on_models.png`、`11_after_settings_jump.png`。

## 3.1 后续修复（`deriverVersion` 2）

本页 §2.4 的两条 `gateway/input-invalid` 已在派生期修复：需要真实账号标识的只读端点不再生成 `autoLoad` 源，也不再拿 `""` 硬调；`probe` 的入参从「写满 optional 空串」收敛为 `{"input":{}}`。真机复测见 §2.6。

## 4. 证据文件

```text
artifacts/screenshots/sdui-derivation-2026-11-29/
  01_panel_models.png          面板 Models tab（真实数据 + 3 条失败源）
  02_panel_usage.png           Usage tab
  03_panel_analytics.png       Analytics tab（空数据 + 分组区块）
  04_detail_cache_source.png   详情页：缓存来源文案
  05_panel_after_restart.png   describe 修复后的面板（settings_bridge 可见）
```
