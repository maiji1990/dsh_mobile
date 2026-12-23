# W00　官方 WebUI 对照前检与验收记录

2026-12-20 · 应用代码基线 `5246114` · [ADR-0050 草案](../../ADR/0050-official-webui-android-host.md) 提交 `4625f16` · [W00 清单](../../plan/DSH_Mobile_官方WebUI回归与移动端适配任务清单.md#w00)

**结论　前检完成，真机对照待验，W01 未放行。** 主机多次执行 `adb devices -l`，唯一 USB 设备状态为 `unauthorized`。ADB 无权读取设备信息或操作界面。尚未对手机安装、卸载或切换应用，未读取会话、未改偏好，未签发测试票据。设备序列号不入库。

| 验收项 | 结果 | 缺少的证据 |
|---|---|---|
| W00-A1 | 待验 | 两种模式同机启动与操作、浏览器提供方和回退区分、同版本桌面参考及脱敏截图 |
| W00-A2 | 待验 | 真实功能差异、A → B → A 后会话、工作区、配置与授权复核 |
| W00-A3 | 暂缓 | ADR 已记录方案和限制。等待 A1、A2 和实装工具核对后形成范围结论，保留现行零业务 WebView 门禁 |

## 1. 版本与产物

| 读数来源 | 结果 | 适用范围 |
|---|---|---|
| [global.json](../../../global.json) 与 `dotnet workload list` | .NET SDK 11.0.100、工作负载集 11.0.100.1、Android 37.2.31 | Windows 验证环境 |
| [构建锁](../../../runtime-bundle/runtime-build.lock) 及 [npm 锁](../../../runtime-bundle/dsh/package-lock.json) | DSH 0.3.0-rc.3、Node 26.15.0 | 候选构建输入 |
| [下载锁](../../../runtime-bundle/runtime-assets.lock) 与 [Preview](../../../release/preview.json) | DSH 0.3.0-rc.1、runtime 0.2.3 | 仓库下载清单。不同 DSH 版本不得混入同组 |
| 本机已有 Release APK | 48,220,302 B，SHA-256 `9E7124D3652585C17E4A11828163A789BE413D52C0A54BE85C04F29B35C148BE` | 仅做产物检查。本次未净构建，无法推定对应设备安装包或当前提交 |
| 设备 | 仅确认一台 USB 设备，ADB 未授权 | 型号、API、ROM、安装包哈希、实际 DSH / Node、插件、浏览器、WebView 版本和当前模式均未知 |

## 2. 可复核的主机基线

在仓库根目录执行。四个 .NET 项目使用 `dotnet test tests/<项目名> -c Release --no-restore --nologo --verbosity quiet`。Application 另以 `--no-build` 复核计数，不重复累计。各套退出码 0，编译有既有分析器警告。

| 测试项目或命令 | 通过 | 失败 | 跳过 |
|---|---:|---:|---:|
| DshMobile.Core.Tests | 309 | 0 | 0 |
| DshMobile.Runtime.Tests | 1,198 | 0 | 2 |
| DshMobile.Application.Tests | 208 | 0 | 0 |
| DshMobile.Agent.Tests | 604 | 0 | 0 |
| `node tooling/run-node-tests.mjs tests/guest` | 77 | 0 | 0 |
| `node tooling/run-node-tests.mjs tests/tooling` | 118 | 0 | 0 |
| 合计 | 2,514 | 0 | 2 |

- Windows 缺少 POSIX `/bin/sh`，跳过 [XdgUserDirShimTests](../../../tests/DshMobile.Runtime.Tests/XdgUserDirShimTests.cs) 中默认目录和配置覆盖两个用例。另在 WSL Ubuntu 26.10 的临时 HOME 以 `/bin/sh` 执行[仓库脚本](../../../src/DshMobile.Runtime/Guest/Assets/xdg-user-dir)，默认 DOCUMENTS、未设置 MUSIC、无参数、非法名称、配置 HOME 展开、绝对路径、缺失 PICTURES、缺失 DOCUMENTS 共 8 个行为检查通过。该补测没有执行 Windows 所跳过的两个完整 xUnit 用例。
- 对上述已有 APK 执行 `pwsh tooling/build-clean-release-apk.ps1 -VerifyOnly -NoBuildTests -Configuration Release -ApkPath <本机Release包绝对路径>`，退出码 0，`NoBusinessWebViewGateTests` 命中 4 项并通过。此处为 Agent 测试子集复跑，不计入合计。不能据此声称当前分支完成净构建或设备验收。

## 3. 设备工具对照

以下 PowerShell 命令只请求本仓库的门面列举工具，不调用任何设备动作。

```powershell
'{"jsonrpc":"2.0","id":1,"method":"tools/list"}' |
    node src/DshMobile.Runtime/Automation/Assets/ui-facade.mjs |
    ForEach-Object { (ConvertFrom-Json -InputObject $_).result.tools.name }
```

返回 10 项。读取与定位为 `ui_list_devices`、`ui_snapshot`、`ui_find`、`ui_get_element`、`ui_wait_for`、`ui_screenshot`。有写入能力的项目为 `ui_click`、`ui_set_text`、`ui_press_key`、`ui_scroll`。无自批工具和 `browser_*`。这是门面暴露清单，不等同于运行中 Agent 的有效工具清单。

**上游核查**　按 npm 锁的 resolved 与 integrity 在内存校验 `@deepseek-ai/dsh-web-app`、`dsh-cua-mcp`、`dsh-official-bundles`、`dsh-client-ui-schedule` 的 0.3.0-rc.3 包，未运行下载内容。Web 包 `cua.patch.yml` 中 `ui-cua` 仅在 Darwin / Windows 启用，对应平台提供者各自受平台条件控制。另有独立的 `cua-mcp` profile，不能由依赖存在推断 Web 模式实际注册了设备工具。此结论不外推至 rc.1、用户覆盖项或设备。

**命名冲突**　[手机操控注册向量](../../../tests/TestVectors/ui-tools-registration.json) 已使用 `dshmobile-ui` 作为条目 ID。后续展示插件须使用独立标识。实际复核时保持设备原授权状态，分别在 A/B 记录有效工具名称和来源。设备能力未启用时记录实际缺席，禁止为凑足 10 项自动开权限。发现额外设备工具、自批或审批绕行时停止准入。

## 4. 设备采集与差异表

授权后第一步只读登记当前状态，包括运行任务、已有上传及待批请求。若正在工作，避免为采样强停。保留原有 App、运行层、插件与账号，先记录原模式和启动状态，不能为了测试清空数据。选择可公开的测试会话，禁止上传真实对话、票据或含密钥的截图。

| 分组 | 状态 | 首帧 / HTTP 存活 / 就绪 / 可输入 | App、浏览器、Node PSS | 实测样本 |
|---|---|---|---|---:|
| A 原生裁剪 | 未采集 | 未测 | 未测 | 0 |
| B 完整 Web，Custom Tabs | 未采集 | 未测 | 未测 | 0 |
| B 完整 Web，普通浏览器回退 | 未采集 | 未测 | 未测 | 0 |

按[采集约定](../../STARTUP_PERF.md)使用 `tooling/startup-perf.mjs` 输出白名单字段。开发者测点关闭时记录缺测，启用过的选项在收尾复原。每种可用模式先收集 10 次同口径探索样本，分别保留失败与超时。用测试端统一时钟记录真实可输入，模型响应时间另列。不同浏览器单列，页面加载结束不能替代可输入。

| 对照对象 | 复现与预期 | 当前结果与归因 | 后续 |
|---|---|---|---|
| 自动化任务管理 | 同一版本桌面官方页、A 和 B 分别寻找任务目录，打开创建表单后取消，不创建实际任务 | rc.3 官方发布包有任务页与编辑器。原生端未定位同等独立页面，实装可见性待验 | W02、W05 |
| 第三方配置 | 使用已安装的 `dsh-opencode-go` 或经确认的实际插件，打开账号表单，检查聚焦、候选词、错误提示和取消 | 当前插件版本未知。区分上游插件、原生 SDUI、浏览器布局 | W11–W14 |
| 长会话 | 选择同一条可用于测试的长会话，对照首屏、加载更早、代码块局部滚动及回底位置 | 未读取手机会话。区分页面性能和后端启动 | W13、W15 |
| 原生握手失败 | 对照 [启动逻辑](../../../src/DshMobile.Runtime/Hosting/DshHost.cs) 和 [装配](../../../src/DshMobile.Android/Bridge/BridgeHost.cs)，预期后续 Web 主模式允许原生观察降级 | 静态确认当前仍注册原生握手，失败分支清理进程。未作设备故障注入 | W03、W05 |
| 回退 | 关测试页面，B 切回 A，旧票据失效，工作区、会话、配置仍可读。最后还原用户最初状态 | 未切换，待实测。禁止使用历史验收数据填充 | W04、W06 |

## 5. 覆盖登记

| 编号 | 现有证据及缺口 |
|---|---|
| T01、T02 | 桌面安装与状态策略测试已运行。手机安装、启动、升级与偏好待验 |
| T03、T04、T05、T06 | 官方任务页静态存在。会话读写、窄屏、键盘和插件待验 |
| T07、T08、T09 | 门面清单、代理单测与已有包门禁可对照。设备附件、审批、浏览器令牌和吊销待验 |
| T10、T11、T12 | SSH、运行时与更新测试已运行。真机跨目标、生命周期、升级与恢复待验 |
| T13 | 采集工具测试已运行。本轮无设备数据，不报告性能达标 |
