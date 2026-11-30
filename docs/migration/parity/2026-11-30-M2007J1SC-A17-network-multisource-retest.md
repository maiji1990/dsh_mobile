# 真机复测：多源网络 N-NET4-06 两项修复 + N-NET3-08 部分项（Xiaomi M2007J1SC / Android 17）

- 日期：2026-11-30
- 设备：Xiaomi M2007J1SC / Android 17（API 37）/ arm64-v8a / 非 root
- 构建：Debug 旁装包 `io.github.maiji1990.dshmobile.perf`（含 PR #106 的两处修复与 ADR-0044），APK SHA-256 `aa5e970ddfb755f70916e0147fad3460853bee5d5cfb4a6cdfb4c3cf74b50a05`
- 网络：Wi-Fi 热点（npm 直连可用，github.com 直连超时）；GitHub 源为自定义反代 `https://gh-proxy.org/`

## 1. N-NET4-06 ①：手动模式（关自动测速）点「立即测速」确实探测

1. 网络与镜像源 → 关闭「启动时自动测速择优」（落盘 `autoProbe=false`）。
2. 点「立即测速」，logcat：

```text
12:47:16.613 source-probe trigger=settings kind=npm winner=npm-npmmirror rtt_ms=359 reachable=4/4
12:47:17.865 source-probe-failed kind=github source=gh-official code=PROBE_TIMEOUT
12:47:17.865 source-probe trigger=settings kind=github winner=custom-cc1526249fc44daba75094c7258e7c6b rtt_ms=1063 reachable=1/2
```

修复前该路径 9 ms 返回 0/4（`force` 未透传）；本次 4/4 与 1/2 均为真实探测，且 `lastProbeUtc` 被写入。

## 2. N-NET4-06 ②：新增自定义源不再被标成 built-in

`files/dshmobile-runtime/network-sources.json` 摘录：

```json
{ "id": "custom-cc1526249fc44daba75094c7258e7c6b", "name": "ghproxy", "kind": "github",
  "baseUrl": "https://gh-proxy.org/", "mode": "prefix",
  "official": false, "builtIn": false, "enabled": true, "lastKnownLatencyMs": 1063 }
```

内置源仍为 `builtIn: true`；UI 上该源显示「反代」而非「直连 · 官方」（截图 05/06）。

## 3. N-NET3-08 部分：死源保存被拒、网络切换重测

| 检查 | 结果 |
|---|---|
| 死源保存 | 新增 `https://gh-proxy.com/`（设备侧 DNS 被污染）→ 内联 **测速失败：PROBE_TIMEOUT**，弹窗不关闭；取消后配置里 **没有** `badsrc`（未落盘） |
| 断网 | Wi-Fi 关闭 → `source-probe trigger=network-change kind=npm|github winner=none reachable=0/4｜0/2` |
| 恢复 | Wi-Fi 重连 → `kind=github winner=custom-cc… rtt_ms=1292/1126 reachable=1/2`、`kind=npm winner=npmmirror rtt_ms=362/380 reachable=4/4` |

## 4. 证据

| 文件 | 内容 |
|---|---|
| `artifacts/screenshots/sdui-async-2026-11-30/05-network-sources-mirror.png` | 源与延迟（ghproxy 1084 ms vs 官方 2033 ms） |
| `artifacts/screenshots/sdui-async-2026-11-30/06-network-retest-auto-on.png` | 复测后状态：自动测速开、ghproxy 1135 ms 胜出、官方超时 |
| `artifacts/screenshots/sdui-async-2026-11-30/07-user-npmrc-branch.png` | 用户 `~/.npmrc` 存在时的「跟随你的配置」提示 |
| `artifacts/screenshots/sdui-async-2026-11-30/08-lan-permission-denied.png` | 撤销 `ACCESS_LOCAL_NETWORK` 后保存局域网源：`LAN_PERMISSION_DENIED` |

## 5. 未覆盖（如实标注）

- **错 SHA / 坏镜像自动切下一源**：真机未复现（当前无可用版本差，无法触发制品下载）；该路径已由 `MirrorDownloadTests` / `ArtifactDownloaderTests` 单测钉住（逐源 `SHA256_MISMATCH` 诊断 + 继续下一源）。
- **弱网整形**（飞行模式 / 限速 200 KB/s 下的首帧与 3.5 s 胜出）：设备无整形工具，未测。
- **`.NET` 明文访问局域网源**：未构造局域网 HTTP 端点，未测。
- **guest 内 `npm config get registry` / `git config --list` 命令本身**：终端已按 ADR-0028 移除，未执行；以托管文件、进程环境与 UI 分支代替（见 §6）。
- 本轮 APK（`bb25ee94…`，含本轮 LAN 权限改动）与 PR-NET-4 记录中的 `c00f85ac…` 不同，但包含同样的两处修复。

## 6. guest 热配置回读（2026-11-30 追加）

构建：`bb25ee94…`（含 ADR-0044 与本节/§7 的改动）。

| 证据 | 内容 |
|---|---|
| 托管文件 `files/user-data/.dsh/dshmobile/network/npmrc` | `registry=https://registry.npmmirror.com/`（与当轮 npm 胜出源一致） |
| 托管文件 `…/network/gitconfig` | `[url "https://gh-proxy.org/https://github.com/"] insteadOf = https://github.com/`（与当轮 GitHub 胜出源一致） |
| DSH 进程环境（`/proc/<pid>/environ`，同 UID 可读） | `GIT_CONFIG_SYSTEM=/root/projects/.dsh/dshmobile/network/gitconfig`、`npm_config_userconfig=/root/projects/.dsh/dshmobile/network/npmrc` |
| 用户 `~/.npmrc` 分支 | 在 rootfs `base/root/.npmrc` 写入 registry 后重启：环境切换为 `NPM_CONFIG_GLOBALCONFIG=…/npmrc` + `npm_config_registry=https://registry.npmmirror.com/`；网络页出现「检测到 guest 内已有 ~/.npmrc：插件安装将跟随你的配置…」；删除并重启后恢复 `npm_config_userconfig`（截图 07） |

说明：没有恢复 guest 登录 shell（终端已按 ADR-0028 移除），因此未执行 `npm config get registry` / `git config --list` 命令本身；以上为托管文件、进程环境与 UI 分支的可观测结果。

## 7. 局域网权限缺省的错误码（N-NET3-08 第 4 项）

修复前：`ACCESS_LOCAL_NETWORK` 未授权时，探测私有地址只得到 `PROBE_TIMEOUT`，与真实不可达无法区分。

修复：`SourceLatencyProber` / `ArtifactDownloader` 增加可选 `lanDenial` 门（Android 侧用 `LocalNetworkAccess.IsLanHost` + `IsGranted` 构造），命中即返回稳定码 `LAN_PERMISSION_DENIED`；单测 `LanDenied_ReportsStableCodeWithoutTouchingTheNetwork` 钉住「不触网也给出原因」。

真机 A/B（同一弹窗、同一 URL `https://192.168.1.9/`）：

| 权限 | 保存结果 |
|---|---|
| `pm revoke … ACCESS_LOCAL_NETWORK`（granted=false） | **测速失败：LAN_PERMISSION_DENIED**（截图 08） |
| `pm grant … ACCESS_LOCAL_NETWORK`（granted=true） | **测速失败：PROBE_TIMEOUT**（真实连接超时） |

两次都未落盘（`lantest` 不在 `network-sources.json`）。

