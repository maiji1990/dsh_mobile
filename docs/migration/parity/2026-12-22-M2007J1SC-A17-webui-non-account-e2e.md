# 2026-12-22 · M2007J1SC / Android 17 · HEAD `9f09057` 免真实账号全链路真机实测报告

## 1. 头部与被测产物

| 项目 | 内容 |
| --- | --- |
| 日期 | `2026-12-22` |
| 代码基线 | `codex/webui-w00-baseline` HEAD `9f09057`（含 W01–W19 全量切片） |
| 真机设备 | `4bf97d61`（`M2007J1SC` / LineageOS Android 17 / API 37 / `1080 × 2340` / `440 dpi`） |
| 隔离包（覆盖升级） | `io.github.maiji1990.dshmobile.webcheck`（`134,790,279` B，SHA-256 `81DB72D1022FCCACD0F53D75F5D928FE1CD825D80E33253891BA3BE2D62BD1E0`） |
| 常规净构建 Release 包（旁装验证后卸载） | `io.github.maiji1990.dshmobile`（`48,855,828` B，SHA-256 `4ACFE7C0BFEA1DA2C6B69A1AB5D0DBD31FB5413A7EA93B73E687890B11A3204D`，门禁 `7/7`） |
| 测试范围 | **除真实账号登录与真实模型发送外的全部真机能力**（覆盖 W01/W04/W05/W06/W07/W08/W09/W10/W11/W12/W13/W14/W15/W16/W17/W18） |
| 总体结论 | **未发生任何应用崩溃（`FATAL=0`）或 `ANR=0`**；核心通道、渲染器实杀恢复、安全区/IME、附件拒绝、原生关闭增强零补丁差异及常规包原生默认均稳定通过，**可进入下一阶段真实账号实测**；发布口径仍维持 `HOLD_DEFAULT`（P3 中位数 `2437 ms > 1500 ms`） |

## 2. 第一批真机实测（覆盖升级、W04、W05/W06、W07/W08、W11）

### 2.1 覆盖升级保留数据与冷启基线（W01 / W08 / W17）

- `adb install -r` 将 `webcheck` 从 `2026-12-21` 旧包升级至 HEAD `9f09057` 新包，升级前后 `shared_prefs/dshmobile-ui.xml` SHA-256 保持 **`8e531cb927789c2bd4b3bb0eb3173f2272008238cb49c912d0ce0c987d900095`**，`files/runtime` 与 `files/user-data` 完好无损。
- 首次冷启动：`LaunchState=COLD`，`TotalTime=1079 ms`，`WaitTime=1081 ms`，`FATAL=0`，`ANR=0`。
- 进程基线：1 个应用进程 + 1 个绑定 WebView 渲染进程（`sandboxed_process0`）+ 2 个 `libproot.so`（keepalive + wrapper）+ 1 个 `node`；`/proc/<node_pid>/environ` 确认 `DSH_PERMISSION_MODE=workspace-write`。

### 2.2 W04 回环边界与脱敏复核

- 探测回环代理 `127.0.0.1:39289`：
  - 无 Cookie `GET /` → `401 Unauthorized`
  - 错 `Host: evil.example:1234` → `403 Forbidden`
  - 错 `Origin: https://evil.example` → `403 Forbidden`
  - 伪造 `/__dshmobile/launch?nonce=00000000000000000000000000000000` → `403 Forbidden`
  - 全部响应 `Set-Cookie=0`、`dsh-auth-=0`、`WWW-Authenticate=0`、`Location=0`。
- 脱敏扫描：`dumpsys notification --noredact`、`dumpsys activity intents`、`files/logs/relay.log` 中 `token=` / `dsh-auth-` / `__dshmobile_portal=` / `nonce=` 均 `0`；源码复核 `DshHost.cs:1357` 与 `HostingSupport.cs:25,38` 确认 `proc-dsh: dsh web:` 输出一律经 `LogRedactor.Redact` 将真实令牌替换为字面量 `token=***`（无明文令牌泄露）。

### 2.3 W05 / W06 单进程、受管补丁与手动停机恢复

