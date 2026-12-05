# 2026-12-04 · PTP-AN10 / Android 17 · `dsh-opencode-go` 新增账号（Live 面板契约修复 + 升级自愈）

- **设备**：HONOR PTP-AN10（`PTP_AN10` / `HNPTP`，adb `AN6B024B01054420`），Android 17（API 37），root 可用（KernelSU）
- **App**：账号添加时 `0.1.1-preview.3`（10103）；2026-12-05 复查时已更新到 `0.1.1-preview.5`（10105），账号与凭据**在升级后保留**
- **插件**：`dsh-opencode-go@0.5.4`
- **结论**：新增账号在真机**成功**；过程中修掉两个缺陷（后者不修则修复永不生效）

## 1. 症状

原生面板「新增账号」提交后只显示「操作未完成（InvalidState），请稍后重试」，凭据库无任何 `DSH_OPENCODE_GO_ACCOUNT_*` 记录。

## 2. 取证

| 观察 | 证据 |
|---|---|
| 旧适配器把用户输入当上游 `id` | 设备上 `node_modules/@dshmobile/sdui-adapters/index.js` = 32,303 B / `13194d75…` / `accountRef` 出现 14 次 |
| APK 内嵌的已是新适配器 | 仓库同文件 = 33,557 B / `3e1cc107…` / `accountRef` 0 次 |
| 面板横幅给出上游原话（preview.3 的 UI 修复生效） | `uiautomator` dump：`账号服务调用失败，未确认写入成功。`（`sdui_feedback_text`）——旧适配器把 `opencode` 当 `id`，上游 `parseAccountCommand` 抛错后被适配器 catch |
| 上游真实契约 | `dsh-opencode-go@0.5.4` `lib/index.js`：`const id = randomUUID().replaceAll("-", "")`；`execute({ kind:"add", id, name, key, plan })`；`ownsAccountCredential` 用 `^[a-f0-9]{32}$` 辨识自有凭据 |
| 安装器本身正常 | 插件详情 →「重新派生」后文件立即变为 33,557 B / `3e1cc107…`（11:22），页面提示「重启 DSH 后可改用接口契约」 |
| 重启后契约生效 | 停 DSH → 启动 → 重开面板，「新增账号」表单变为 **名称 / API Key / 套餐**（`uiautomator`：`sdui_form_select_label`=套餐、`sdui_form_select_btn`=Go ($10)），旧字段「账号标识」消失 |

## 3. 两个缺陷

1. **契约错位**（[PR #147](https://github.com/maiji1990/dsh_mobile/pull/147)）：适配器把用户填的「账号标识」当上游 `id`。上游 `id` 是随机 32 位十六进制、由插件生成；用户可见的是 `name`。
2. **升级不自愈**（[PR #152](https://github.com/maiji1990/dsh_mobile/pull/152)）：`EnsureSduiHostPluginsInstalled()` 只在插件详情页派生面板时调用，升级 APK 后直接打开原生面板会一直跑旧适配器。

## 4. 文件级证据（2026-12-05 由 `AN6B024B01054420` 直接读取）

`profiles/web/cordis.patch.yml` 中插件设置（密钥不在其中）：

```yaml
- id: opencode-go
  name: dsh-opencode-go
  config:
    accounts:
      - id: 22efec75c6bb402886581464dc120439
        name: opencode
        apiKeyEnv: DSH_OPENCODE_GO_ACCOUNT_22EFEC75C6BB402886581464DC120439
        plan: go
    apiKeyEnv: DSH_OPENCODE_GO_ACCOUNT_22EFEC75C6BB402886581464DC120439
    goPlan: go
```

`.dsh/.credentials.yaml` 的 `refs` 段存在同一引用（值即 API Key，此处不记录）：

```
ref: DSH_OPENCODE_GO_ACCOUNT_22EFEC75C6BB402886581464DC120439
```

三点与契约一致：`id` 是 32 位十六进制；`apiKeyEnv` 前缀确认为 `DSH_OPENCODE_GO_ACCOUNT_` + `id.toUpperCase()`；`plan` 取 `go`。

同一文件里 `agent-default-model` 的 `provider` 已是 `dsh-opencode-go`（`model: deepseek-v4.1-flash`），说明该账号已被选为默认渠道。

## 5. 升级保留

账号在 `0.1.1-preview.3` 上创建；2026-12-05 设备已运行 `0.1.1-preview.5`（10105），上述设置与凭据仍在——App 升级未清数据。

## 6. 验证

- 表单契约：见上表 `uiautomator` dump（套餐下拉存在、默认 `Go ($10)`）
- 提交结果：**账号添加成功**，并有第 4 节的文件级证据
- 托管侧：`tests/guest` 76/76（含 32-hex id、name/plan 透传、hex 详情路由）、Application 208/208

## 7. 仍未覆盖

- **删除账号**：上游 `remove` 只按 `apiKeyEnv` 定位，而账号列表接口未公开时原生面板拿不到 `apiKeyEnv`，需在插件设置页操作；
- 多账号与容灾回退未在真机验证。
