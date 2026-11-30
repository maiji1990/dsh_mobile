# ADR-0044：发布清单（release manifest）随制品走多源回退

- **状态**：已接受并实施（2026-11-30）；桌面单测通过；**2026-11-30 Xiaomi M2007J1SC / Android 17 真机通过**（预览通道：直连清单 20 s 超时、镜像 200 / 1.0 s，检查更新验签成功；见 [真机记录](../migration/parity/2026-11-30-M2007J1SC-A17-update-manifest-mirror.md)）。**发布状态**：`channel-stable` 按计划**暂不发布**（项目负责人 2026-11-30 确认），因此默认稳定档暂无清单、暂不可用；预览档已用于验证。这不是缺陷
- **关联**：[ADR-0022](0022-signed-release-manifest-readonly-discovery.md)（签名清单与只读发现）、[ADR-0040](0040-multi-source-routing-and-startup-probing.md)（多源路由与启动测速；本 ADR 把发现阶段并入同一链路）、[ADR-0035](0035-plugin-update-check-and-controlled-upgrade.md)（检查更新入口）
- **依据**：2026-11-30 Xiaomi M2007J1SC / Android 17 验收（[真机记录](../migration/parity/2026-11-30-M2007J1SC-A17-sdui-async-0042-0043.md)）——设备直连 github.com 超时，在线安装返回 `MANIFEST_FETCH_FAILED: github.com: timed out after 6 s and the api.github.com fallback did not answer`，而 npm 与镜像探测正常；当时只能本地导入运行层。

---

## 背景

ADR-0040 的多源链只覆盖**制品下载**（`ArtifactDownloader`）：制品先按选择服务排序的源链回退，官方源兜底。**发现阶段**（`release-manifest.json` 与其 `.sig`）仍固定走 `ReleaseEndpoints.ManifestUrl(channel)`（github.com），只在失败时试一次 api.github.com。结果是在「github.com 被墙、镜像可用」的网络里：更新检查、运行层在线安装、DSH 层在线更新全部失败，用户只能本地导入。

## 决策

1. **发现与下载共用同一源链**：新增 `ChainReleaseSource`，按 `ISourceChainProvider`（生产：`SourceSelectionService`）返回的顺序为清单构造候选 URL——每个启用、非鉴权前缀源经 `SourceRoutingPolicy.TryBuildUrl` 得到镜像 URL，官方 `github.com` URL 始终作为候补（若链里已有官方则去重）。
2. **首个成功即返回，签名校验不变**：`ReleaseManifestVerifier` 继续对返回的字节做分离签名、通道、时效、防回滚校验；镜像只可能**拒绝服务**，不可能伪造一次更新。
3. **安全不变量原样保留**：候选必须是 https（http 局域源被显式跳过）；不发送 `Authorization`/`Cookie`；单文件 1 MiB 上限；重定向必须仍在 https；错误码仍为 `MANIFEST_FETCH_FAILED`。
4. **失败可诊断**：全链失败时错误信息聚合为 `all sources failed: [sourceId: code, …]`，只含源 id 与稳定码，不含 URL、不含量令牌（自定义前缀可能带 token，绝不回显）。
5. **不新增服务端清单镜像**：候选只来自本机已配置源（内置源 + 用户自定义前缀），保持 ADR-0040 的「无内置公益前缀」结论。

## 备选方案

| 方案 | 结论 |
|---|---|
| 只把失败提示改成「请本地导入」 | 不采纳：受限网络下在线更新彻底不可用，而镜像本可服务 |
| 给清单单独配置一个镜像 URL | 不采纳：多一套配置与信任面，且与制品源可能不一致 |
| 依赖 api.github.com 兜底 | 已存在且在本例中同样不可达；只能作为最后手段 |

## 后果

- 受限网络（github.com 不可达、前缀代理可达）可完成「检查更新 → 在线安装运行层/DSH 层」。
- 每次发现最多尝试 N 个候选（N = 已启用源数 + 1），全部超时会更慢；失败信息因此逐源列出，便于用户定位。
- **未验证**：制品的镜像下载链（本轮只到清单发现与验签）、`channel-preview` 的 6 小时自动检查、以及「关掉镜像必失败」的反向 A/B（内置官方源开关不可停用，官方探测可达但拉清单 20 s 超时，构造不出干净对照）。

## 实施落点

- `src/DshMobile.Runtime/Updates/ChainReleaseSource.cs`（新增）
- `src/DshMobile.Application/ServiceCollectionExtensions.cs`：`AddDshMobileUpdateCheck` 改用 `ChainReleaseSource`，从容器取 `ISourceChainProvider`（未注册时退化为官方 URL）
- `tests/DshMobile.Runtime.Tests/ChainReleaseSourceTests.cs`：候选顺序、跳过禁用/鉴权/非 https、逐源回退、全失败聚合、链不可用时回退官方
