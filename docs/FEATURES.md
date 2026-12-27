# 功能矩阵（FEATURES）

状态取值：`未开始` / `进行中` / `POC` / `通过（附证据）` / `受限（原因）` / `不可用（原因）`。
**只有附真机证据的条目才能标“通过”。**

- 本机 PRoot 5.1.107.105 已在 Honor PTP-AN10 上做[原生程序、Git 和 DSH 启动对照](migration/parity/2026-12-26-PTP-AN10-A17-proot-105/README.md)。[新版 01 复测](migration/parity/2026-12-26-PTP-AN10-A17-proot-105/statx.md)通过两类错误回退校验，启动仍慢于 .90。计时不包含 WebView 或模型首字。
- [chroot（Root）](CHROOT.md) 复用已安装的 Debian、工作区和 WebUI。[小米 M2007J1SC 真机报告](migration/parity/2026-12-27-M2007J1SC-A17-chroot/README.md)覆盖临时 adbd Root、应用 UID 降权、取消和停机、WebView 文档及 WebSocket、与两个 PRoot 版本的配对计时。[解锁前台复测](migration/parity/2026-12-27-M2007J1SC-A17-chroot-webui/README.md)覆盖启动按钮、信任确认、首屏输入、真实模型对话与工具调用。该机 `read`、`grep` 可用，`bash` 被命令沙箱检查拦截。系统 su、其他内核和 16 KiB 页设备仍待验收。
- [Droidspaces（Root）](DROIDSPACES.md) 为实验性本地执行后端，复用原 WebUI、会话、凭据和工作区。需预置专用容器，应急 PTY 仅在 PRoot 可用。[PTP-AN10 真机检查](migration/parity/2026-12-26-PTP-AN10-A17-droidspaces/README.md)显示内核缺少 PID、IPC 命名空间。兼容设备的 WebUI 和性能待验收。

> **PR-10（[ADR-0018](ADR/0018-remove-dshbox.md)）后**：App 只有 C# 实现。下表的真机证据大多采集于 PR-10 之前（旧桥 / DSHBox 实现，或当时开发者可选的
> C# 路径）；C# 成为唯一实现后的真机复验按负责人决定跳过，只有单测与模拟器冒烟（见 [MIGRATION.md](MIGRATION.md) 第 6 节）。
>
> **证据时代标记（vNext PR-00，2026-11-16 复核，详见 [VNEXT_STATUS.md](VNEXT_STATUS.md)）**：「真机·当前 C#（11-16）」= PR-10 之后的 C# 唯一实现在
> Honor PTP-AN10 / Android 17 上的两次验收（[产品界面](../migration/parity/2026-11-16-PTP-AN10-A17-product-ui.md)、
> [续测](../migration/parity/2026-11-16-PTP-AN10-A17-runtime-relay-dark-landscape.md)；Debug 构建，早于 maiji1990/dsh_mobile#41）；
> 「**待复测**」= 只有 PR-10 之前的真机证据；「**待测**」= 从未真机验证。证据列保留原始记录。

## 引擎能力（方案 4.1）

