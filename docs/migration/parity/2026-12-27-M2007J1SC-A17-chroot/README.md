# 小米 M2007J1SC 上的 chroot 与 PRoot

后续的[解锁前台实测](../2026-12-27-M2007J1SC-A17-chroot-webui/README.md)已覆盖可见 WebUI、真实对话和工具调用。下文保留锁屏测量原始条件与结论。

2026-12-27 · Android 17 / API 37，LineageOS，arm64，4 KiB 页，内核 `4.19.325-cip136-st20-perf-g6b34d2476532`，SELinux Enforcing。使用独立包 `io.github.maiji1990.dshmobile.chrootlab`，测量期间应用 UID 10207。设备上 adbd 已有临时 Root，应用没有可用的系统 su。实机列出 cgroup、mnt、net、uts 命名空间，没有 PID 和 IPC。Droidspaces 未参加计时。

**结论**　这台手机上，长时间运行 DSH WebUI 或密集访问文件时，chroot 有明显优势。若频繁从应用独立启动短命令，PRoot 更快。chroot 继续作为用户选择的实验后端。使用步骤见 [CHROOT](../../../CHROOT.md)，设计见 [ADR-0057](../../../ADR/0057-native-chroot-backend.md)。

## 配对对照

一台设备，同一个包名和 UID，共用一份 Debian 和工作区。独立跑两轮，每轮在一个应用进程内先为每个后端预热一次，随后跑 12 个三方配对块。六种排列每轮各出现两次。每次新建 DSH 进程，复用已经安装的层和文件页缓存。第一轮电池温度从 32.6 °C 至 33.0 °C，第二轮从 32.9 °C 至 33.3 °C。78 次启动全部通过，期间没有应用前后台切换。手机锁屏，测试 Activity 未处于 resumed 状态。数值不代表解锁后的性能、重启手机后的首次加载、WebView 首帧或模型首字。

下表为每个后端两轮合计 24 个正式样本的中位数，单位毫秒。最后两列按同一块中 C 和 P 的配对结果计算。变化量取每块 `100 × (C / P − 1)` 的中位数，负数表示耗时减少。

| 操作 | A · PRoot .90 | P · PRoot .105 | C · chroot | C 对 P | C 更快 |
| --- | ---: | ---: | ---: | ---: | ---: |
| 独立运行 `node --version` | 183.40 | 175.82 | 252.54 | +44.43% | 0/24 |
| 独立运行 500 文件的 Git status | 224.11 | 221.30 | 251.17 | +13.36% | 1/24 |
| Node 3000 次 stat 和 500 次读文件 | 860.63 | 1038.13 | 363.59 | −64.97% | 24/24 |
| 追踪点 `dsh.first_output` | 11258.11 | 11455.21 | 2870.30 | −75.10% | 24/24 |
| 追踪点 `host.ready` | 11022.36 | 11170.00 | 3108.87 | −72.20% | 24/24 |
| 启动返回成功且令牌可用 | 11470.72 | 11668.60 | 3171.57 | −72.98% | 24/24 |
| 启动至认证首页 HTML | 12796.61 | 12991.19 | 3241.83 | −75.20% | 24/24 |
| 停止并释放宿主进程 | 1923.61 | 1921.36 | 366.71 | −80.95% | 24/24 |

- A 使用 5.1.107.90 原四个补丁和配套 loader。P 使用 5.1.107.105、新版 01 批量读取和兼容回退、适配后的 03 和 04，见[前次评估](../2026-12-26-PTP-AN10-A17-proot-105/statx.md)。本机 P 对 A 的认证 HTML 配对耗时增加 1.52%，文件测试增加 20.11%。不能把 chroot 的收益算到 PRoot 升级上。
- C 包含临时 adbd 配对、独立挂载、切换根目录和降权时间。配对脚本每轮间隔 40 ms，整个对照期间保持开启。单命令均从应用发起，启动一次对应一套挂载。已在 DSH 内运行的子命令不需要再次配对。未分离各阶段开销，不能外推成手动 su 弹窗时长。
- Git 测试生成 500 个文件，执行 `git init`、`git add .` 后检查 porcelain 输出中的第 500 个文件。Node 文件测试重复读取其中同一个 6 字节文件，验证总字节计数 21000，包含 Node 进程启动时间。
- `host.ready` 与 `dsh.first_output` 是不同观测点。PRoot 可先探测到 HTTP 就绪，再从 stdout 获得令牌。表中“启动返回成功且令牌可用”以外层计时器同时等到这两个条件为准。首页计时还包含未登录探测、签发票据、登录和读取完整 HTML。每个样本都核验 HTTP 401、303、200 和重放 403，宿主停止后 `OwnsProcesses=false`。
- [第一轮 CSV](samples.csv) 和[第二轮 CSV](repeat.csv) 都包含第 0 块预热。执行 `node docs/migration/parity/2026-12-27-M2007J1SC-A17-chroot/summarize.mjs` 会验证顺序、样本数、状态码与前后台列并重新计算。只统计完整的正式对照，早期探障另列。

