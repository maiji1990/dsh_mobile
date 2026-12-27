# 在 Root 手机上使用 Droidspaces 运行本机 DSH

在启动页选择 **运行后端 → Droidspaces**，确认 **信任并切换**，再用原来的启动按钮打开 DSH。使用的是本机安装的 Node、DSH、既有工作区、账号和同一个受限 WebUI。无需 SSH 或另装一套 DSH。切换前请停止 DSH、关闭终端并等待运行时操作结束。选择仅在当前应用进程内生效，冷启动恢复默认 PRoot。 如果内核缺少 PID 或 IPC 命名空间，可查看[原生 chroot](CHROOT.md) 的内核和授权要求。

这是实验性选项。**只有在你完全信任这部手机上的 Root 管理器、Droidspaces、容器管理员及镜像时才使用。** 上游[容器安全说明](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/SECURITY.md)指出，普通 UID 映射下的容器 root 拥有宿主 root 身份。容器管理员能够访问共享的凭据和工作区。若只需要免 Root 运行，请继续选 PRoot。设计见 [ADR-0056](ADR/0056-droidspaces-local-backend.md)，验收状态见 [MIGRATION](MIGRATION.md)。

## 先检查手机内核

没有 Root 的手机继续选 PRoot。即使已经取得 Root，手机内核仍需具备 Droidspaces 所要求的命名空间、文件系统和系统调用。应用支持 Droidspaces 7.6.x 的检查协议。在手机可信管理终端以管理员权限执行

```sh
/data/local/Droidspaces/bin/droidspaces --json check
```

