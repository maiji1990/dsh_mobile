# 真机记录：原生插件表单输入法修复 + 对话页插件槽默认开启与 `dsh-opencode-go` 内置回退（2026-12-03）

- 日期：2026-12-03
- 设备：Xiaomi `M2007J1SC` / LineageOS / Android 17（API 37）/ arm64-v8a / 非 root，序列号 `4bf97d61`
- 旁装包：`io.github.maiji1990.dshmobile.perf`（`adb install -r` 覆盖安装，**未执行 `pm clear`**；正式包 `io.github.maiji1990.dshmobile` 未触碰）
- 实测 APK：`src/DshMobile.Android/bin/Debug/net11.0-android/io.github.maiji1990.dshmobile.perf-Signed.apk`
  - 大小：`134,306,232` 字节（`2026-12-03 21:02:41`）
  - SHA-256：`4DFC7DA91B9AF551E1E371243FFF77018013AF12296D1EB061851E7A31B0020B`
- 目标插件：`dsh-opencode-go@0.5.3`（设备上已有 `sdui-cache/dsh-opencode-go@0.5.3.json`，4,379 字节，**不含 `chatSlots`**，未注入任何测试夹具）
- 证据目录：`artifacts/screenshots/verify-2026-12-03/`

## 0. 结论速览

| 用例 | 结论 | 关键证据 |
|---|---|---|
| R1 默认开启 + 聊天页显示 `dsh-opencode-go` | **通过** | `shared_prefs/dshmobile-ui.xml` 无开关残留即默认开启；缓存无 `chatSlots` 成功回退 `BuiltinPluginSduiCatalog`；顶栏显示「滚动额度」「本周额度」，`+` 托盘显示「OpenCode 用量」「OpenCode 模型」；`chat_plugin_slots.descriptors plugins=126 pills=2 actions=2 renderers=0`，`plugin_inventory` = 0（无循环 CLI 扫描） |
| R2 聊天槽直达 Live 面板目标页签 | **通过** | 点击「OpenCode 模型」进入 `PluginSduiActivity`，Live SDUI `stage=ok ns=dshmobileLiveSdui route=/`，页签「模型」（`sdui_tab_chip_2`）`checked="true"`（非首 Tab `账号`），直接渲染 9 行真实模型 |
| R3 表单弹窗输入框真实调用输入法 | **通过** | 点击「新增账号」表单第 1 个 `TextInputEditText` 后：`dumpsys window windows` 确认弹窗 `sim={state=hidden adjust=resize}` 且**不含 `ALT_FOCUSABLE_IM` / `NOT_FOCUSABLE`**（保留 `SECURE`）；`dumpsys input_method` 确认 `mImeWindowVis=3`、`mInputShown=true`、`mIsInputViewShown=true`、`mServedView=...app:id/sdui_form_input_edit`；输入框上移 `415 px` 让位；键入 `123-bad` 后提交校验失败提示「请填写此必填项」、输入值保留、取消后无残留、应用日志零泄露 |
| R4 开发者选项开关即时生效与回退 + 崩溃扫描 | **通过** | 开发者选项默认 `checked="true"` 且显示新文案；关闭后直接回聊天页胶囊与插件托盘立即消失；重新开启即在开发者页触发刷新并恢复聊天页胶囊；14,168 行 `logcat` 扫描 `FATAL EXCEPTION` / `UnhandledException` / `NullReferenceException` / `ANR` 均为 **0** |

## 1. 证据文件索引

- R1：`r1-chat.png`、`r1-chat.xml`、`r1-chat-tray.png`、`r1-chat-tray.xml`、`r1-chat-logcat.txt`
- R2：`r2-sdui-models.png`、`r2-sdui-models.xml`、`r2-logcat.txt`
- R3：`r3-dumpsys-window.txt`、`r3-dumpsys-im.txt`、`r3-form-ime.xml`、`r3-form-ime.png`（含 `FLAG_SECURE` 遮罩）、`r3-form-typed.xml`、`r3-submit-500ms.xml`、`r3-form-validation.xml`、`r3-after-cancel.xml`、`r3-logcat.txt`
- R4：`r4-dev-before.png`、`r4-dev-before.xml`、`r4-dev-off.png`、`r4-chat-off.png`、`r4-chat-off-tray.png`、`r4-dev-restored.xml`、`r4-chat-restored.png`、`r4-logcat.txt`

## 2. 未覆盖范围（如实标注，AGENTS 规则 9）

- 设备当前未配置 OpenCode Go 真实账号/API Key，因此 R1 顶栏胶囊验收了无账号态的真实空/陈旧显示（未伪造数值），带百分比数字的实网胶囊刷新尚未在本次真机触发。
- `PluginSduiActivity.OnConfigEdit` 与 `PluginConfigActivity.OnConfigEditFieldRequested` 的配置单字段输入弹窗已同步做防御性窗口标志加固，未在本轮真机单独点击验证。
- T3（`+N 更多` 溢出弹窗）、时间线工具富卡片、远程 SSH 隔离、深色/横屏/大字体/断网陈旧态及 Honor PTP-AN10 仍未真机覆盖。
