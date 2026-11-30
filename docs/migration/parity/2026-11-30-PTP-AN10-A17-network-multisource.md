# PR-NET-3/4 真机验收：多源网络与设置页（HONOR PTP-AN10 / Android 17）

- 日期：2026-11-30 07:00–07:20（CST）
- 设备：HONOR PTP-AN10（model PTP_AN10），Android 17 / API 37，序列号 `AN6B024B01054420`
- 连接：无线调试 `192.168.0.130:33879`（`adb pair` 成功）与 USB 传输同时可用
- 安装包：`io.github.maiji1990.dshmobile.perf` Debug，**已嵌入程序集**（`-p:EmbedAssembliesIntoApk=true`），`-r -d` 覆盖安装，保留既有运行层与 `user-data`
- 结论：**核心路径真机通过**；结束时设备离开 LAN（USB 拔出 + 无线不可达），**最后两处修复未能在真机复测**（见 `6）

## 1. 构建与安装（踩坑记录）

1. 直接用 `dotnet build -c Debug` 的 APK **会在启动时 SIGABRT**：`Failed to load System.Private.CoreLib.dll` —— Debug 默认是 fast deployment，程序集不在 APK 里，只 `adb install` APK 不够。
   - 修复：构建时加 `-p:EmbedAssembliesIntoApk=true`（APK 133,740,578 B，内含 `lib/arm64-v8a/libassembly-store.so`）。
   - 构建命令：`dotnet build src/DshMobile.Android -c Debug -p:ApplicationId=io.github.maiji1990.dshmobile.perf -p:EmbedAssembliesIntoApk=true -p:JavaSdkDirectory=/home/wangbc/.jdks/temurin-21 -p:AndroidSdkDirectory=/home/wangbc/Android/Sdk`
2. 首次以 `-p:ApplicationId=...perf` 构建时增量构建**没有重新生成 manifest**（APK 文件名变了、包名仍是 production）；`-t:Rebuild` 后 `aapt2 dump badging` 确认 `package='io.github.maiji1990.dshmobile.perf'`。
3. 覆盖安装时 Honor 弹出了「未经荣耀安全审核 / 指纹验证继续安装」；取消后不影响已安装版本。测试期间不要在该弹窗上误触「继续安装」。

## 2. 冷启动与测速

| 项 | 证据 |
| --- | --- |
| 冷启动耗时 | `am start -W`：首次 **788 ms**，再次 **571 ms**（`TotalTime`，含首帧） |
| 冷启动测速（npm） | `07:06:33.978 source-probe trigger=cold-start kind=npm winner=npm-npmmirror rtt_ms=572 reachable=4/4` |
| 冷启动测速（GitHub） | `07:06:35.777 source-probe trigger=cold-start kind=github winner=none rtt_ms=0 reachable=0/1` + `source-probe-failed ... code=PROBE_TIMEOUT` |
| 有前缀后的冷启动 | `07:17:07.831 trigger=cold-start kind=npm winner=npm-npmmirror rtt_ms=431 reachable=4/4`；`07:17:09.237 kind=github winner=custom-... rtt_ms=907 reachable=1/2`（官方 `PROBE_TIMEOUT`） |

测速发生在首帧之后（`am start` 返回后 0.5–1 s 内），且 UI 不等待；`source-probe` 与 `startup-perf` 解耦的约定成立。

## 3. 设置页与手动测速

- 「更多 → 网络与镜像源」渲染正常：状态卡、自动测速开关、GitHub/npm 分组、延迟胶囊（<200 绿 / 200–800 黄 / >800 或超时红）、npm 热生效提示、代理卡。
- 手动测速：`07:06:05.202 source-probe trigger=settings kind=npm winner=npm-npmmirror rtt_ms=148 reachable=4/4`；UI 同步显示 148/396/1012/1318 ms。
- 截图：[设置页](../../../artifacts/screenshots/net-2026-11-30/01-settings.png)、[前缀胜出](../../../artifacts/screenshots/net-2026-11-30/02-winner-prefix.png)。

## 4. 自定义源与回退

1. 添加 `gh-proxy`（GitHub / 反代 / `https://gh-proxy.com/`）→ 保存前单源测速 **889 ms**；启用后刷新：官方直连 `PROBE_TIMEOUT`，胜出者为 `custom-224b39f1...`（889 ms），GitHub 列表按秩排序（前缀在前、官方在后）。
2. 添加死源 `dead-source`（`https://does-not-exist.example.invalid/`）→ 内联错误 **`测速失败：PROBE_DNS`**，未写入配置（`grep -c dead-source` = 0），无「假成功」。截图：[死源拒绝](../../../artifacts/screenshots/net-2026-11-30/03-dead-source.png)。
3. 反代命中后，guest 的 git 配置立即变为：

