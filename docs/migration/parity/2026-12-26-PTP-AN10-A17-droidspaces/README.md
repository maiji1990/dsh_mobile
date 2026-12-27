# Droidspaces 临时 Root 与启动页验收

2026-12-26，Honor PTP-AN10、Android 17 / API 37、arm64，内核 `6.6.139-android15-8-g160d27909d27-abogki586174352-4k`。**设备有临时 Root，内核不满足容器要求。** 当前应保留 PRoot。

## 真机验证

1. 使用 ADB 的 `su -c id` 确认 uid 0、KSU 上下文，SELinux 为 Enforcing。使用 [Droidspaces v7.6.0](https://github.com/ravindu644/Droidspaces-OSS/releases/tag/v7.6.0) 的 arm64 CLI 做一次性检查。下载包 `droidspaces-v7.6.0-863eed3c.tar.gz` SHA-256 为 `600736689959a302b31893e20274b63b9c557dfb0f93b3aea566d7a86d2dd4b9`，设备上 CLI 为 `8539f4bc7866430a8586d1d8f68504fce74f0b856aabdd3f1c6d6437a9e66b13`。
2. [设备输出](kernel.txt)含 `/proc/self/ns`、内核配置及官方 `--json check`。其中 `root=1`、`pid_ns=0`、`ipc_ns=0`、`requirements_met=0`，内核未启用 `CONFIG_PID_NS`、`CONFIG_SYSVIPC`。以 Root 分别运行 `unshare -p -f /system/bin/true` 和 `unshare -i /system/bin/true`，均返回 `unshare: Invalid argument`。同一 JSON 已纳入[回归向量](../../../../tests/TestVectors/droidspaces.json)。
3. [原生启动页](launch.png)使用独立 Debug 包 `io.github.maiji1990.dshmobile.rootcheck`，SHA-256 为 `bd4ab88929b58aaecf171a0fc01eb77dfc7b8bc9858178eff1e27e6106449336`。未安装运行层时，选择 Droidspaces（Root），确认“信任并切换”。[实测提示](kernel.png)为 `DROIDSPACES_KERNEL_UNSUPPORTED`。控件树显示 PRoot 仍为选中状态，Droidspaces 未选中。这里的检查无需应用申请 su。
4. 测试 UID 通过 `run-as` 读取网络命名空间。直接对 `/proc/self/ns/net` 执行 `stat -L` 被拒，`readlink` 则得到与 Root 相同的 `net:[4026531840]`。后续代码改用链接标识比对网络，绑定目录仍使用设备号及 inode。
5. 测毕卸载两个独立测试包、移除本次新建的 CLI、临时包和检查日志，确认原应用进程仍运行、SELinux 仍为 Enforcing。未更换内核或安装持久化 Root 模块。

## 尚未验收

这台手机未能进入容器启动阶段。没有验证应用 UID 的 su 授权、真实容器身份与挂载、DSH 进入 WebUI、插件/工作区持久化、重启清理或两后端性能差。该 Debug 包仅用于入口和缺失能力提示。后续网络命名空间、运行层维护、令牌来源与重启处理使用宿主测试验证。

另在宿主机以真实 Node 子进程和回环 HTTP 服务验证令牌、健康检查与原地重启，容器启动器为测试替身。WSL 用非特权账号运行实际监督脚本，验证参数、身份、错误拒绝和断开清理。完整流程仍需在官方检查通过并按[配置说明](../../../DROIDSPACES.md)准备好的手机上验证。