- 设置与快速控制面板准确展示 `运行控制 · 运行中`、`DSH 已就绪` 与 `"只读观察不可用，网页任务状态未知，已暂停空闲自动停机。"`。
- 点击「停止」后 `libproot.so`（`2 -> 0`）与 `node`（`1 -> 0`）彻底退出且等待 10 秒无自动重启；点击「启动 DSH」25 秒内恢复就绪。
- 停机再启前后 5 个关键文件 SHA-256 100% 保持不变（`web-primary-managed.yml`、`cordis.patch.yml`、`package.json`、`sdui-describe/index.js`、`sdui-adapters/index.js`）。

### 2.4 W07 / W08 `PortalSurface` 复用、安全返回与实杀渲染器恢复

- 键入草稿 `w08_draft_check`（不发送），连续 **5 轮「对话 ↔ 工作区 ↔ 设置」+ 5 轮「Home 后台 ↔ 切回前台」**：草稿全程保留，单一渲染进程与单组 `proot/node` 未变，`portal-lab stage=navigate=0`、`stage=commit=0`、`FATAL=0`。
- 对话页按 `KEYCODE_BACK` 安全退至桌面（`release=view`），未回到含票据 `/__dshmobile/launch`，未停止健康 DSH。
- **真实强杀 WebView 渲染进程（`kill -9` 对应 `SandboxedProcessService0:2`）**：
  - `PortalSurface` 捕获 `Renderer process crash detected (code -1)`，进入 `release=failure`，**未死循环重载**，**未误杀健康 `proot/node`**，`FATAL=0`、`ANR=0`；
  - 原生恢复卡片正常渲染（`"网页进程已退出。未提交的草稿未恢复，请重试或在设置中改用浏览器。..."`）；
  - 通过设置页「重新加载对话」后 `editable=2309 ms` 干净恢复。
- 测试工具限制：`adb shell am send-trim-memory` 在 Android 17 上对带前台服务进程被 AMS 拒绝（`IllegalArgumentException`）。

### 2.5 W11 `SafeAreaImePolicy`、横竖屏与系统字体缩放

- **竖屏（`1080×2340`）**：闲置 `WebView` 高 `2019` → 弹起键盘（`ime=909`）收紧至 `1341`（`2340 - 90 - 909`，单层无双扣，输入区与发送按钮均在键盘上方）→ 收起键盘精确还原 `2019`（零底部残留空白）。
- **横屏（`2340×1080`）**：单侧原生 `nav_rail`（无双侧栏），闲置内容高 `990` → 弹起键盘（`ime=717`）收紧至 `273`（`990 - 717`，输入区与发送按钮可见无遮挡）→ 收起并旋回竖屏后草稿保留、`FATAL=0`。
- **系统字体缩放（`font_scale` `1.3` / `2.0`）**：对话页与设置页均零崩溃、零重叠截断、核心按钮可点击；记录 1 项观察项——设置页（`MoreFragment`）在 `font_scale=2.0` 时维持 `1.3` 档位尺寸未继续放大（无截断，交互正常）。测完已恢复 `font_scale=1.0` 与原始旋转设置。

## 3. 第二批真机实测（W09、W10、W12–W14、W15、W16、W17 净包 Release）

### 3.1 W09 附件选择器、取消与伪装魔数样本（不发送）

- 在 `/sdcard/Download/dsh_w09_samples/` 准备 `sample_ok.png`、`测试附件_中文.png`、`fake_gif.png`（`GIF89a` 伪装 PNG 扩展名）；对话页 `/` 菜单触发原生「文件授权」确认框（明确提示单选限制与 8 MiB PNG/JPEG 范围）并拉起系统 `PickActivity`：
  - **取消选择器（`KEYCODE_BACK`）**：返回原页无悬挂，`cache/portal-image-*.tmp` 计数 **`0`**，`FATAL=0`；
  - **伪装文件 `fake_gif.png`**：被 `PortalFiles` 拦截拒绝（无预览生成），`cache/portal-image-*.tmp` 计数 **`0`**，`FATAL=0`；
  - **合法小图与中文名 PNG**：仅前端预览、未点发送；生成 `0600` 权限临时文件。
  - **观察项**：仅点前端「移除图片」chip 时临时缓存仍驻留，直至触发「重新加载对话」（页面卸载/重建）后 `cache/portal-image-*.tmp` 严格归 **`0`**。测完已彻底删除测试样本目录。

### 3.2 W10 导出与外链（免登录/禁发送受限）

- 在空白会话及只读历史会话测试斜杠「下载日志 export」与插件说明入口：因禁发送与未登录态未产生真实导出流或外链跳转，无弹窗崩溃，`FATAL=0`，原会话可继续操作；真实导出文件写入与外链确认取消待登录后可触发场景补测。