### 两轮一致性

第二轮用 [prepare.ps1](repro/prepare.ps1) 从源码副本重新构建，相同的 PRoot、loader 与原生 chroot 启动器，使用新增可执行文件预检查的配对脚本。两轮结果均纳入上表。每行列出同轮各自 12 次正式计时的中位数及同一块内 chroot 相对 .105 的耗时变化。

| 指标 | 轮次 | A · .90 | P · .105 | C · chroot | C 对 P |
| --- | --- | ---: | ---: | ---: | ---: |
| 认证首页 HTML，毫秒 | 第一轮 | 12771.40 | 12991.19 | 3276.16 | −74.95% |
| 认证首页 HTML，毫秒 | 第二轮 | 12848.98 | 12992.90 | 3178.43 | −75.56% |
| 文件操作，毫秒 | 第一轮 | 858.81 | 1040.02 | 368.93 | −64.51% |
| 文件操作，毫秒 | 第二轮 | 862.51 | 1037.15 | 354.56 | −65.47% |

## 兼容性和边界

[降权、挂载、退出和设备记录](device.txt) 与 [WebView 记录](webview.txt) 分开保留。只记录状态码和计数，不保留登录 URL、令牌或 Cookie。

1. 通过安装目录内的同一个启动器验证 `--run` 及 `--await` / `--attach`。Debian 13.7、Node 26.15.1、npm 11.21.3、Git 2.47.3、SQLite 内存数据库、Node 子进程与工作线程正常。Windows 上跳过的 xdg-user-dir 两组行为另在真机 Debian 中验证，非法名称使用无破坏性的分号参数替代。
2. UID/GID 的真实、有效、保存及文件系统值都是 10207，无附加组，五组 capability 均为零，`NoNewPrivs=1`。进程仍处于 `u:r:su:s0`。会话与应用共享 UID、网络及 PID，无法作为不可信代码的隔离边界。原运行层只读，工作区、主目录和缓存可写。之前跑过 PRoot 的根目录中有权限为 000 的占位目录，实际挂载不包含宿主 Android 系统分区或整个 /data。
3. 参数包含空格、引号、中文和 shell 元字符时按原值到达。退出码 23 原样返回。超时后 `setsid` 子进程、取消后主进程均已消失。错误身份、普通用户直接执行、测试目录替换成符号链接、错误启动器摘要和超过 1800 秒的窗口均被拒绝。另对 7 组无效的命令帧进行实机检查，均返回 `CHROOT_BAD_REQUEST`、退出码 125，没有发出启动成功标志。正式对照结束后宿主挂载匹配数为 0，仅剩测试应用自身。
4. 第一次启动 DSH 时，原生扩展可直接加载，默认加载器将其复制到 noexec 的 /tmp 后失败。仅在 chroot 中设置 `NARB_DISABLE_NATIVE_CACHE=1` 后，原只读预编译文件可用，无需放宽挂载标志。
5. 两种后端分别通过原生应用的 `BridgeHost.RunStartAsync`、`RuntimeCoordinator`、宿主插件和受限回环代理完成启动。独立验证 Activity 复用 `PortalSurface` 的 WebView 工厂和 `PortalNavigation` 策略，以仅记录回调的测试客户端确认文档完成、7 个 JS 与 1 个 CSS 请求、WebSocket 升级、未发生主文档错误。两者都拦截了 `/open-in-app/apps`，未扩大现有白名单。运行中切换被拒绝，停止后不再签发票据。另用同一布局连续更换两次 DshHost 检查页面代次。
6. 未配对时得到 `CHROOT_ROOT_REQUIRED`。锁屏延迟启动触发 Android 的 `ForegroundServiceStartNotAllowedException`。修复前 journal 停在 Starting，修复后为 Failed 并记录 `RUNTIME_FOREGROUND_UNAVAILABLE`，没有启动 guest，能立即切回 PRoot。没有尝试绕过系统前台服务要求。
7. 手机锁屏期间未收到 `OnPageCommitVisible`。受限 WebView 的认证、文档回调和网络请求已经验证，前台可见首帧、交互及实际点击信任对话框仍待解锁验证。启动卡片通过 Android 实机离屏布局测试，不是前台屏幕截图。预览使用静态 XML 占位状态，只检查按钮和字体。[11 组测量](layout.txt) 覆盖 320、360、411 dp 和 100% 到 200% 字体，所有后端名称均无省略，触控高度至少 48 dp。可查看 [360 dp 常规](card-360-100.png)、[320 dp 放大 130%](card-320-130.png) 和 [320 dp 放大 180%](card-320-180.png)。
8. 限时配对额外测试将窗口缩至 13 秒。窗口结束后原 DSH 保持 Ready 且页面代次不变。独立启动 `id` 返回 `CHROOT_ROOT_REQUIRED`。随后原宿主仍可签发票据、登录并加载 WebUI。停止后同一应用进程切回 PRoot，Node 返回 v26.15.1。ADB 端在复测前增加了候选 PID 格式和可执行文件检查，原生启动器仍独立校验连接身份。

