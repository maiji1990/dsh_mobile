# 真机测试方案：插件详情首屏（A 线）与原生面板零模型化（B 线）

- 设备基线：PTP-AN10 / Android 17（API 37）；`adb` 已连接
- 测试包：`io.github.maiji1990.dshmobile.perf`（旁装，避免覆盖原 App 数据）
- 日志：`adb logcat -d | grep -E 'perf |plugins list:'`（tag `DshMobile`）
- 关联：[ADR-0038](../ADR/0038-llm-free-sdui-derivation.md)、[ADR-0037](../ADR/0037-experimental-native-plugin-sdui.md)

---

## 0. 环境准备（每轮一次）

1. 构建 Debug APK：`JAVA_HOME=/home/wangbc/.jdks/temurin-21`，`-p:JavaSdkDirectory=…/`、`-p:ApplicationId=…perf`、`-p:EmbedAssembliesIntoApk=true`；
2. `adb install -r …-Signed.apk`；
3. 首次启动允许在线更新完成（Runtime 0.2.1 + DSH 0.2.2-rc.5，约 7 分钟）；
4. 安装 `dsh-opencode-go@0.5.2`，并保持「运行中」；
5. 原生面板已转正（ADR-0048）：已装插件详情页直接出现「原生插件面板」卡，无需开发者选项；对话页插件槽仍需开发者选项里的独立开关（默认关闭）。

每次测量前 `adb logcat -c`；测量后 `adb logcat -d | grep -E 'perf |plugins list:'`。

---

## 1. A 线：详情页首屏

### A-1 冷启动进入（应用刚启动后第一次）
- 步骤：启动 App → 设置 → 插件目录 → 已安装 → 搜索 `opencode` → 点 `dsh-opencode-go` 卡片；
- 期望：**首屏 < 2 s** 出标题/版本/描述/README（`IsPartial` 已发布），npm 元数据随后补齐；**冷进入首屏仍含一次 guest CLI**（2026-11-29 实测 1666 ms：inventory 1652 + local 12 + partial 2），不要按「毫秒级」验收；
- 证据：`plugin_detail.local`、`plugin_detail.partial` 两行出现在 `plugin_detail.catalog` 之前；首屏时进度条不阻塞。

### A-2 热进入（30 秒内返回再进）
- 期望：清单快照命中，**guest CLI 出现 0 次**；
- 证据：`plugins list:` 日志不再新增；`plugin_detail.inventory ms=0`，首屏 `inventory + local + partial` 合计 **0–10 ms**（2026-11-29 实测 1 ms）。

### A-3 npm 缓存
- 首次进入后 15 分钟内第二次进入：`plugin_detail.catalog < 50 ms`；
- 飞行模式再进：页面正常，版本/更新信息取缓存，不出现整页 spinner。

### A-4 去重
- 单次详情加载中：`pluginManager/listBundles ≤ 1`、`settings/describe ≤ 1`；
- 证据：`plugin_detail.bundle` 明显小于旧基线（1087 ms → 目标 < 200 ms）。

### A-5 回归
- 安装/卸载/启停插件后再次进入详情：数据为最新（缓存失效生效）；
- 配置字段仍可读写、乐观锁冲突提示不变；
- SDUI 卡片「清除缓存」仍可用。

### 基线（改造前，已测得）
| 场景 | 总计 | npm | inventory | bundle |
|---|---|---|---|---|
| 冷启动进入 | 6442 ms | 3431 ms | 1869 ms | 1087 ms |
| 热进入 | 5474 ms | 820 ms | 2809 ms | 1794 ms |

### 改造后（2026-11-29，同一台 PTP-AN10 会话内记录）
| 场景 | 结果 | 说明 |
|---|---|---|
| 首屏（`IsPartial` 发布） | **8 ms** | 本地包详情路径，进度条不阻塞 |
| bundle 补齐 | **151 ms** | 复用清单里的 bundle 名称，少一次 RPC |
| npm（15 分钟内第二次进入） | **0 ms** | 命中 `PluginCatalogCache` |
| inventory（首次，未命中快照） | **810 ms** | 仍是一次 guest CLI |
| inventory（快照命中） | **0 ms** | 30 秒窗口内「列表 → 详情」 |

