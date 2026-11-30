# 真机记录：发布清单经镜像下载（ADR-0044，Xiaomi M2007J1SC / Android 17）

- 日期：2026-11-30
- 设备：Xiaomi M2007J1SC / Android 17（API 37）/ arm64-v8a / 非 root
- 构建：Debug 旁装包 `io.github.maiji1990.dshmobile.perf`（含 ADR-0044），APK SHA-256 `aa5e970ddfb755f70916e0147fad3460853bee5d5cfb4a6cdfb4c3cf74b50a05`
- 运行层：runtime 0.2.1 + DSH 0.2.2-rc.5（本地导入）；更新通道临时切到**预览版**（见「限制」）
- 网络：Wi-Fi 热点；npm 直连正常

## 1. 前置事实（设备侧实测）

| 目标 | 结果 |
|---|---|
| `https://github.com/maiji1990/dsh_mobile/releases/download/channel-preview/release-manifest.json`（直连） | `000`，**20 s 超时** |
| `https://gh-proxy.org/<同一 URL>`（前缀） | `200`，**1.0 s** |
| 应用内源探测 | `ghproxy`（反代）**1084 ms**、GitHub 官方直连 **2033 ms** → ghproxy 排第一 |

## 2. 步骤与结果

1. 网络与镜像源 → 添加自定义源：分组 `GitHub`、路由 `反代`、名称 `ghproxy`、URL `https://gh-proxy.org/`；保存后探测 **1084 ms** 通过，成为当前使用源。
2. 更新通道切到**预览版**（仓库只发布了 `channel-preview` 清单）。
3. 运行环境 → 检查更新。logcat：

```text
11-30 12:06:18.144 I DshMobile: update check (preview): manifest 2026-11-23T14:54:26.0000000+00:00 signed by ed25519:705aea09994abd46, expires 2026-12-23T14:54:26.0000000+00:00
```

4. 界面结果：运行环境 `已安装 0.2.1 · 可用 0.2.1`、DSH `已安装 0.2.2-rc.5 · 可用 0.2.2-rc.5`（清单被拉取、验签、通道与时效校验通过后才可能出现「可用」版本）。

## 3. 证据

| 文件 | 内容 |
|---|---|
| `artifacts/screenshots/sdui-async-2026-11-30/04-online-update-via-mirror.png` | 检查更新后的可用版本（预览通道） |
| `artifacts/screenshots/sdui-async-2026-11-30/05-network-sources-mirror.png` | 源列表：ghproxy 反代 1084 ms 当前使用，GitHub 官方直连 2033 ms |
| 终端实测 | 直连清单 URL 20 s 超时、镜像同一 URL 200 / 1.0 s（见上表） |

## 4. 判定与限制（如实标注）

- 判定「经镜像」的依据是：**直连清单 URL 在设备上 20 s 超时**，而链按延迟把 ghproxy 排在首位（1084 ms < 2033 ms），首个成功即返回；本轮检查更新正是在该状态下成功。
- **稳定版通道没有清单**：仓库没有 `channel-stable` 发布（GitHub 上该 URL 返回 404，`gh release list` 只有 `channel-preview`）。因此默认「稳定版」下的在线更新/在线安装必然失败，与本 ADR 无关，属发布侧缺口；本轮只能用预览通道取证。
- **未做反向 A/B**（关掉镜像后必然失败）：内置官方源开关在 UI 上不可停用；官方直连探测 2033 ms「可达」，但拉取清单 20 s 超时，属半通状态，故无法用「停镜像」构造干净对照。
- `channel-preview` 的自动检查（每 6 小时）未单独观察。
- 未验证镜像对 `.sig` 与制品的完整下载链（本轮只到清单发现与验签；制品下载仍走 `ArtifactDownloader` 的既有链）。
- 验收后已把更新通道恢复为**稳定版**；自定义源 `ghproxy` 保留在设备上（用户可自行停用）。
