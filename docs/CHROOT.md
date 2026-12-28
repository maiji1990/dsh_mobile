# 用 chroot 运行本机 DSH

在 **启动页 → 运行后端 → chroot → 信任并切换** 后，使用原来的启动按钮进入本机 WebUI。此模式复用已安装的 Debian、Node、DSH、账号、会话和工作区。无需再解压一份 rootfs、配置网络转发或安装 SSH 服务。

**只在可信设备、可信运行层和可信项目上启用。** Root 启动器在执行 Node 或 Bash 前切回应用 UID 并清除 Linux 能力。进程可能仍处于 `su` 的 SELinux 域，同 UID 的应用数据、凭据和网络也是共享的。不要依靠 chroot 隔离恶意代码。设计见 [ADR-0057](ADR/0057-native-chroot-backend.md)，设备数据见[真机报告](migration/parity/2026-12-27-M2007J1SC-A17-chroot/README.md)。

## 如何选择

| 场景 | 建议 |
| --- | --- |
| 无 Root、使用应急终端、频繁独立执行很短的命令 | 保持默认 PRoot |
| 有 Root，主要运行 DSH WebUI 或文件访问密集的任务 | 可以试用 chroot。需要能建立私有挂载命名空间，内核可缺少 PID 和 IPC 命名空间 |
| 已有配置好的专用容器，内核支持所需命名空间 | 可选择 [Droidspaces](DROIDSPACES.md) |

先按原流程安装运行层。切换前停止 DSH，结束应急终端，等待进行中的命令、安装或回滚结束。选择只影响当前应用进程，冷启动恢复 PRoot。切换本身不执行 Root 命令。启动失败时原生状态页显示错误码，需手动选择是否切回 PRoot。

在小米 M2007J1SC 上完成的[解锁前台对照](migration/parity/2026-12-27-M2007J1SC-A17-chroot-webui/README.md)中，从点击启动到原 WebUI 可输入，chroot 中位数 7.63 秒，PRoot 5.1.107.105 为 9.75 秒。两者都能使用真实模型和内置的 `read`、`grep`。对话仍受网络和模型影响。该机默认工作区模式下，两个后端的 `bash` 都因命令沙箱不可用而失败。Root 启动授权不会替代 DSH 的命令审批或沙箱。

### 手机有系统 su

首次运行时按手机的 Root 管理器提示确认。每个新命令和每次 DSH 重启都要有有效授权。尽量使用临时授权，避免对整个 UID 永久放行。系统拒绝授权后不会再尝试 ADB。当前有真机证据的是下述临时 adbd Root 路径，尚未实测独立的 su 管理器。

### 只有已获 Root 的 adbd

在可信电脑上确认 `adb shell id -u` 已返回 `0`。配对工具不负责取得 Root。手机上选中 chroot 后，先在电脑保持下列命令运行，看到 `Pairing` 再在手机上启动。把 APK 路径替换成手机实际安装版本的可信本地副本。

```powershell
pwsh tooling/adb-root-chroot.ps1 -Apk ./DSH-Mobile.apk -Seconds 300
```

多台设备可传 `-Serial`。默认包名为 `io.github.maiji1990.dshmobile`，安卓用户为 0，其他已知构建可显式传 `-Package` 和 `-AndroidUser`。同一源码树已用固定 NDK 构建时，可省略 `-Apk`，直接以本机构建结果为准。

在 Linux 上也可用匹配设备 ABI 的可信本地构建结果。以下以 arm64 为例。

```sh
helper=artifacts/native/dshmobile-native/arm64-v8a/libdshmobile_chroot.so
digest=$(sha256sum "$helper" | cut -d' ' -f1)
adb shell -T /system/bin/sh -s -- io.github.maiji1990.dshmobile 300 0 "$digest" < tooling/adb-root-chroot.sh
```

摘要必须来自可信电脑上的 APK 或构建产物，不能取自待执行的设备文件。脚本检查包归属、应用 UID、安装目录中启动器的所有者和 SHA-256。先筛选 PID 和可执行文件，再由启动器核对实际连接的应用身份。每次启动只转交三条管道，不开放 TCP 控制端口。配对窗口默认 120 秒，最多 1800 秒，可用 Ctrl+C 结束。

窗口关闭后，已运行的 DSH 和 WebUI 可继续使用，DSH 内的子进程沿用同一挂载。若应用需要启动另一条独立 guest 命令或自动重启 DSH，请重新配对。结束 DSH 仍请使用应用原有的停止按钮。已在[小米实机验证窗口关闭后的登录和切换](migration/parity/2026-12-27-M2007J1SC-A17-chroot/webview.txt)。

## 失败时检查

| 代码 | 处理 |
| --- | --- |
| `CHROOT_ROOT_REQUIRED`、`CHROOT_PAIR_FAILED` | 检查 ADB Root、目标用户、包名、APK 摘要和配对窗口。应用无 su 时等候配对约 8 秒 |
| `CHROOT_ROOT_DENIED`、`CHROOT_TIMEOUT` | 检查系统授权。宿主等待启动握手有时间上限 |
| `CHROOT_NAMESPACE_UNAVAILABLE`、`CHROOT_BIND_FAILED`、`CHROOT_MOUNT_FAILED`、`CHROOT_TMPFS_FAILED`、`CHROOT_DEVICE_FAILED` | 当前内核、文件系统或策略不允许所需挂载。保留系统安全策略，切回 PRoot |
| `CHROOT_PATH_INVALID`、`CHROOT_BAD_IDENTITY`、`CHROOT_HELPER_UNAVAILABLE` | 核对安装包和应用私有目录。拒绝符号链接或错误所有者时，不要递归改权限。主用户下 `/data/user/0` 是系统符号链接的情况已由启动器回退到 `/data/data`；仍有错误时查看 logcat 的 `DshMobile` 标签确认对应版本 |
| `CHROOT_ENTER_FAILED`、`CHROOT_DROP_FAILED`、`CHROOT_EXEC_FAILED` | 进入、降权或执行失败。检查系统限制与本机已校验的运行层 |
| `CHROOT_BASE_MISSING`、`CHROOT_ASSETS_MISSING` | 按原安装流程修复运行层和内置资源 |
| `RUNTIME_FOREGROUND_UNAVAILABLE` | 系统未允许启动前台服务。回到应用前台后重试 |
| `GUEST_BACKEND_BUSY`、`CHROOT_PTY_UNAVAILABLE` | 等待操作结束并停止 DSH。应急终端需要切回 PRoot |

## 运行边界

- 每次启动使用独立的挂载命名空间。Debian 根、Node、DSH 和应用提供的运行资产以只读方式挂载。保留可写的 `/root`、`/root/projects`、`/root/.npm`、`/opt/dshmobile-cache` 和 `/opt/pilot`。独立的 `/tmp`、`/run` 和 `/dev` 不在会话间保留。
- 只提供精简设备和只读 procfs。没有 Android 的 `/system`、`/apex`、Binder 或整个 `/data` 挂载。PRoot 曾留下的空占位目录可能仍可见。Android 专用命令和修改系统包目录的操作不保证可用。
- `/tmp` 保持 `noexec`。当前 DSH 的 Node 加载器会默认将原生扩展复制到临时目录。chroot 进程设置 `NARB_DISABLE_NATIVE_CACHE=1`，直接加载校验过的只读 DSH 层内的预编译扩展。
- 启动器使用单次、定长头、有界的 argv 和环境帧。降权前不处理这些数据。guest 沿用 `workspace-write` 和现有审批链。登录票据、WebSocket、页面代次与宿主桥继续由同一受限 WebUI 管理。