**如实标注**：当轮 `adb logcat` 原始行未随仓库归档，设备随后断开（`adb devices` 为空）；表内数值是当轮输出的人工记录，重跑时请以现场 `grep 'perf plugin_detail'` 为准并归档原始行。另一次 npm 请求出现 12 s 超时，但发生在首屏发布之后，不阻塞首屏。设计与取舍见 [ADR-0039](../ADR/0039-plugin-detail-first-screen-fast-path.md)。

---

## 2. B 线：原生面板契约派生

### B-0 describe 通道预检（每次派生前自动执行）
- 每次点「生成原生面板」前，App 都会幂等检查并安装随包分发的 `@dshmobile/sdui-describe`；内容或补丁条目变化时提示「已安装接口描述组件；…重启 DSH 后可改用接口契约」；
- 检查 profile 补丁条目必须带 `inject: [typert]`（缺它时插件 Context 读不到 `ctx.typert`，网关只会返回笼统的 `gateway/internal`）；
- 证据：`cat <profile>/cordis.patch.yml` 含 `id: dshmobile-sdui-describe` 与 `inject: [typert]`；`sha256sum …/sdui-describe/index.js` 与仓库文件一致；
- 现场日志：`plugin_sdui.derive … describe=ok:7 endpoints=7`（修复后）或 `describe=gateway/internal`（未重启/未生效）。

### B-1 describe 通道
- 开启实验开关并重启 DSH 后，打开 `dsh-opencode-go` 详情 → 点「生成原生面板」；
- 期望：生成完成**不创建会话、不调用模型**；耗时以实测为准——首次派生包含只读试跑，2026-11-29 真机为 **2.8–5.7 s**（加试跑预算后 **4.2 s**），不是 500 ms；缓存命中/重开 <50 ms；
- 真实包预期：`dsh-opencode-go@0.5.2` 的 SRC codec 不投影 JSON Schema，describe 返回 7 端点但 Schema 全空 → 自动回退 `.d.ts`，最终来源为 **`derived-dts`**（3 个 tab：Usage / Models / Analytics），不是 `derived-describe`；
- 证据：`logcat` 无会话创建、无提示词；卡片显示「来源：包内类型声明（.d.ts）派生」；重开显示「已生成原生面板缓存（…来源：包内类型声明（.d.ts）派生）」。

### B-2 零模型
- 清空全部模型配置（或飞行模式）后重复 B-1；
- 期望：仍能生成并打开面板；不出现 `sdui.generator_unavailable`。

### B-3 按端点降级
- 打开面板，`analytics` 数据源（参数契约较复杂）预期失败；
- 期望：面板整体渲染成功，仅该数据源显示「不可用」，其余标签页正常；
- 证据：缓存文件仍存在；若全部 rpc 源失败则 `plugin_sdui.probe_failed` 且不落盘。

### B-4 不支持路径
- 选一个没有 `./typert` 导出、没有 `.d.ts` 契约、也没有 `dshmobile.sdui.json` 的插件；
- 期望：稳定诊断键（`plugin_sdui.describe_unavailable` / `plugin_sdui.derive_empty`）+ 可重试 + 「用浏览器打开」，不生成空面板；
- 证据：卡片显示对应中文文案，不出现整页 spinner，也不写缓存文件。

### B-5 渲染回归
- 9 类区块与 6 类表单字段至少各覆盖一次；
- 密码字段仍掩码、`FLAG_SECURE` 生效、`uiautomator dump` 读不到明文；
- `NoBusinessWebViewGateTests` / `XmlFirstUiGateTests` 保持通过。

---

## 3. 判定与留档

- 每轮把 `perf` / `plugins list:` / 诊断键原始日志贴入 `docs/migration/parity/<日期>-PTP-AN10-A17-perf.md`；
- 任一期望未达成即视为失败，不允许“看起来更快”口头通过；
- A 线与 B 线分别验收：A 可独立合入，B 依赖 describe 插件装载与 DSH 重启。
