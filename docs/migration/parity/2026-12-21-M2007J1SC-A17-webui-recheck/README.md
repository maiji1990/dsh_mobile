# W05、W06　第二轮设备验收

## 条件与分组

2026-12-21，M2007J1SC，LineageOS，1080 × 2340。沿用[首轮 W05](../2026-12-21-M2007J1SC-A17-webui-W05/README.md)的独立应用 ID `io.github.maiji1990.dshmobile.webcheck`、ARM64 运行层 0.2.3 和 DSH 0.3.0-rc.3。上传前和手机上再次核对两份输入的 SHA-256，与该报告一致。开始时未检测到原应用或测试包，使用独立新装。USB 供电，电池起始 100%、32.1 ℃。省电模式已开启，沿用原设置。未更改生产下载清单。

| 本轮 APK 或组件 | SHA-256 | 目的 |
|---|---|---|
| webcheck 基线 | `83683838493BD859D0203F96643FCC40E40143A8CFA643868A41B4E70D4BAB1B` | 含 f5d6fc7 的逐次审批修复，未修正并发 401 |
| webcheck 交错实验 | `1DE575B5B3AA3FC3C145823993C3956C167AF8BCF0C4052C0E79B2D643F21C11` | 修正并发 401，另加仅限本地 Debug 实验的受管插件对照条件 |
| webcheck 修复包 | `BCE103A439B88CEE312E302B7A15D7371B95A0CE1031BC25CDBE61DACD6C97C3` | 无额外实验条件，后续源码仅调整取消参数顺序 |
| Firefox 162.0.1 arm64-v8a | `60E24DEC0E021C3E06CF6D33B3AC82BAD2E8CBF5BAE618EE2CF50B673F5A7600` | [Mozilla 发行目录](https://archive.mozilla.org/pub/fenix/releases/162.0.1/android/fenix-162.0.1-android-arm64-v8a/)，Android apksigner 校验通过。包名 org.mozilla.firefox，证书 SHA-256 与 [Mozilla 账号站点声明](https://accounts.firefox.com/.well-known/assetlinks.json)相符。安装后只发现一个 Custom Tabs 服务 |

## 首次连接与并发请求

- 11:55:12 原生模式 HTTP 401 就绪，3685 ms。11:56:15 浏览器主模式 HTTP 401 就绪，4354 ms。11:56:15.729 签票，11:56:16.100 兑换。Jelly 11:56:18.324 有一次未认证请求被拒。未点重连即出现预览说明，随后能进入账号配置。不能把单次未认证请求当成连接失败。
- [代理测试](../../../../tests/DshMobile.Runtime.Tests/LoopbackPortalProxyTests.cs)使用真实回环 HTTP、CookieContainer 和 WebSocket。将已签发的 Cookie 放入浏览器存储，再返回先前无 Cookie 请求的 401。旧实现对所有 401 发出同名过期 Cookie，已授权页面的会话在客户端随之消失。回归用例修复前失败 1、通过 38，退出 2。
- [向量](../../../../tests/TestVectors/webui-portal.json)追加未携带、过时和格式错误三种情况。保持 401，不转发到上游。会话或票据仍在时不删除浏览器 Cookie，排空请求也不清除。显式撤销后不再有会话或待用票据，带无效 Cookie 的请求仍收到过期指令。撤销、令牌代次与服务器端授权检查不变。原有日志只增加请求分类、凭据是否缺失及 WS 升级事件，不输出路径、票据、Cookie 或正文。修复后门户测试 39/39，续访 HTTP 200，WS 可建立。此项验证了会话被误清理的机制，不能据此认定此前手机报错的唯一原因。
- 回退时停止试用、撤销门户再切回原生。该修复不修改用户文件与存储结构。未通过复测时禁止默认切换。

## 第一轮构建与自动化（仅含并发 Cookie 修正）

对修复后的源码运行 `pwsh native/build-native.ps1 -Offline`、`dotnet build DshMobile.slnx -c Debug --no-restore`、`dotnet test tests/DshMobile.{项目}.Tests -c Release --no-restore`、`node tooling/run-node-tests.mjs tests/{目录}`、`pwsh tooling/build-clean-release-apk.ps1 -Configuration Release -NoBuildTests`，退出码均为 0。Debug 826 个警告，Release 10 个警告，0 错误。Core 309、Runtime 1217、Application 219、Agent 604、guest 77、tooling 121，合计 2547 通过、0 失败。Runtime 在 Windows 跳过两个依赖 POSIX /bin/sh 的用例。净包零业务 WebView 检查另验 4/4，48,737,044 字节，SHA-256 `8EF68F5D7AB01DCA0996550B264FF57AC8C350F4B769C34B19D21AFC7A0ACFF3`，单独核对一致。此 Release 包未安装、未发布。

## W06 启动对照

[20 轮 CSV](paired.csv)用同一个 Debug 包按 ABBA 顺序重复 5 组。A 和 B 都是完整 Web 主模式，A 仅恢复加载原生专用 SDUI，B 使用 W06 受管覆盖。A 并非历史 W05 的整个程序。二者均为 --no-open、--preserve-symlinks。实验只在本地构建过程中对 webcheck Debug 的 WebPrimaryOverlay.Prepare 加入对照条件。应用私有 files/w06-ab-control 存在时提前返回 null，其余代码不动。实验条件和标记已移除，不修改用户插件或 YAML。

每次从原生宿主快速控制手动停止，确认 Node 归零，切换条件后点击启动。约 11.5 秒后核对单个 Node 的实际命令行、HTTP 401 就绪计时、PSS 和电池温度。预热一轮 B 5006 ms 不入组。20 个不同 PID，A 实际覆盖 0/10，B 10/10。两组省电模式均为 1，电池温度中位数均 35.65 ℃，末次热状态 0。日志环形缓冲仅保留部分分段数据，第 6 至 9 项留空。总耗时在每轮完成时读取，20 项均有记录。

| 指标 | A 中位数 | B 中位数 | A P95 | B P95 |
|---|---:|---:|---:|---:|
| DSH 至 HTTP 就绪，ms | 5046 | 5087 | 6661 | 6709 |
| 宿主 PSS，KiB | 418951 | 416295.5 | 424035 | 424872 |
| Node PSS，KiB | 282702 | 286248 | 296535 | 288743 |

每组成功 10、失败 0、超时 0。P95 按最近秩取第 10 项，即最大值。B 的 HTTP 中位数多 41 ms（0.81%），P95 多 48 ms（0.72%）。10 对相邻样本的 B−A 差值中位数为 102 ms，B 有 4 对更快。两组各 8 个有分段的样本，启动计时至 PRoot 启动日志的平均差约 4.3 ms（52.6 与 56.9 ms）。波动主要出现在进程启动后。

[前轮串行分组](../2026-12-21-M2007J1SC-A17-webui-W06/README.md)的 26.7% 差距在此次单因素实验中未复现。两轮版本、进程历史和负载不同，未锁定前轮差距的单一原因。不能声称已获得性能提升或通过 P1–P7。保留 W06 实现，未改探测周期、弱化健康检查或删除官方功能。此处没有打开网页，不覆盖首次可输入时间。

## 浏览器实测与边界

### Jelly 普通浏览器

Firefox 安装前，初始真实 Jelly 获取了 303 后的根页。安装 Firefox 后用 webcheck Debug 对照包 `173850ACA07B6BE3D42ADC4428E68515AC9BF71F2525ECC1C41208FE226F2658` 在 Launch 内只替换 Custom Tabs 查询结果为空列表。用系统默认分发真实打开 org.lineageos.jelly，未禁用、卸载或重设任何浏览器。此项仅模拟没有标签页提供方，代理、Cookie 和 WS 均在真机实跑。此包已包含 401 删除保护，还没有 Firefox 首页重试。

| 时间（设备本地） | 结果 |
|---|---|
| 12:15:48.920 → 12:15:49.168 | 签发、兑换各一次。浏览器地址回到干净根页 |
| 12:15:50.204 → 12:15:51.891 | WS 升级成功后，普通资源请求缺少 Cookie，返回 401。仍可进入[登录引导](jellyfixed.png)，关闭引导后[侧栏和工作区](jellysidebar.png)完整可用 |
| 12:17:04.248、12:17:15.655、12:17:28.063 | 连续三次由浏览器菜单刷新当前根页，每次重新建立 WS。约 1 秒后分别有资源请求缺 Cookie，均拒绝。三次无需额外签票，均未出现会话过期或点击重连的提示 |

本组有 1 次兑换和 4 次 WS 升级。初次加载以及三次刷新均未手动点重连。拒绝无凭据子请求的同时保留浏览器真实会话，未将资源请求的拒绝计为成功。

### Firefox Custom Tabs

12:18:35.647，使用带修正提示的常规 webcheck 包 `773FF37174083FA2B5FE75C6AC9368345A320A407CFBE1C22684A65D0B4FBBD1`，进入 org.mozilla.fenix.customtabs.ExternalAppBrowserActivity。12:18:36.801 完成兑换，12:18:36.832 收到未携带凭据的**首页**请求。该次没有观察到 WS 升级。Firefox 首次使用条款尚未完成，不能把启动 Activity 当成页面可用。

此后补充首个文档的恢复路径。维持 303 根路径、HttpOnly、SameSite=Strict 和原有 Host、来源、代次等检查。仅在兑换后 5 秒内，对首次不带门户凭据、请求 HTML 的根路径 GET 返回一次本机 401 提示页，固定同源刷新到 /。无脚本、无第三方资源、禁止嵌套，不写 Cookie。后续请求必须重新通过原授权检查，无凭据继续拒绝。不自动重放写请求、WS 或任何业务内容。另加 10 条文档向量，覆盖正常、超时、撤销、换代、已送达、伪造、嵌套、非导航、查询串及子资源。门户定向测试 40 项通过。

在未修改浏览器设置的情况下覆盖安装恢复包 `577ACAB643120B67CD3C25D50DC1C757A16933E065F1B6C2C2F3E12AE54099AA`。每行是一次从宿主发起的打开，时间均为手机本地时间。第四列是缺凭据的普通资源，单独拒绝。最后一列是浏览器经门户连接上游的升级成功日志。

| 签发 | 兑换 | 首页 401 同源重试 | 资源 401 | WS 升级 | 兑换至 WS |
|---|---|---|---|---|---:|
| 12:24:03.088 | 03.292 | 03.418 | 03.822 | 04.646 | 1354 ms |
| 12:25:27.755 | 27.919 | 28.054 | 28.375 | 29.230 | 1311 ms |
| 12:25:47.741 | 47.882 | 48.028 | 48.260 | 49.089 | 1207 ms |

每次只签发和兑换一次。均无需人工重连。三次均为新签票导航，未重置浏览器数据。Firefox 首次使用条款待机主处理，在其后能连接到 WS，但尚未验证实际可输入时间、账号状态或真实发送。不要把 WS 升级计作模型会话成功。

## 停机和终端保护

第一次和第二次 Firefox 打开之间，在宿主明确停止 DSH，回桌面约 2 秒，返回前台等待约 9 秒。Node 数为 0，页面仍为“未启动”，保留“启动 DSH”按钮。之后手动启动再打开。此项限于同进程前后台切换。

| 设备时间 | 操作与观察 | Node PID |
|---|---|---:|
| 12:26:52 | 运行环境显示无活跃租约 | 7470 |
| 12:27:32 | 创建终端 1 并返回设置，重新检查显示活跃租约 1 项 Terminal | 7470 |
| 12:28:44 | 回到同一终端，菜单关闭会话后再次查看，无活跃租约 | 7470 |

退出页面后工作仍在，明确结束会话才释放。此轮未覆盖上传、更新、审批与真实模型并发。空闲提示原先未区分网页状态未知，本轮只修改运行环境说明，未调整自动停机策略。最终独立包 `4E8FED7AE14528B4644E2A1773712FDC3ECCBCB1758723E6F6C6249840740E5B` 覆盖安装成功，12:35:15 Node PID 9119，运行环境与主页面均明确展示“网页任务状态未知，已暂停空闲自动停机”的含义。

## 最终包复测与准入

- 12:32:44，恢复包的手机操控页显示无障碍未开启、悬浮审批未就绪，只读自检反馈 `exit=4 · GUEST_CMD_FAILED`。最终包复测提取到 `ui_snapshot: ERROR` 与 `UICHECK` 中的 `PROVIDER_UNAVAILABLE`。只验证了读取能力不可用时的可见失败，没有触发设备写请求，不能代替写审批测试。
- 12:36:20.181，最终包从宿主再次进入 Firefox ExternalAppBrowserActivity。20.404 兑换，20.521 首次文档恢复，20.931 拒绝无 Cookie 的资源，21.828 WS 升级。兑换至升级 1424 ms。前台仍有 Firefox 首次使用条款。未代替用户同意条款或开启权限。保留 Firefox 和独立包，按 SHA-256 核对并清除本轮上传的两份安装输入及空临时目录。
- W05-A1 还需真实发送一次，断网后核对记录和发送次数。W05-A2 与 W05-04 还需前台、通知、悬浮竞争，逐次拒绝、过期及设备写门禁。W05-A3 还需完成 Firefox 交互和回退录像。
- W06-A1 还需账号、订阅及原生功能恢复复查。W06-A2 还需审批、上传、更新并发时序与可确认的后台空闲停机。无可靠网页任务信号时保守保护，不能将无租约当作已空闲。W06-A3 还缺低电量、热限制和取消异常的设备记录。未放行 W07-02，沿用原生默认和现有 WebView 门禁。

## 最终构建与自动化

复用第一轮命令，原生离线、Debug、四组 .NET 测试、两组 Node 测试、干净 Release 均退出 0。Debug 增量 6 个警告，Release 10 个警告，均 0 错误。Core 309、Runtime 1218、Application 219、Agent 604、guest 77、tooling 121，共 2548 通过、0 失败。Windows 跳过 2 项 XdgUserDirShimTests。门禁另验 4/4，不重复计数。Release 为 48,737,044 字节，SHA-256 `F3FC280BC3860B1B78B107E101A8CCABE95E8578E2129B86D73333E8A5644255`，独立复核一致。手机实测使用 Debug 独立包。未发布或安装 Release。

## W06-01 与 W06-03 补验（独立测试切片）

### 网页任务状态的证据边界

| 检查点 | 本仓库现有信号 | 使用限制 |
|---|---|---|
| 运行任务 | [WireSessionSummary](../../../../src/DshMobile.Agent/Protocol/RouteBWireDtos.cs) 暴露 running，列举会话使用游标 | 单页摘要不能证明所有会话都空闲，也没有同一时刻全部待答请求的清单 |
| 待答与重连 | [RemoteProtocolCodec](../../../../src/DshMobile.Agent/Protocol/RemoteProtocolCodec.cs) 处理审批事件。[DshHost](../../../../src/DshMobile.Runtime/Hosting/DshHost.cs) 允许可选观察，W03 验证失败退避 | 未证明当前版本有不会竞争应答的全量观察、断线补齐及代次校验。Android 组合根没有装配该可选观察者 |
| 订阅与回收 | [AgentConnectionScope](../../../../src/DshMobile.Android/Bridge/AgentConnectionScope.cs) 在网页拥有聊天时不给原生聊天连接提供令牌；[BridgeHost](../../../../src/DshMobile.Android/Bridge/BridgeHost.cs) 将工作空闲证据传为 null | [策略测试](../../../../tests/DshMobile.Application.Tests/GovernancePolicyTests.cs) 确认未知状态否决停机。即使页面关闭、没有终端和租约，仍不推断空闲。既有原生模式保留定时检查和停机前复核 |

上述结论限于已有客户端和该设备版本。验证后续只读接入时，需同时观察多会话运行、待答、新旧代次及重连丢事件场景。任一环节信号不全时继续保守保护。原生手动停止与切回路径不变。

### 上传生命周期

[五组共享向量](../../../../tests/TestVectors/webui-portal.json) 由 [UploadLease_ProtectsPartialBodiesAndReleasesExactlyOnce](../../../../tests/DshMobile.Runtime.Tests/LoopbackPortalProxyTests.cs) 在真实 TCP 回环和测试上游之间执行。使用计数回调观察代理申请与归还，未装配 Android 的 WorkLeaseManager。正常登录后只发请求体的首字节，推进测试时钟 6 秒，越过 5 秒的最近活动窗口。获准时仍有活跃保护，释放数为 0。结束后再推进 6 秒，确认活跃保护消失。

| 结束方式 | 申请 / 归还 | 完整到达测试上游的上传 |
|---|---:|---:|
| 定长完成、分块完成 | 各 1 / 1 | 各 1，正文均为 ab，HTTP 200 |
| 定长中途断开、分块中途撤销 | 各 1 / 1 | 各 0 |
| 缺少门户 Cookie | 0 / 0 | 0，HTTP 401 |

这些是主机传输层证据。仍需真机在实际上传期间切后台，与终端和审批交错，核对租约与进程存活。本切片只涉及测试、向量和记录，未修改生产路径。

### 上传补验后的 G3

上述定向测试独立运行 5 次均为 1/1，每次执行全部五组向量。复用第一轮命令，原生离线、Debug、.NET、Node 与干净 Release 退出均为 0。Debug 834 个警告，Release 16 个警告，均无错误。Core 309、Runtime 1219、Application 219、Agent 604、guest 77、tooling 121，合计 2549 通过、0 失败，Windows 跳过相同的 2 项 POSIX 用例。零业务 WebView 门禁 4/4 单列。重新生成的签名 Release 为 48,737,044 字节，脚本与独立复核的 SHA-256 均为 `BBE2B676AA985BFA8E40D518F354580F7BD6FD8B49A3BA70F960B752C0322665`。未安装或发布。
