# ADR-0057　以原生 chroot 运行现有 Debian 与 DSH WebUI

2026-12-27，实验接入。延续 [ADR-0055](0055-native-webview-first-and-plugin-settings-hub.md) 的唯一受限页面与 [ADR-0056](0056-droidspaces-local-backend.md) 的本机后端选择。验收结果以 [MIGRATION](../MIGRATION.md) 为准。

## 需求

部分手机能取得临时 Root、能创建挂载命名空间，但内核没有 PID 和 IPC 命名空间。用户希望复用已经安装的 Debian、Node、DSH、工作区与现有 WebUI，并在手机上与 PRoot 做兼容性和性能对照。

## 决策

1. 保留免 Root 的 PRoot 默认选项与 Droidspaces。原生启动页新增 chroot，需要用户确认，仅当前应用进程生效。宿主桥、配置文件、Intent、网页和 Agent 均不得选择后端。忙时、终端占用时或尚持有进程时拒绝切换。失败返回明确错误，不自动改用其他后端。
2. C# 继续负责策略、环境、参数、进程生命周期、令牌与健康检查。通过 APK 安装目录内自建的最小 NDK 启动器完成独立挂载、chroot、降权、exec 和进程组清理。每次调用创建新的私有挂载命名空间，禁止改变宿主挂载传播、SELinux、系统设置或用户数据所有权。没有 PID、IPC 命名空间仍可测试。
3. Root 阶段只接收已校验的应用身份和固定操作。应用无法传入任意挂载点或 Root 命令。只允许专用私有布局，逐段禁止跟随链接，固定挂载源和目标，限制设备与宿主文件系统可见性。降至非零应用 UID、GID，移除附加组和能力，设置 no_new_privs，关闭宿主描述符后才处理用户命令。argv 和环境通过有界管道传输。guest shell 仍由 GuestCommandLine 逐 token 引号。
4. 常规设备通过用户授权的系统 su 启动。对于只有 adbd 为 Root 的开发设备，允许用户另行显式运行限时的前台 ADB 配对工具。每个请求由同一 APK 的启动器单独进入，核对 Unix 同伴身份、应用包和进程，不开放 TCP、通用 Root 命令接口或常驻特权服务。应用不主动启用 ADB、启动 adbd 或授予权限。
5. 原始运行层以只读挂载为主，保留可写工作区、用户主目录、缓存与必要临时目录。沿用原有 Node 参数、DSH overlay、workspace-write、认证回环代理、WebView 与手机审批。应急 PTY 仍由 PRoot 提供。每次重新绑定避免跨换层复用。运行时不保留 PRoot keepalive，不向任意宿主 PID 发送信号。
6. 用退出码、启动令牌来源、进程代次与 HTTP 就绪共同判定，停机、取消和父端断开均清理此次进程组。验证实际 UID、挂载读写、命令参数、工作区互通、已有 WebUI、反复启停与同机配对性能。ADB 授权路径的结果不能直接外推到不同的 su 实现。

## 信任边界

[chroot](https://man7.org/linux/man-pages/man2/chroot.2.html) 仅改变路径解析的根。网络、PID、内核、部分 procfs 与应用身份共享，Root 管理器的 SELinux 域也可能与普通应用不同。不得将它作为隔离恶意代码的沙箱。只在可信设备及可信运行层上自愿启用，避免对同 UID 的程序永久授予 Root。[no_new_privs](https://docs.kernel.org/userspace-api/no_new_privs.html) 不能阻止外部特权服务按 UID 重新授权。