## 联网

[同一网络下的诊断记录](network.txt) 包含失败及复测。手机报告 VPN 已连接，系统域名解析返回基准测试地址段，未更改 VPN、DNS、权限或电源管理。只对 `api.deepseek.com` 做域名解析与 TLS 握手，没有传输 API 密钥、HTTP 请求或对话。未验收真实模型调用、流式响应或会话续接。

| 环境 | Android 宿主 | chroot 内的 Node | PRoot .105 内的 Node |
| --- | --- | --- | --- |
| 仅诊断 Activity，锁屏，无 DSH 前台服务 | 系统解析成功，TLS 抛 SocketException | lookup 返回 EAI_AGAIN、resolve4 返回 ECONNREFUSED、TLS 超时 | 与 chroot 相同 |
| DSH 正常运行，按系统解析的 IPv4 和原域名 SNI 连接 | 解析成功，9 秒内未完成握手 | lookup 和 resolve4 正常，证书验证通过，TLS 1.3 | 与 chroot 相同 |
| DSH 正常运行，按原始域名连接 | 解析成功，9 秒内未完成握手 | lookup 和 resolve4 正常，证书验证通过，TLS 1.3 | 与 chroot 相同 |

这只能说明这台手机上 DSH 运行期间的两种 guest 都能解析域名和完成证书校验。无法确定前台服务、VPN 与后台限制分别造成的影响，也不能据此认定 Android 宿主的一般联网功能正常。两次启动期间的 `GUEST_BACKEND_BUSY` 发生在选择后端时，尚未发出网络请求。在隔离诊断 Activity 中等待应用初始化结束后完成对照，保留产品中忙时拒绝切换的逻辑。

## 复现和范围

[独立包构建与验证步骤](repro/README.md) 附有计时 Activity、集成诊断源码和构建脚本。运行层为本仓库 Debian arm64 0.2.4、DSH 0.3.0-rc.5。独立包名与端口 13890 用于保护手机已有安装。计时通过真实 Runtime、DshHost 和受限代理执行，实际 WebView 另测。产品 APK 不包含这些测试入口、旧版 PRoot 或测试工作区。未在正式包数据目录内运行，也未修改已安装应用、现有运行层或账户。

| arm64 文件 | SHA-256 |
| --- | --- |
| `libproot90.so` | `a0e21b0481a557595f487f18e18f7d9aa3b70db3d1469d20bd035f85e5dbaa52` |
| `libproot-loader90.so` | `95a47c09e5401637ce034304362bd179682fba470a9dab78d8be0a56d1f0745c` |
| `libproot.so` | `660dd6db7362871dbbea94f2301f7438e719507de5aad1ff8f37a9ea12c1743a` |
| `libproot-loader.so` | `ee2f686c978ef9edff446ba4b47c6fa0f6c05d363b2612453c8bfe4c07050073` |
| `libdshmobile_chroot.so` | `b4a4db617d891c766d9794c058ab2d50ab179fc3e9111c5792d5e5d81f76cd21` |

主机验证中，Core 337、Application 248、两种 Root 后端专项 33、guest 脚本 77、工具脚本 188 项通过。Runtime 全量运行有 1434 项通过、2 项因 Windows 缺少 `/bin/sh` 跳过、1 项失败。失败项 `RemoteSshOpenSshTests.DshWebStartStop_AgainstWindowsOpenSsh` 能建立 SSH 连接，但远端命令行找不到 `dsh`。用同一环境和未修改的 `f328970` 仓库文件单独运行该测试时，复现相同的 `DSH_START_FAILED`。未修改 SSH 认证与校验或系统 PATH。专项测试包含在全量测试内，不重复计数。

最终 Debug 解决方案和 Release Android 项目均构建成功。Release APK 经 apksigner 和 16 KiB zipalign 校验，两个 ABI 的启动器、PRoot、loader 与原生库均匹配本地构建，受限 WebView APK 检查 7/7 通过。当前产物使用 Android Debug 证书，仅供本地测试，SHA-256 为 `04a2026616ae4f1930eea8c72201b505809e2297be5216e4c15f8886e8c53d58`。Android 真机验证使用上文的独立包，未覆盖手机原应用。结束后核对测试 APK、UID 和临时文件的摘要，卸载测试包并清理其临时文件。未发现残留测试进程或宿主挂载，SELinux 保持 Enforcing。