| 功能 | 状态 | 证据 / 备注 |
|---|---|---|
| DSH 启动与停止 | 通过（真机·当前 C#（11-16）） | 导入→启动→READY 18.5 s→停止，无孤儿进程；见 COMPATIBILITY.md「M2 运行时」 |
| `web` profile | 通过（真机·当前 C#（11-16）） | `--dump-config` 44.6 KB；运行中的 DSH `GET /` → 401（launch token 鉴权生效）；App 内 WebView 承载官方 WebUI 已通过（TASK-006） |
| `headless` profile | 受限（需模型凭据） | `--dump-config`、`--help` 通过；真实一次性任务需模型 API Key，未验证；E2E 驱动已就绪（vNext PR-07 `dsh-e2e.mjs`，真机待执行） |
| `sdk` profile | 握手通过（真机·当前 C#（11-16），模式探测）；会话待测 | JSON-RPC `initialize` → `deepseek-harness-sdk-runtime`，`shutdown` → `{}`，exit 0；会话/提示需模型凭据，未验证 |
| `sdk-minimal` profile | 握手通过（真机·当前 C#（11-16），模式探测）；会话待测 | 同 sdk 握手（initialize 5.1 s） |
| `acp` profile | 握手通过（真机·当前 C#（11-16），模式探测）；会话待测 | ACP v1 `initialize` → `deepseek-harness-acp`、能力声明；stdin EOF 正常退出 0；会话/提示需模型凭据，未验证 |
| `plugin` 命令 | 由 DSH 提供 | App 原生插件页已移除。保留 DSH 使用的随包 pnpm `11.1.2`，Node `26.13.1` 工具链见 [真机记录](../migration/parity/2026-11-17-PTP-AN10-A17-plugin-node26.md) |
| Cordis profile / bundle / patch | 部分 | 五个 shipped profile 的 `--dump-config` 均成功合成；patch / bundle 切换未测 |
| Model Providers / 凭据 | 未开始 | |
| Session / Resume / Fork | 未开始（真机） | 需模型凭据；WebUI 已可承载；跨进程续接由 PR-07 驱动检查（headless / sdk / acp），真机待执行；默认工作区创建失败已修复（`xdg-user-dir`，真机待验） |
| 工具调用与审批 | 未开始 | |
| Subagent / Agent Team | 未开始 | |
| Bash / PTY / 子进程 | 保留 DSH 所需运行时及开发者选项中的 PTY 自检 | **原生终端按 [ADR-0041](../ADR/0041-native-terminal-termux-port.md) 重新以 C# 移植引入（实施中：PR-TERM-0 文档已立，代码自 PR-TERM-1 起；未上机前不宣称可用）**；语义着色（OSC 133 分区 + 只读渲染叠加层，[ADR-0046](../ADR/0046-terminal-semantic-highlighting.md)）**真机通过（2026-12-01 M2007J1SC / Android 17，见 [记录](../migration/parity/2026-12-01-M2007J1SC-A17-terminal-semantic-highlighting.md)）**：命令/高危旗标/输出规则/备用屏跳过/三主题/开关均验证，CJK 宽字符与远程降级未覆盖。历史真机 PTY 证据见 [PTY 自检](../migration/parity/2026-11-12-PTP-AN10-A17-terminal-pty.md) |
| 文件、工作目录、附件 | 部分：浏览 / 受保护 `.dsh` 通过（真机·当前 C#（11-16））；SAF 导入导出**待复测**（仅 PR-10 前）；附件 / 下载未实现；vNext PR-09 工作台（多选、复制 / 移动 / 回收站撤销、冲突感知编辑、zip / tar）已实现，仅单测，**真机待测** | 文件页浏览 / 受保护 `.dsh` 拒绝 / SAF 导入 / SAF 导出已真机通过；WebUI 附件上传未验证（DSH 未发起文件选择，疑需先选工作区）；下载未做 |
| MCP / Skills / 自定义工具 | 部分：`ui_*` 门面自检通过（真机·当前 C#（11-16））；模型实际调用**待测**（需凭据） | DSH 0.2.1-rc.5 经 `--patch` 加载 `dsh-mcp-client` 条目并拉起 guest MCP 服务 `ui-facade.mjs`（真机 `ps` 可见为 DSH 子进程）；由模型实际调用 `mcp__ui__*` 需模型凭据，未验证；Skills / 其它自定义工具未做 |
| 更新与诊断 | 部分：导入 / 回滚通过（真机·当前 C#（11-16），回滚需手工建 `previous/`）；多源清单发现真机通过（11-30，`preview` 通道）；Runtime/DSH 联合在线事务与 **App APK 自更新 + Preview 升级渠道（ADR-0049，2026-12-03）** 均已实现并通过全量单测与 Android Debug 构建，**端到端下载与真机覆盖安装待测** | 离线导入（SAF）+ 回滚 + 固定诊断 + 健康探测；Ed25519 签名清单（已钉公钥 `ed25519:705aea09994abd46`）+ 多源回退 + 断点续传下载器 + Runtime/DSH 联合在线事务（ADR-0022/0024/0029/0044）+ App APK 正式签名发布流水线（`.github/workflows/app-release.yml`）、`PackageInstaller` 四重本地校验安装与「更多 → 应用更新」入口（[ADR-0049](ADR/0049-app-self-update-and-preview-channel.md)，仅单测 + 构建，无真机证据）；剩余：配置 Release Keystore Secret、发布首个 `app-v*-preview.1` 并完成真机覆盖安装验收 |

