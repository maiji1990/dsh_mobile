# 在独立测试包中复测

`prepare.ps1` 只在本地的 `artifacts/runtime/chroot-perf-*` 新目录准备 arm64 计时包，不访问手机。应用 ID 固定为 `io.github.maiji1990.dshmobile.chrootlab`。它会创建测试用工作区、写入自己的配置并在回环地址占用 13890 端口。只用于空白测试包，不可把 Activity 加入产品或改为正式应用 ID。此目录中的 `.txt` 源码不参与产品编译。

## 计时

1. 在干净副本中用 `f32897039fabbaa918b9bf367008cfbcff07f082` 的锁文件与构建脚本生成 5.1.107.90 原四补丁版。保留该副本的 `artifacts/native/proot/arm64-v8a`。在当前仓库按根目录说明构建 native、准备运行资产。两次都使用 NDK 27.0.12077973。
2. 在当前仓库根目录运行下方命令。脚本在副本里将 3080 替换成 13890，只在 `CHROOT_COMPARE=A` 时改用 .90 及其 loader。它会检查旧版摘要并列出八个原生文件的摘要及生成的 APK 路径。Windows 下使用 pwsh 7 和仓库锁定的 .NET SDK。

```powershell
pwsh docs/migration/parity/2026-12-27-M2007J1SC-A17-chroot/repro/prepare.ps1 -BaselineArm64 <旧版构建目录>
```

3. 只在已授权的测试机上运行。确认独立包名未被其他应用占用，13890 未被监听，`adb shell id -u` 已返回 0。用 `adb install` 安装这份 Debug APK。使用 `run-as io.github.maiji1990.dshmobile.chrootlab` 将下表两份已有的层放进应用私有 `files/` 目录，保持测试应用 UID 所有。Activity 会检查传入层的 SHA-256。不要将真实账号或工作区复制进测试包。

| 文件 | 包内路径 | SHA-256 |
| --- | --- | --- |
| Debian arm64 0.2.4 和 Node 的 zip | `files/bundle.zip` | `17c56c6af5149f99a631bbd881c7e8939992e4fdc8c90af4272d277129070b21` |
| DSH 0.3.0-rc.5 的 tar.zst | `files/dsh.tar.zst` | `18b64165169df35639d56d3843cf2b3606da175577de52815b4867c591ffdb0d` |

4. 在电脑一个窗口前台运行以下配对，APK 必须是上一步的可信构建产物。期间保留 USB 连接。若连接多台设备，先用 `ANDROID_SERIAL` 指定设备。

```powershell
pwsh tooling/adb-root-chroot.ps1 -Package io.github.maiji1990.dshmobile.chrootlab -Seconds 900 -Apk <测试APK>
```

5. 看到 `Pairing` 后，在另一窗口启动测试并查看结果。首次包含解包时间。计时本身约 8 分钟。保持测试期间前后台状态一致。这里的两轮数据均在设备锁屏时取得。

```powershell
$pkg = 'io.github.maiji1990.dshmobile.chrootlab'
adb shell am start -W -n "$pkg/.PerfActivity"
adb shell run-as $pkg cat files/results.txt
```

6. 等待 `DONE`。出现 `ERROR`、漏样、未通过校验或被打断时，保留失败记录，不能将不完整片段拼成一轮。文件使用追加模式，提取**同一次**的 CSV 表头及 39 行数字开头的数据，排除 warmup 文字行。具体统计见 [summarize.mjs](../summarize.mjs)。若改为亮屏环境，需在副本中相应更新前台状态列校验，分开报告。配对到期后按需只卸载此次测试包并清理上传的临时文件。

## WebView 与网络

使用正式 Android 项目源码的独立副本和相同数据目录。将 RuntimeConstants 的 3080 改为 13890，`DshNativeDir` 指向同一可信原生构建目录。保留项目配置、assets 和唯一受限 WebView 工厂。将 [ChrootPortalCheck.cs.txt](ChrootPortalCheck.cs.txt) 和 [NetworkCheck.cs.txt](NetworkCheck.cs.txt) 在该副本内改用 `.cs` 扩展。执行以下命令构建，将占位路径改为副本的项目路径。

```powershell
dotnet build <DshMobile.Android.csproj> -c Debug -r android-arm64 -p:ApplicationId=io.github.maiji1990.dshmobile.chrootlab -p:EmbedAssembliesIntoApk=true
```

确认生成的清单和签名属于同一个独立包。仅在独立包上使用 `adb install -r` 保留测试数据。两次计时之间曾安装以上集成验证包，复测构建因此将 Perf.csproj 中的 ApplicationVersion 从 1 改为相同的 10090。计时逻辑、二进制、端口、运行层和 UID 不变。

- `.PortalCheck` 复用应用的 BridgeHost、宿主状态机、认证代理和 WebView 工厂，记录文档和静态资源请求。存档为最后一次 13 秒配对窗口用例，启动后立即运行配对命令。普通对照去掉 `await Task.Delay(18000,ct)` 及其后到创建 proxy 之前的过期断言，并分别选择 Chroot 和 PRoot。PRoot 不运行配对工具。
- `.RenderCheck` 分别创建两种后端的宿主和受限页面。`.ForegroundCheck` 在不配对且系统已限制前台服务时检查错误恢复。`.LayoutCheck` 离屏测量实际布局。以上是本地诊断，未解锁时可见首帧及用户点击仍无证据。
- 在允许对 `api.deepseek.com` 做 DNS 与 TLS 握手的测试网络上，分别运行 `.NetworkCheck` 和 `.PrNetworkCheck`。保留域名与证书校验，不发 HTTP 请求。只看 `files/network-check.txt` 中的 DNS 结果和 `tls-verified`。进程退出码 0 仅表明诊断脚本运行完毕。
- 诊断 Activity 均为非导出，仅通过已授权的测试设备调用。使用独立进程启动各入口，确认前一入口已停止宿主。本次实测保留了原有锁屏、网络策略和应用权限。
