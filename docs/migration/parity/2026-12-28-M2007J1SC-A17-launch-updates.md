# Android 17 启动页检查更新

2026-12-28，小米 M2007J1SC，Android 17（API 37），arm64-v8a。基线为 `00b29b9`。从原生启动页完成检查，不依赖 WebUI、模型凭据或 Root。

## 方法

联网测试使用两个独立包名的 Release 构建和本地测试证书。主样本 `.launchcheck` 使用 `0.2.0-preview.9`（20009），对照样本 `.launchold` 使用相同代码并将测试版本设为 `0.1.0`（10090）。通过 ADB 核对设备安装包 SHA-256、前台控件和各自进程的脱敏日志。两包均读取原有通道，未替换清单、验签公钥或设备时间。

预览通道在本次验收中提供的签名清单生成于 2026-12-24 00:09:32 UTC，签名密钥标识为 `ed25519:705aea09994abd46`。清单中的应用是 `0.2.0-preview.1`（20001）。手动检查仅反映该清单中适用于本机的版本。

## 观察

| 场景 | 真机结果 |
| --- | --- |
| 未安装运行层 | 「更新与维护」中的「检查更新」位于通道与「镜像与代理」之间。「在线下载运行环境」仍能直接打开安装确认。 |
| 主样本手动检查 | 显示已装应用和可安装的 Runtime 0.2.4、DSH 0.3.0-rc.5。点「安装运行层」后进入约 248 MiB 的二次确认，取消后仍为空环境。 |
| 同一进程先后通过 SAF 导入两个包 | 仅导入 Runtime 0.2.5 后只提示 DSH。再导入 DSH 0.4.0-rc.1 后，主按钮为「启动 DSH」，单独检查显示「当前通道没有适用的更新」。不再提示旧层或旧应用。 |
| 低版本对照 | 空环境同时出现「更新应用」和「安装运行层」。点「更新应用」后出现安装来源授权说明，取消后系统权限仍为默认值。 |
| 失败与重试 | 稳定通道拉取失败时显示通道名称及 `MANIFEST_FETCH_FAILED`，只有「确定」。检查期间按钮显示「正在检查更新…」，检查和通道切换均不可重复点击。 |
| 预热后切换通道 | 预热回归包检查失败时，关闭结果框再由稳定切回预览，顶部恢复为 DSH 运行状态。只切换通道没有发起手动检查。复测时已有的预热服务在手动检查前后保持同一实例。 |
| 选择 Droidspaces | 核对维护限制，不启动容器。验证检查和通道切换可用，运行层导入不可用。出现运行层候选时提示切回 PRoot，应用升级仍可单独选择。 |

## 脱敏记录

以下为设备当地时间（UTC+8）。首轮联网实测后，调整了失败提示的展示位置、失败文案和 Droidspaces 下的通道选择。后续构建重新验证了切换和受限状态。

```text
08:12:31  update check (preview)    signed by ed25519:705aea09994abd46
          runtime none → 0.2.4      dsh none → 0.3.0-rc.5
          app 0.2.0-preview.9       no applicable update
08:15:26  runtime 0.2.5             no applicable update
          dsh none → 0.3.0-rc.5
08:17:01  runtime 0.2.5             no applicable update
          dsh 0.4.0-rc.1            no applicable update
08:17:53  app 0.1.0 → 0.2.0-preview.1
          安装运行层 | 取消 | 更新应用
08:23:28  update check (stable)     FAILED MANIFEST_FETCH_FAILED
          launch_status_title       DSH 已就绪（切回预览后）
08:24:56  update check (preview)    FAILED MANIFEST_FETCH_FAILED
          预览通道 | 检查更新未成功 | 确定
08:40:55  update check (preview)    signed by ed25519:705aea09994abd46
08:41:42  update check (stable)     FAILED MANIFEST_FETCH_FAILED
08:42:19  update check (preview)    signed by ed25519:705aea09994abd46
```

验收时 GitHub 上有 [channel-preview](https://github.com/maiji1990/dsh_mobile/releases/tag/channel-preview)，没有 `channel-stable`。手机稍后访问 github.com 和 api.github.com 时也出现连接超时，设备自带 curl 返回 28。界面保留错误码，不将网络失败显示成「没有更新」，不保留上一次的安装操作。

最终联网包 SHA-256 为 `8b742d74dc3c788ef236493ffa807369256b3497046ae7bf2b67919ec87517ea`。08:40:55 至 08:42:19 的三次检查在同一个应用进程中完成。成功、失败、再次成功的结果与所选通道一致，不需重启。08:42:40 使用「在线下载运行环境」仍正常进入二次确认。取消后切换至 Droidspaces，08:43:27 再次手动检查成功，提示切回 PRoot，仅有「确定」按钮。以上操作未触发运行层下载或前台服务。

## 已签名清单回放

为独立验证最低应用版本限制，在一次性源码副本中用 `.launchreplay`（10001，`0.1.0-preview.1`）运行相同的启动页。仅将 preview 的 `IReleaseSource` 替换为返回原始文件字节的测试源。清单、签名均与 GitHub 公开资产的 SHA-256 一致。仍由原检查器、内置公钥和设备时钟完成验签、时效与版本判断。这两次不计入联网成功。

| 文件 | SHA-256 |
| --- | --- |
| `release-manifest.json` | `73ec49f416c823a3ab0747259f022baf19148824551fba7473f70203f62bfe9f` |
| `release-manifest.json.sig` | `a61d05e6214d04e9a91b8558a05ced0403ac163c4e8fc0a1a91bb5034ef1c193` |

Runtime 0.2.4 要求应用版本至少为 0.1.0。当前应用低于此要求，且没有可供 DSH 使用的 Node 26。08:39:21 点「检查更新」、08:39:39 点「在线下载运行环境」，两次都只提供更新应用，提示「可先更新应用，再检查运行环境。具体安装要求见“运行日志”。」取消授权后 `REQUEST_INSTALL_PACKAGES` 仍为系统默认值。

## 覆盖范围

- [更新向量](../../../tests/TestVectors/update-recheck.json)新增五种组合，涵盖应用和运行层同时可用、仅应用可用、仅运行层可用、均无更新，以及需要先更新应用才能安装运行层的情况。原有导入和回退向量预期不变。
- Core 337、Application 255、Runtime 中的质量及更新发布相关测试 129、Guest 77、工具 193 项通过。Runtime 未做全量回归。
- 本次止于安装确认或权限提示，未实际在线安装 APK 或运行层，也未启动 Droidspaces 容器。未修改正式版数据、webcheck、签名通道或手机网络。