## 宿主基础设施

| 功能 | 状态 | 证据 / 备注 |
|---|---|---|
| .NET 11 Android 空壳（TASK-002） | **待复测**：Release full-trim 证据仅 PR-10 前；11-16 两次真机均为 Debug 构建 | Release（full trim，CoreCLR）在 Honor PTP-AN10 / Android 17 运行，冷启动约 220–290 ms；Android 10 未测。证据见 COMPATIBILITY.md 真机记录 |
| ~~C# ↔ Java ↔ DSHBox Kotlin Bridge（TASK-003）~~ | **已删除（ADR-0018）**；此前：通过（Android 17 真机），旋转与 Android 10 未测 | 31 轮×1000 次全部成功、双端在途为 0；强制 GC 后 JNI GREF 恒为 37、Java 存活持平。证据见 COMPATIBILITY.md 真机记录 |
| ~~DSH WebUI（System WebView，TASK-006）~~ | **已移除（PR-09，[ADR-0033](ADR/0033-native-agent-client.md)）**：由纯原生聊天客户端取代，启用 `NoBusinessWebViewGateTests` 门禁 | 历史真机（2026-11-16）与 PR-08 性能基线（`PERFORMANCE_BASELINE.md`）作为对照存档；PR-09 起全仓无业务 WebView，外部链接经系统浏览器确认后打开 |
| 原生客户端核心能力（PR-00 ～ PR-09，ADR-0033） | **真机已验证主体闭环**；详见 `docs/native/ACCEPTANCE_PR04.md` ～ `ACCEPTANCE_PR09.md` | Material 3 纯原生会话（流式 Markdown/Diff/代码块、工具审批/问答/Hold-to-undo、图片附件、斜杠命令）、凭据管理与模型切换、Cache-First 首屏（96.2 ms）、工作区 Git/Diff、跨会话收件箱与后台通知、插件目录 L0/L1、系统治理（空闲停机/租约/32 预警）、远程 SSH 原生对话（WSL 隧道）；仍待真机补验项（如 F6 横屏 IME、MemoryLimiter 实发、在线更新回滚、真机 LAN 与覆盖安装 T10/T12）以各报告为准 |
| 前台服务 | 部分：前台服务通知通过（真机·当前 C#（11-16））；后台 90 s 存活**待复测**（仅 PR-10 前） | `specialUse`，后台 90 s DSH 存活 |
| Android 硬链接兼容垫片（link-shim） | 通过（真机·当前 C#（11-16）：DSH 启动即依赖） | DSH 以 `node --expose-internals --import /opt/dshmobile/link-shim.mjs … --profile web` 运行（与 DSHBox 一致；路径 ADR-0019 由 `/opt/dshbox` 改名）；TASK-004 初版缺失此垫片，已补 |
| Runtime 层管理（TASK-004） | 部分：导入 + 装后核对通过（真机·当前 C#（11-16））；低磁盘 / 中途强杀**待测**；DSH 层换层事务（#41）仅单测 | 磁盘不足 / 层缺失 / 更新失败未测；见 milestones/M2.md |
| C# 运行时协调器（ADR-0007，PR-00/01/02；影子比对已于 ADR-0018 删除） | 通过（真机·当前 C#（11-16）：覆盖安装杀进程后 journal `RUNTIME_INTERRUPTED` → 读盘恢复） | Release full-trim：启停 / 重复启动 / 停止无孤儿 / 强杀后 journal 恢复为 `RUNTIME_INTERRUPTED`；导入时 `runtime.bundle-verify` 与 `runtime.layer-extract` 影子均 `Agree`（16,119 项逐项一致）。实现仍为旧桥；失败清理分支仅单测。见 COMPATIBILITY.md「ADR-0007 迁移」 |
| C# 宿主（ADR-0015 起默认，ADR-0018 起唯一实现） | 通过（真机·当前 C#（11-16）：ready 16.2 s、停止无残留） | 不经 DSHBox 代码：C# 启动沙箱 + DSH、取 launch token、C# WebView 加载官方 WebUI；10.1 s READY；停止 / 强杀无孤儿；token 不入日志。（当时运行期间终端 / 手机操控不可用；之后的版本已接通。）见 COMPATIBILITY.md「ADR-0007 里程碑」 |