### 3.3 W12 / W13 / W14 原生关闭增强→重启零补丁差异与官方插件页对照

- **W12-A3 真机实测通过**：原生「设置」关闭「插件与对话手机适配」→ 停机 → 重启 DSH，核实新 `/proc/<node_pid>/cmdline` **完全移除 `--patch .../dshmobile-web-responsive/enable.yml`**（与基础 WebUI 相比 `--patch` 差异为 **`0`**），且官方对话页与插件页正常打开。
- **开启 vs 关闭 `uiautomator` 实测尺寸对照（`1dp ≈ 2.75px`，`48dp = 132px`）**：
  - 对话页侧栏按钮：`132×138px`（开）vs `77×83px`（关）；
  - 官方插件列表「刷新/添加插件」：`137×132px`（开）vs `93×88px`（关）；「语音输入」开关：`132×134px`（开，达 48dp）vs `99×58px`（关）；
  - 「终端」插件详情「返回插件」：高 **`132px`**（开，达 48dp）vs 高 **`52px`**（关）。
- 恢复开启开关并重启 DSH 后，`dshmobile-ui.xml` SHA-256 精确回到 `8e531cb9...`，`--patch .../enable.yml` 恢复生效。

### 3.4 W15 新包 `9f09057` 性能实测与四进程 PSS

- **P3 显式「重新加载对话」3 轮实测**：
  - Round 1（新启首轮）：`commit=382 ms`、`document=1814 ms`、`editor-found=1933 ms`、**`editable=12098 ms`**
  - Round 2：`commit=360 ms`、`document=1831 ms`、`editor-found=1949 ms`、**`editable=2437 ms`**
  - Round 3：`commit=328 ms`、`document=1717 ms`、`editor-found=1845 ms`、**`editable=2307 ms`**
  - 3 轮中位数 `editable=2437 ms`（仍 `> 1500 ms` 预算），继续维持 `HOLD_DEFAULT`。
- **P4 5 轮「工作区 → 未回收对话页」**：全部 `stage=navigate=0`、`stage=commit=0`。
- **四进程实际 PSS（`dumpsys meminfo TOTAL PSS`）**：
  - `webcheck` App：`555,675 KiB`
  - WebView 沙箱渲染进程：`185,912 KiB`
  - PRoot keepalive / wrapper：`1,010 KiB` / `1,992 KiB`
  - Node DSH：`237,796 KiB`

### 3.5 W16 远程 SSH 入口与 fail-closed 边界

- 进入设置「远程主机」（`RemoteActivity`，`Displayed +137ms`）：界面清晰展示 Android Keystore 不可导出公钥、首次指纹核对说明与「远端 DSH 无法使用本机 `ui_*`」，**无任何远程内嵌入口**；返回后本机 `proot/node` 未重启，`FATAL=0`。

### 3.6 W17 / W07 / W18 常规净包 Release APK 旁装冷启验证

- 安装净构建签名 Release 包 `io.github.maiji1990.dshmobile`（SHA-256 `4ACFE7C0BFEA1DA2C6B69A1AB5D0DBD31FB5413A7EA93B73E687890B11A3204D`）并冷启动：
  - `LaunchState=COLD`，`TotalTime=551 ms`，`WaitTime=553 ms`，`FATAL=0`，`ANR=0`；
  - 保持 **原生默认入口**（空态显示原生引导「在线下载运行环境 / 本地导入运行环境包」）；
  - `Release MainActivity WebView nodes=0`，系统未拉起任何归属该包的 WebView 沙箱进程。
- 验证后已立即卸载 `io.github.maiji1990.dshmobile`，确认设备仅保留完好的 `io.github.maiji1990.dshmobile.webcheck`。

## 4. 核定更新与剩余待测项

- 结合 W12 25 轮资源计数归零测试与本轮真机原生关闭→重启 `--patch` 零差异及控件还原实测，核定勾选 **`W12-A3`**（总计 **76/140**：实施 **57/80**，验收 **19/60**，尚有 **64** 项未勾选）。
- 其余验收项按严格诚实口径保留 `[ ]`，待下一阶段（真实账号登录后实测真实发送/双审批/插件业务写入/真实导出与外链、P3 优化及 30 轮采样、双 SSH 主机实测、已签名历史发布覆盖升级）闭环。
