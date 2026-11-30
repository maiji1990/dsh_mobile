# ADR-0045：SSH 交互 shell（P1，独立评审）

- 状态：**已接受（P1，首段仅 Runtime 会话层；UI 入口另行评审）**
- 日期：2026-11-30
- 相关：ADR-0006（远程主机）、ADR-0012（C# SSH 客户端 SSH.NET）、ADR-0013（远程 DSH 启停）、ADR-0041（原生终端移植）

## 背景

ADR-0041 把 Termux 的终端内核移植进 App，本地 PTY 路径经 PR-TERM-1～5 已打通。ADR-0041 把「SSH 交互 shell」列为 **P1**：远程主机的登录 shell 也应显示在同一个终端界面里，但**不得削弱**既有远程安全模型。

## 决策

1. **复用既有安全栈，不新建连接路径**：`SshShellSession` 建立在 `RemoteSshConnector` / `RemoteSshSession` 之上——同一 `ConnectionInfo`、同一 Keystore `ecdsa-sha2-nistp256` 身份、同一 `HostKeyPin` 校验。主机密钥未固定（`HostKeyUnknown`）或变更（`HostKeyChanged`）时**不建立 shell**，与 ADR-0012/0013 行为一致。
2. **私钥不导出**：签名只发生在 Keystore（`ISshKeySource.SignDer`），shell 路径不读、不写任何私钥文件。
3. **统一会话契约**：`SshShellSession` 实现 `ITerminalPty`（`Pid` / `Stream` / `Completion` / `ResizeAsync`），因此 Application 的 `TerminalSession`、渲染器与键栏**不区分本地/远程**。
4. **终端类型与尺寸**：`xterm-256color`，列/行来自渲染器的网格；resize 通过 SSH `window-change`（`ShellStream.ChangeWindowSize`）下发，不重建通道。
5. **断开不是退出码**：连接中断完成 `TerminalExit(ExitCode: null, Signal: null, Signaled: true)`，UI 显示「已断开」而不是 exit 0；只有远端返回退出状态才显示数字。
6. **本地 PID 无意义**：`Pid` 返回 `-1`（远程进程不映射到本机），UI 不得据此做进程管理。

## 范围（P1）

- 远端登录 shell 的读/写/resize/断开/关闭；复用终端渲染与输入。
- 连接仍由 `RemoteHostProfile` 选择（主机密钥固定、用户、端口），**不引入新的凭据存储**。

## 非目标

- 端口转发/跳板机/mosh/SFTP、远程文件浏览、远程插件管理；
- 新的远程目标选择 UI（进入 P2；本 ADR 只保证会话层可被复用时无需改动安全策略）。

## 风险与缓解

| 风险 | 缓解 |
|---|---|
| 主机密钥变更被误接受 | 复用 `HostKeyPin`，变更直接拒绝并返回 `REMOTE_HOST_KEY_CHANGED` |
| 断开被当成正常退出 | `TerminalExit` 的 `Signaled` 语义 + UI「已断开」状态 |
| 后台耗电/断线 | 复用 `KeepAliveInterval`；App 进入后台由宿主生命周期决定是否关闭 shell（与本地会话一致，不在此 ADR 扩展） |
| 私钥泄漏 | 仅 Keystore 签名路径；无导出 API |