## 可选模块（方案 4.3）

| 模块 | 状态 | 证据 / 备注 |
|---|---|---|
| `optional.mobile-automation`（TASK-010） | 只读通过（真机·当前 C#（11-16），页内 + 悬浮审批卡）；写操作**待复测**（仅 PR-10 前）；通知栏审批面**待测** | Interlock Relay core（白名单 `ui.snapshot` / `ui.node`）+ 通知栏审批 + guest `ui_*` 门面：`ui_list_devices` online、`ui_snapshot` 40/69 节点、`ui_get_element` 实时回读（含 `nativeId` / `enabled`），exit 0；拒绝 / 未作答 / 无障碍关闭均映射为稳定错误码。写操作（点击 / 输入 / 滚动 / 按键）未开放，见 ADR-0004 第 8 条；Android 10 未测 |

| `optional.browser`（TASK-011） | **不提供（ADR-0018 删除，负责人决定「不需要浏览器」）** | 历史：DSHBox 浏览器栈原样复用（ADR-0005）：浏览器在独立 `:browser` 进程打开；只读自检经 browser-use 插件自带客户端 → guest CLI → broker → 命令服务，`status` OK、`observe` 读取百度首页（标题、正文、22 个元素）；安装 24 个 `browser_*` 工具 exit 0，DSH 重启后 `--dump-config` 含 `@local/browser-use`、无插件失败日志。未验证：模型实际调用 `browser_*`（需凭据）、控制请求审批流程、点击 / 输入 / 上传 / 下载 / 网络捕获、iframe、断网、Android 10 |

| `optional.remote-host`（TASK-012） | **待复测**：真机证据仅 PR-10 前（11-14 → Windows OpenSSH）；11-16 未验证 | ADR-0006：Keystore 硬件保护 ECDSA 密钥登录 Windows OpenSSH；首连 `HOST_KEY_UNKNOWN` → 核对固定 → 连接；探测远端 node v26.13.0 / dsh 0.2.1-rc.5；启动远端 `dsh web`（仅回环）、本地转发经 `GET /` 得 401、token 只在原生侧；停止 / 断开后远端端口释放；断线检出 `UNREACHABLE` 并作废 token，固定指纹免确认重连；与本机 DSH 同时运行互不影响。未做：远端 WebUI（需独立进程隔离 Cookie）、真实网络（经 `adb reverse`）、`HOST_KEY_CHANGED` 真机演练、Android 10 |

其余 `未开始`：`optional.developer`、`optional.workflow`、`optional.gecko-renderer`。`entertainment.*` **不提供**。

### 官方 WebUI 试用（W05）

更多 → 浏览器主模式（试用）。原生默认保留，旧兼容开关不自动升级。试用时官方网页负责本机会话、插件、问答及 DSH 审批，手机写操作仍需单独授权。无可靠任务信号时不自动停止。切回前请保存网页内容、手动停止服务，再关闭试用开关。[Android 17 单机实测与限制](migration/parity/2026-12-21-M2007J1SC-A17-webui-W05/README.md)。

[设备审批限制](migration/parity/2026-12-21-webui-W05-W06-relay.md)适用于浏览器主模式。切换前需关闭设备中继，切换后可重新开启。应用会逐次确认设备操作，旧会话授权及限时托管不自动放行。

[集中修改](migration/parity/2026-12-21-webui-consolidated.md)　Web 主模式改用工作区写入。沙箱不可用时部分命令可能被拒绝。远程网页因存储隔离未验证而暂停，原生 SSH 保留。内嵌试验和文件授权仅限隔离诊断包。常规用户继续使用原生或显式选择浏览器。
