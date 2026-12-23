# W07-01　导航向量与内嵌准入复核

2026-12-21，承接 [W04](2026-12-21-webui-W04.md)、[W05](2026-12-21-M2007J1SC-A17-webui-W05/README.md) 和 [W06](2026-12-21-M2007J1SC-A17-webui-W06/README.md)。[ADR-0050](../../ADR/0050-official-webui-android-host.md) 的 W06 → W07 条件尚未满足。只完成 [清单 W07-01](../../plan/DSH_Mobile_官方WebUI回归与移动端适配任务清单.md#w07) 的纯策略和核查。没有放行 W07-02、容器依赖、诊断入口或发布。

## 威胁与覆盖

[48 条合成输入](../../../tests/TestVectors/webui-navigation.json)由[测试](../../../tests/DshMobile.Runtime.Tests/PortalNavigationTests.cs)交给[内部策略](../../../src/DshMobile.Runtime/Hosting/PortalNavigation.cs)。每项还要分别模拟进程代次和凭据代次变化并拒绝。新增无有效票据、无手势、未绑定代次及端口越界的断言。无网络、文件、Intent、Cookie、历史记录和设备权限副作用。

| 风险 | 已核查的行为 | 仍需实测 |
|---|---|---|
| 混淆来源或复用票据 | 本机原始地址必须精确匹配回环和十进制端口。启动 URL 仅接受当次给定的 32 位十六进制 nonce。普通入口拒绝带 token、nonce 的 URL。拒绝路径编码、点段、用户信息及别名 | 真正消费、过期与吊销由门户负责。容器须在交接后清空待用地址。历史、重定向链和浏览器规范化仍需核对 |
| 脚本、表单、升级越界 | 分别限定同源插件、静态文件、API 与 WS 端点。只允许根页面和有限片段导航。拒绝跨源脚本、外部表单及错误 WS 源 | 对照实际脚本、分片、路由、上传和 WS 生命周期。客户端判断不能代替代理、响应策略和存储隔离 |
| 隐式导出信息 | 默认拒绝新窗口、Worker、下载、脚本或本地文件 scheme。对符合限制的 HTTPS 链接且具备用户手势才返回需要外部确认，策略本身无法打开链接 | 引擎权限拒绝、弹窗、剪贴板、文件选择与导出需单独验证。确认提示不能代替用户操作 |

## 验收判断

- T07、T09、T11 只有主机策略及原有门禁证据。W07-A1 缺少内嵌官方页、真实 WS、凭据隔离验证。W07-A2 的五类容器违规夹具尚未实施。W07-A3 只验证了无容器净包。未将以上任何验收项勾选。
- [W05](2026-12-21-M2007J1SC-A17-webui-W05/README.md) 首次连接需人工重试。设备只有普通浏览器，未验证 Custom Tabs 或真实对话、网页审批与设备审批并发结算。原生能感知会话边界，浏览器内部切换缺少可靠信号。需要逐次设备确认的保护和真机证据。
- [W06](2026-12-21-M2007J1SC-A17-webui-W06/README.md) 证明了受管插件覆盖与原生回退。缺少可信任务空闲信号和并发租约的设备时间线，HTTP 就绪中位数上升 26.7%。继续保守禁止未知状态的自动停机。
- 本次不修改零业务 WebView 测试、APK 断言、Manifest 或两条 CI。回退只需一并撤回内部策略、共享常量可见性、测试和向量。当前用户入口、浏览器与原生恢复路径完全不调用本策略。

## G3

本轮针对导航与门户的 Release 子集 41/41。`pwsh native/build-native.ps1 -Offline` 双架构通过。`dotnet build DshMobile.slnx -c Debug --no-restore` 832 个警告、0 错误。`dotnet test tests/DshMobile.{项目}.Tests -c Release --no-restore` 通过 Core 309、Runtime 1216、Application 219、Agent 604，Windows 跳过两个 POSIX 用例。`node tooling/run-node-tests.mjs` 分别执行 tests/guest 77、tests/tooling 121 项通过。合计通过 2546，未重复计算子集。上述命令退出 0。

`pwsh tooling/build-clean-release-apk.ps1 -Configuration Release -NoBuildTests` 退出 0，16 个警告（含 IL2026、IL6001），0 错误。净构建签名 APK 48,732,948 字节，SHA-256 `5C8FFA768884E8A625D9156C5B7D559B12E87FBE478E6F989CBE0B9193B1E6AF`，原门禁 4/4。该包未安装。此处哈希对应导航预检轮次，后续修复须独立重建。
