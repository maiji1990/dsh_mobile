# 2026-12-23 · M2007J1SC / Android 17 · 真实模型全链路真机实测与两处缺陷修复复验报告

## 1. 头部与被测产物

| 项目 | 内容 |
| --- | --- |
| 日期 | `2026-12-23` |
| 代码基线 | `codex/webui-w00-baseline`（`aeccb66` + 本次两处真机缺陷最小修复） |
| 真机设备 | `4bf97d61`（`M2007J1SC` / LineageOS Android 17 / API 37 / `1080 × 2340` / `440 dpi`） |
| 隔离包（修复前） | `io.github.maiji1990.dshmobile.webcheck`（SHA-256 `81DB72D1022FCCACD0F53D75F5D928FE1CD825D80E33253891BA3BE2D62BD1E0`） |
| 隔离包（修复后） | `io.github.maiji1990.dshmobile.webcheck`（`134,790,279` B，SHA-256 `0AAB3FBF007566347858C295DFCFED8E3EC4C7FC7854B71F8719582083CA21D7`） |
| 真实模型（只读） | `DeepSeek-V4.1-Flash`（推理等级 `High`，访问模式 `工作区内修改`） |
| 隐私与安全约束 | 全程未读取或输出 `.credentials.yaml` / API Key / `token=` / Cookie；全部审批仅点击「拒绝」；新建独立测试会话，不改动用户既有会话与账号 |

## 2. 真机发现的两处真实运行时缺陷与最小修复

1. **W09 图片上传被 `worker-src 'none'` CSP 阻断（`portal-lab event=csp-other`）**：
   - **现象**：修复前在真机选中合法 64×64 PNG（`live_red_square.png`、`中文样本图.png`）后均卡在「重试上传」，`发送消息` 保持 `enabled=false`，logcat 连续报 `portal-lab event=csp-other`。
   - **根因**：DSH `0.3.0-rc.3` 的 `@deepseek-ai/dsh-client-file-upload` 通过同源内存 `blob:` Worker 执行 `POST /api/session/uploadFileBinary`，被 `LoopbackPortalProxy.cs:1095` 的 `worker-src 'none'` 拦截。
   - **修复**：`src/DshMobile.Runtime/Hosting/LoopbackPortalProxy.cs` 将受限容器 CSP 的 `worker-src 'none'` 最小放宽为 `worker-src blob:`，同时在 `AllowedInContainer` 与 `LoopbackPortalProxyTests` 继续强约束 HTTP `Sec-Fetch-Dest: worker / serviceworker / sharedworker` 一律 `403` 拒绝（仅放行同源内存 `blob:` 上传 Worker，不放行任何网络 Worker 或 Service Worker）。
2. **W10-A3 聊天正文 `target="_blank"` 外链未弹出原生外链确认框**：
   - **现象**：修复前点击模型回复中的 `https://example.org` 未拉起外部浏览器（安全），但也没弹出原生外链确认对话框。
   - **根因**：官方前端聊天外链带 `target="_blank"`，在 `SetSupportMultipleWindows(true)` 下走 `Chrome.OnCreateWindow` 而非 `ShouldOverrideUrlLoading`，原实现直接传入 `null` 拒绝。
   - **修复**：`diagnostics/PortalLab/PortalSurface.cs` 的 `Chrome.OnCreateWindow` 仅在 `gesture && !dialog` 且命中锚点 `HitTestResult.SrcAnchorType / SrcImageAnchorType` 且通过 `PortalExportPolicy.ClassifyNavigationOrDownload(..., isNewWindow: false) == ExternalHttpConfirm` 时路由至 `scope.ConfirmLink(hit.Extra, true)`，仍返回 `false` 绝不创建第二窗口。

## 3. 真实模型全链路实测结果汇总

### 3.1 W05-A1 / T03：真实模型单次发送与切页恢复（通过）

- 新建测试会话单次发送 `Reply only W05_LIVE_OK with no extra text.`：
  - 模型准确返回 `W05_LIVE_OK`（用时 `6s`，`215 tok/s`），节点统计严格为 `userHits=1`、`assistantHits=1`、`doneHits=1`（无双写、无重复发送）。
  - 执行「工作区 → 对话」与「Home → 切回前台」后，消息计数与 UI 树一致保留，`stage=navigate=0`、`FATAL=0`、`ANR=0`。

### 3.2 W05-04 / W05-A2：双通道审批拒绝零写入实测