~~~ini
[url "https://gh-proxy.com/https://github.com/"]
    insteadOf = https://github.com/
~~~

## 5. Guest 热配置与网络切换

托管文件（`run-as` 读取）：

~~~text
files/user-data/.dsh/dshmobile/network/npmrc:
  # Managed by DSH Mobile (do not edit; user overrides belong in ~/.npmrc)
  registry=https://registry.npmmirror.com/
files/user-data/.dsh/dshmobile/network/gitconfig:
  [url "https://gh-proxy.com/https://github.com/"]
      insteadOf = https://github.com/
~~~

DSH 进程环境（`/proc/<pid>/environ`，重启前后两次采样一致）：

~~~text
GIT_CONFIG_SYSTEM=/root/projects/.dsh/dshmobile/network/gitconfig
npm_config_userconfig=/root/projects/.dsh/dshmobile/network/npmrc
HOME=/root
~~~

Wi-Fi 开关（USB 传输执行 `svc wifi disable/enable`，无线调试不受影响）：

- 关 Wi-Fi：`07:15:17.565 source-probe trigger=network-change kind=npm winner=npm-npmmirror rtt_ms=266 reachable=4/4`；`kind=github winner=custom-... rtt_ms=1096`
- 开 Wi-Fi：`07:15:27.067 trigger=network-change kind=npm ... rtt_ms=317`；`kind=github ... rtt_ms=889`
- 每次切换只产生一轮测速（1.5 s 防抖合并生效，无请求风暴）。

## 6. 真机发现的缺陷与修复

1. **手动模式 +「立即测速」不测速**（真机复现）：关闭自动测速后点刷新，9 ms 内返回 `winner=none reachable=0/4`，无 `source-probe-failed`——`RunProbeAsync` 的 manual 分支吞掉了 `force`。
   - 修复：`force` 透传到 `RunProbeAsync`，手动模式下显式测速仍执行；`GetRankedSourcesAsync` 在手动模式下继续返回「固定源优先」的链，探针结果不影响下载顺序。
   - 单测：`RefreshAsync_ForceInManualMode_StillProbes_ButTheChainStaysPinned`（Application.Tests）。
   - **真机复测未完成**（设备掉线）。
2. **新增自定义源被标成 built-in**（单测发现）：`AddOrUpdateSourceAsync` 直接沿用调用方 `IsBuiltIn`，新源默认 true。
   - 修复：新源强制 `IsBuiltIn=false`；编辑已有源保留其 flag/latency/enabled。
   - 单测：`AddOrUpdateSource_NormalizesAndPersists` 断言 `Enabled=true`、`IsBuiltIn=false`。
   - 设备上曾观察到新源保存后 `enabled=false`（可能是 sheet 关闭瞬间的点击穿透，随后手动开关可恢复）；修复后 UI 行为待复测。
3. **Fast-deploy APK 启动崩溃**（见 `1）；构建脚本/文档需要固定 `EmbedAssembliesIntoApk` 或 `-t:Install`。

## 7. 未覆盖（如实标注）

- **SHA-256 不匹配自动拉黑切源**：需要一次真实层下载（约 100 MB），本次未触发；仅有 `MirrorDownloadTests` 单测证据。
- **弱网/蜂窝限速**：只做了 Wi-Fi 开关，没有做真实弱网整形与「断外网但局域网可达」场景。
- **省电模式 / 低电量跳过测速**：未实现（`RefreshAsync` 未读取电池状态），故无法验收。
- **启动性能回归**：未开启开发者选项，没有 `startup-perf` 的 `bridge.complete` 基线；只有 `am start -W` 的 788/571 ms 参考值。
- **最终 APK 未安装**：最后两处修复后的构建 `sha256:c00f85ac73f82791d80c9e2cba8ae826af22ea81216e0fea4a8a283974ba210c`（133,740,578 B）未安装到设备（设备已离开 LAN）。