先确认输出包含 `root=1` 和 `requirements_met=1`，再准备容器。应用会逐项核对[上游强制要求](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/src/cli/check.c#L210-L278)，包含内核版本、PID、挂载、UTS、IPC 命名空间、pivot_root、procfs、sysfs 和 seccomp。退出码为零仍可能有缺失。使用 Host 网络及普通 UID 映射时不强制要求可选的 `user_ns`。

2026-12-26 在临时 Root 的 **PTP-AN10** 上，7.6.0 返回了 `root=1`、`pid_ns=0`、`ipc_ns=0` 和 `requirements_met=0`。该机当前内核无法启动 Droidspaces 容器，应使用 PRoot。应用将此情况报告为 `DROIDSPACES_KERNEL_UNSUPPORTED`。这份[检查样本](../tests/TestVectors/droidspaces.json)只验证了兼容性判断，没有在该机完成 Droidspaces WebUI 启动或性能测试。

## 1. 准备本机数据

先在应用中通过默认 PRoot 完成安装并正常启动一次，再停止 DSH。这样可确保所有需要绑定的目录都已经由应用创建。不要用 root 代建或重新分配应用目录的所有权。

以下示例按 Android 主用户和默认包名编写。请在手机的可信管理终端中核实应用文件目录和数字 UID。工作资料、多用户或不同包名须使用对应安装的实际路径。

```sh
F=/data/user/0/io.github.maiji1990.dshmobile/files
/system/bin/stat -c '%u %n' "$F"
```

记下输出中的数字，以下用 `APP_UID` 表示。重新安装应用后要重新核对。

## 2. 准备专用 Debian 容器

按照 [Droidspaces v7.6.0 的 Android 安装说明](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/Documentation/Installation-Android.md)创建名为 `dshmobile` 的 Debian arm64 容器。使用普通 UID 映射，即上游安装向导的 **Privileged** 容器类型。保持附加的 **Privileged Mode** 关闭，不传 `--privileged`。上游 [Unprivileged 模式](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/Documentation/Features.md#unprivileged-container)会重新映射 UID 且不支持 Host 网络。

- 最终网络模式选 **Host**，让 DSH 在手机原有的 `127.0.0.1:3080` 提供服务。关闭容器内的网络管理服务，避免它接管手机网络。无需端口发布或 SSH 服务。
- 保持 SELinux Enforcing。关闭 Android Storage、Hardware Access、GPU、X11、VirGL、Anland、PulseAudio、虚拟终端和 Allow Sandboxing。不要暴露 Root 控制接口或其他设备。只配置下文列出的六个目录绑定。
- 应用以普通用户 `dsh` 运行。为该账号创建独立主目录，保持登录 shell、启动文件和系统 PATH 可信。登录脚本不得输出欢迎语、读取标准输入、接管终端或运行用户项目中的脚本。不要授予 sudo、root 组成员资格或其他管理权限。

在新容器内以管理员身份安装依赖。下例的 `APP_UID` 请替换为第一步查到的数字。若已有同号用户，先解决身份冲突，不要让两个账号共用 UID。

```sh
apt-get update
apt-get install -y bash python3 util-linux acl ca-certificates libatomic1 git
useradd -m -U -u APP_UID -s /bin/bash dsh
setfacl -m u:dsh:--x /root
mkdir -p /root/projects /opt/dshapp/runtime /opt/dshmobile /opt/dshmobile-cache /opt/pilot /usr/local
id dsh
```

`/root/projects` 是既有 DSH 的工作区路径。ACL 只允许该账号穿过 `/root`。账号本身、Shell、Python 和 Node 都必须以非零 UID 运行。建议使用 Debian trixie 或与应用 arm64 Node 运行层兼容的系统。

## 3. 绑定六个目录并启动容器

在 Droidspaces 中停止刚配置的专用容器，按[上游绑定说明](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/Documentation/Features.md#bind-mounts)设置下列目录。左列全部相对于第一步的 `$F`，在应用中填写时请展开为完整路径。

| 手机端相对路径 | 容器内路径 | 模式 |
| --- | --- | --- |
| `runtime/runtime-current/node` | `/usr/local` | 只读 |
| `runtime/runtime-current/dsh` | `/opt/dshapp/runtime` | 只读 |
| `dshmobile` | `/opt/dshmobile` | 只读 |
| `user-data` | `/root/projects` | 读写 |
| `guest-cache` | `/opt/dshmobile-cache` | 读写 |
| `pilot` | `/opt/pilot` | 读写 |

若使用命令行，可在手机的管理终端里为**已配置、已停止且尚无绑定的专用容器**设置上述绑定并启动。先确认 `F` 指向第一步的真实目录。[上游 CLI](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/Documentation/Linux-CLI.md) 会在启动时保存参数，之后直接从面板启动即可。

```sh
DS=/data/local/Droidspaces/bin/droidspaces
"$DS" --name=dshmobile --net=host \
  --bind="$F/runtime/runtime-current/node:/usr/local:ro" \
  --bind="$F/runtime/runtime-current/dsh:/opt/dshapp/runtime:ro" \
  --bind="$F/dshmobile:/opt/dshmobile:ro" \
  --bind="$F/user-data:/root/projects:rw" \
  --bind="$F/guest-cache:/opt/dshmobile-cache:rw" \
  --bind="$F/pilot:/opt/pilot:rw" start
"$DS" --name=dshmobile --json info
"$DS" --name=dshmobile --user=dsh --stdin run -- /usr/bin/setpriv --no-new-privs -- /usr/bin/id -u
"$DS" --name=dshmobile --user=dsh --stdin run -- /usr/bin/setpriv --no-new-privs -- /usr/local/bin/node --version
```

确认运行中的配置包含 `networking_mode=host`、`unprivileged=0`、`bind_mount_count=6`。普通用户 UID 应与第一步相同，Node 应能实际执行。不要整目录挂载应用私有目录、宿主 `/data`、`/dev`、`/system` 或 Root 管理器目录。

## 4. 启动 DSH 与排查故障

回到启动页选择 Droidspaces 并启动。仅在你主动使用这个后端时向受信任的本机应用授权系统 `su`。应用使用固定的 Droidspaces 检查与运行命令，通过[容器内普通账号](https://github.com/ravindu644/Droidspaces-OSS/blob/v7.6.0/src/container/exec.c#L575-L609)和 [setpriv](https://man7.org/linux/man-pages/man1/setpriv.1.html) 禁止提升权限。进入运行阶段前会核对账号、能力、网络命名空间、目录设备号、inode 和读写模式。应用继续使用原有 WebUI 的启动令牌、健康检查和手机权限审批。切换选项本身不代表容器或 WebUI 已就绪。

| 现象或错误 | 检查 |
| --- | --- |
| `DROIDSPACES_UNAVAILABLE` | 检查受信任的系统 su 和 Droidspaces 程序是否在约定路径，检查输出是否有效。 |
| `DROIDSPACES_ROOT_DENIED` | 未获取 Root 授权。检查 Root 管理器中本应用的授权，或继续用 PRoot。 |
| `DROIDSPACES_VERSION_UNSUPPORTED` | 检查程序版本是否为受支持的 7.6.x。 |
| `DROIDSPACES_KERNEL_UNSUPPORTED` | 在管理终端核对 `--json check` 的强制条件。缺少内核能力时使用 PRoot。 |
| `DROIDSPACES_INFO_FAILED` | 检查名为 `dshmobile` 的本机容器是否正在运行，以及读取其配置的授权。 |
| `DROIDSPACES_UNSAFE_CONTAINER` | 对照步骤 2 和 3 核对正在运行的 `--json info`。更改配置后需重启专用容器。 |
| `DROIDSPACES_IDENTITY_MISMATCH` | 核对 UID、附加组、Host 网络、`NoNewPrivs` 与进程能力。 |
| `DROIDSPACES_ASSETS_MISSING`、`DROIDSPACES_BIND_MISMATCH` | 确认应用安装完整、目录路径与访问模式正确。更新、回滚或重新安装后，旧绑定可能仍指向已替换的目录，停机并重新启动容器再试。 |
| `DROIDSPACES_LAUNCH_FAILED`、`DROIDSPACES_TIMEOUT` | 检查授权、登录脚本、Python 3、util-linux、可执行权限、`/proc` 和系统日志。不要通过关闭 SELinux 或改用 root 账号绕过。 |
| `DROIDSPACES_PTY_UNAVAILABLE` | 该后端暂不提供应急终端。停止 DSH 后切回 PRoot。 |
| `DROIDSPACES_SWITCH_TO_PROOT` | 更新、安装或回滚运行层会使绑定指向旧目录。先停止 DSH 并切回 PRoot，维护后重启容器，再切回 Droidspaces。 |

停止 DSH 时，应用关闭本次启动的输入管道，容器内监督进程终止本次进程组并等待主程序退出。应用不会停止整台容器。若设备内核、SELinux 或 Root 管理器不支持上述要求，请停止运行后切回 PRoot。