- **DSH 沙箱越界提权审批（通过）**：在 `工作区内修改` 下请求写入 `/tmp/w05_deny_probe.txt`：
  - 网页准确弹出 DSH 审批卡（`等待审批` / `拒绝` / `允许一次`），实测点击 **`拒绝`**；
  - 模型明确回报用户拒绝提权且未尝试绕过；设备核查 `/tmp/w05_deny_probe.txt` 严格 `No such file or directory`（零写入，`FATAL=0`）。
- **设备写工具（`ui_press_key`）边界**：手机无障碍默认关闭（`accessibility_enabled=0`），`files/logs/relay.log` 行数保持 `126 -> 126`，模型明确报告工具不可用且未发生设备写入。

### 3.3 W09-A1 / W09-A2：真实图片「选择 → 上传 → 真实发送」三阶段复验（修复后全部通过）

- 推送 2 张 64×64 合法 PNG 至 `/sdcard/Download/dsh_w09_reverify/`：
  1. **`live_red_square.png`（纯红，`242 B`）**：选择 → 自动上传完成（**`cspHits=0`**，无「重试上传」）→ 输入提问后 `发送消息 enabled=true` → 单次发送（`userHits=1`、`doneHits=1`），`1s` 后模型精确识别回复 **`Red`**（`103 tok/s`），消息气泡可见原图预览入口。
  2. **`中文样本图.png`（纯蓝，`244 B`）**：选择 → 自动上传完成（**`cspHits=0`**，中文名无乱码）→ 单次发送，`1s` 后模型精确识别回复 **`Blue`**（`108 tok/s`）。
- 结合前序免账号实测中「原生单选提示」「取消选择器 `portal-image=0`」「伪装 GIF `fake_gif.png` 拒绝 `portal-image=0`」，核定勾选 **`W09-A1`**、**`W09-A2`**。

### 3.4 W10-A1 / W10-A2 / W10-A3：真实非空会话 SAF 导出与外链确认取消（全部通过）

- **SAF 导出取消**：`/export` 弹出原生确认框 `"导出会话及子会话 ZIP？可能含敏感信息，上限 64 MiB。"` → `PickActivity` 按 `KEYCODE_BACK` 取消 → `/sdcard/Download/` 零新增、`cache/` 零残留、`FATAL=0`。
- **SAF 真实导出落盘**：保存为 `/sdcard/Download/DSH-session.zip`（**`23,131` B**，合法 PKZIP 头 `50 4b 03 04`），解压含 `session.v4.jsonl`（`84,620` B），核对含 `W05_LIVE_OK` 且敏感串命中严格全为 `0`（`dsh-auth-=0`、`__dshmobile_portal=0`、`sk-=0`、`apiKey=0`、`token==0`），核验后已删除清理。
- **外链点击确认与取消（修复后复验通过）**：点击模型回复中的 `https://example.org` 成功弹出原生确认框 **`在系统浏览器中打开？` / `https://example.org/` / `取消` / `打开`**；点击 **`取消`** 后保持 `MainActivity` 前台、未拉起外部浏览器、原会话可继续操作、`FATAL=0`。
- 据此核定勾选 **`W10-A1`**、**`W10-A2`**、**`W10-A3`**（W10 全部 `7/7` 完成）。

### 3.5 W13-A1 / W14 只读复核

- **W13 长内容**：10 列宽表格 + 138 字符单行代码块 + 10 段中文长文流式渲染正常，上滑阅读历史静置不强行弹回底部。
- **W14 插件页**：完整加载 10 个插件条目与 6 个 48dp 开关，零崩溃。

## 4. 设备洁净状态与宿主回归

- 测后 `/sdcard/Download/dsh_w09_reverify`、`/sdcard/Download/DSH-session*` 全部清理完毕；`cache/portal-image-*.tmp` 计数 `0`；`shared_prefs/dshmobile-ui.xml` SHA-256 维持 `8e531cb927789c2bd4b3bb0eb3173f2272008238cb49c912d0ce0c987d900095`；`FATAL=0`、`ANR=0`。
- 本次新增勾选 `W09-A1`、`W09-A2`、`W10-A1`、`W10-A2`、`W10-A3` 共 5 项，清单总计更新为 **81 / 140**（实施 **57 / 80**，验收 **24 / 60**，剩余 **59** 项）；发布口径仍维持 `HOLD_DEFAULT`。
