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

## 5. 未覆盖（如实标注）

- **错 SHA / 坏镜像自动切下一源**：未构造篡改镜像，`DOWNLOAD_SHA256_MISMATCH` 回退路径未在真机验证。
- **弱网整形**（飞行模式 / 限速 200 KB/s 下的首帧与 3.5 s 胜出）：无整形工具，未测。
- **`ACCESS_LOCAL_NETWORK` 未授权** 时的稳定错误码：未撤销权限复测。
- **guest 回读**（`npm config get registry` / `git config --list`）、**用户 `~/.npmrc` 分支**、**.NET 明文访问局域网源**：本机无终端入口，未测。
- 本轮 APK（`aa5e97…`）与 PR-NET-4 记录中的 `c00f85ac…` 不同，但包含同样的两处修复。
