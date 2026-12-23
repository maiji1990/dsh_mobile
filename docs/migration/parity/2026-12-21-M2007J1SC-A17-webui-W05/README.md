# W05　浏览器主模式试用与 Android 17 真机记录

2026-12-21，M2007J1SC，LineageOS Android 17 / API 37。沿用 [W00 设备](../2026-12-21-M2007J1SC-A17-webui-W00/README.md)，设备上 Jelly 普通浏览器，无 Custom Tabs 提供方。独立 Debug 包 `io.github.maiji1990.dshmobile.webcheck`（10090），SHA-256 `D6B32370ADE7ADF63496926DFB6FB187743E330EA7CDFDE6D6B9135FFDEEA435`。通过命令行 ApplicationId、EmbedAssembliesIntoApk=true 与 RuntimeAssetsDir 指定测试包及 0.2.3 的 android-side。安装前核对 APK 的包名及 Shizuku、Mono、AndroidX 三个 provider authority。系统通知提示按返回，未增加权限。原应用和测试包的应用数据分离，二者共用回环端口。先核对原应用运行中 0、待处理 0，再通过宿主停机。

## 版本及现场事实

临时下载并校验 GitHub 指定版本发布产物，传入设备后再次校验。未修改 [下载清单](../../../../runtime-bundle/runtime-assets.lock) 或生产签名。设备使用 [ARM64 runtime 0.2.3](https://github.com/maiji1990/dsh_mobile/releases/tag/runtime-0.2.3)，SHA-256 `cc2e4b7ac088fa3c88f0325b89863ab51581b7ea398383868b32631948660d0a`；[DSH 0.3.0-rc.3](https://github.com/maiji1990/dsh_mobile/releases/tag/dsh-0.3.0-rc.3)，SHA-256 `6fa603dea047373df9fec6f6f9e646868f5761ad0f1921c12cfbf716fce1e825`。与 W00 的 rc.5 不混算。

| 设备时间 | 脱敏记录与截图 |
|---|---|
| 09:44:27 | 导入运行层成功。尚未选择 DSH 文件，返回前台触发预热，09:46:27 显示 [DSH_EXITED](before-layer.png)。W06 需加预热条件 |
| 09:48:06 | [导入 rc.3](installed.png) 成功。09:48:32 原生宿主 HTTP 401，启动至 HTTP 4337 ms，[已就绪](native.png) |
| 首次切换 | [确认框](confirm.png)选择[取消](canceled.png)，Node PID 22380 不变，未写浏览器成功键。再次确认后切换进程。前后均只有 1 个 Node，均带 --preserve-symlinks、--no-open，前者有裁剪层，后者 PID 22579 无裁剪层 |
| 09:49:26–27 | 完整宿主 HTTP 401，启动至 HTTP 5741 ms。26.823 收到凭据，26.839 签发一次性票，27.296 兑换。[首页](first.png)地址为干净根目录。[浏览器选择已保存](active.png) |
| 09:49:29 起 | 有一次无授权请求被拒绝。可以选 [projects 工作区](workspace.png)，但[侧栏提示连接异常](sidebar.png)。不能仅凭时间先后认定两者有因果关系。点击重连后显示预览说明。确认说明、关闭账号引导后[侧栏恢复](reconnected.png) |
| 09:53–54 | [插件目录](plugins.png)可打开，进入[子智能体配置](plugin-form.png)，点击递归深度后 mInputShown=true，返回收起。未改配置。从侧栏[重开新会话](reopened.png)，工作区仍为 projects，sessions 目录 1 项。未选择模型，发送不可用 |
| 09:54:52–53 | 运行时尝试退出被保护，PID 未变。手动停止后日志显示撤销一个活跃连接、无残留标记进程，Node 0。[已停止](stopped.png)，重新访问[旧门户](revoked.png)拒绝。回到应用后确认[恢复原选择](back-native.png)，浏览器标记清除，Node 仍为 0 |

## 限制与回退

浏览器登录及首页传输成功后才提交已确认选择。传输成功不能证明 WebSocket 和页面交互已就绪。聊天、问答和 DSH 审批由网页处理，原生客户端不获取此模式的启动凭据，Relay 保留原有独立审批。缺少可靠的任务观察时暂停空闲自动停机。退出步骤为保存网页内容、手动停机、关闭浏览器主模式、按需重新启动。旧兼容键保持不变。

- W05-A1 部分验证。[W03](../2026-12-21-webui-W03.md) 已用握手失败样例验证进程独立。本次真实浏览器使用无原生握手路径，新建空会话可重开。无可用凭据，未真实发送、未测断网重发与长会话。官方页面显示完全权限，未改变访问模式。
- W05-A2 主机审批与门禁测试通过。无真实模型请求，设备中继处于关闭状态，未完成真实双通道结算、拒绝与过期演练。不能把 DSH 允许解释成设备授权。
- W05-A3 普通浏览器、取消、停机、回退已验。Custom Tabs、通知分发、浏览器历史和厂商系统待验。保存截图与脱敏时间线，没有连续录像。W07 内嵌及默认切换均未放行。

## G3

`pwsh native/build-native.ps1 -Offline` 双架构通过。`dotnet build DshMobile.slnx -c Debug --no-restore` 821 个警告、0 错误。`dotnet test tests/DshMobile.{项目}.Tests -c Release --no-restore` 通过 Core 309、Runtime 1213、Application 216、Agent 604，Windows 跳过 XdgUserDirShimTests 两项。`node tooling/run-node-tests.mjs` 分别执行 tests/guest 77、tests/tooling 121 项通过。`pwsh tooling/build-clean-release-apk.ps1 -Configuration Release -NoBuildTests` 门禁 4/4，16 个警告（含 IL2026 和 IL6001）。上述命令退出 0。签名 Release 48,728,852 字节，SHA-256 `13827F72F88879B39CFC8DB472658087978B2EA22F02FB62409570991F539056`。该包没有覆盖安装。
