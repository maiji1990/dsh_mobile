# Honor PTP-AN10 / Android 17 上 chroot 启动立即返回 `CHROOT_BAD_IDENTITY`

2026-12-28，Honor PTP-AN10（Android 17 / API 37，arm64-v8a，4 KiB 页），正式包 `io.github.maiji1990.dshmobile` `0.2.0-preview.10`（versionCode 20010），系统 `su` 为提供临时 Root 的 KernelSU。应用仍运行 PRoot，启动页切到 chroot 后启动失败。

## 现象

手机有可用的临时 root：`su -c id` 返回 `uid=0`。App 进程的挂载命名空间中 `/data/user/0` 是 tmpfs 上的符号链接 `-> /data/data`。以 adb root 的挂载命名空间手动调用已安装的启动器能打印 `CHROOT_READY`；在应用自己的挂载命名空间（`nsenter -t <app-pid> -m`）里执行同一套 `su -c` 调用，返回 `CHROOT_BAD_IDENTITY errno=20`（`ENOTDIR`）。

应用内启动日志（logcat tag `DshMobile`）：

```text
14:36:22.100 start: DshHost
14:36:22.177 host: FAILED CHROOT_BAD_IDENTITY: CHROOT_BAD_IDENTITY
14:36:22.181 start FAILED CHROOT_BAD_IDENTITY: CHROOT_BAD_IDENTITY (state=Failed dsh=Stopped)
```

journal 中同一时段还有其他后端或配对尝试留下的 `DROIDSPACES_UNAVAILABLE`、`CHROOT_ROOT_REQUIRED`；本次只处理使用系统 `su` 的 chroot 路径。

## 根因

Android 的应用挂载命名空间里 `/data/user/0 -> /data/data` 是符号链接（adb root 命名空间里 `/data/user/0` 是真目录）。`native/dshmobile-native/src/dshm_chroot.c` 的 `enter()` 用 `O_DIRECTORY | O_PATH | O_NOFOLLOW | O_CLOEXEC` 打开 `/data/user/0`，遇到符号链接得到 `ENOTDIR`，随后 `fail("CHROOT_BAD_IDENTITY")`。

## 修复

`enter()` 在 `user == 0` 时先尝试打开固定真目录 `/data/data`（仍带 `O_NOFOLLOW`），失败再走原 `/data/user/%u` 路径；之后 `directory(profile, pkg, true)` 的逐段校验不变。新增 `ChrootNativeGateTests.NativeDataRoot_AcceptsOnlyTheRealAppDirectoryWhenUserZeroIsARelocatedSymlink` 固定该约束。

改动后的 arm64-v8a `libdshmobile_chroot.so`（NDK 27.0.12077973）SHA-256：`747c331b5d98addbb23c2180626a89688c51107d50322830597e4fe703f15c23`；旧安装文件：`b4a4db617d891c766d9794c058ab2d50ab179fc3e9111c5792d5e5d81f76cd21`。

## 真机验证

本机没有发布签名 keystore，先用 adb root 备份手机原启动器到 `/data/local/tmp/libdshmobile_chroot.so.orig`，再把上述 arm64 文件写入安装目录的 `lib/arm64/libdshmobile_chroot.so`；`base.apk` 没有重打包。随后在 App UI 选择 chroot 并启动：

```text
14:43:37.135 start: DshHost
14:43:37.214 host: started dsh Chroot pid 18765
14:43:38.320 host: dsh ready (HTTP 401) in 1181 ms
14:43:38.322 start: ok sandbox=Running dsh=Ready version=0.4.0-rc.1 gen=28
```

进程表显示 `libdshmobile_chroot.so --run 10504 io.github.maiji1990.dshmobile` 以 `u0_a504` 运行，下面有 `node ... --profile web ...` 与 `ui-facade.mjs`；journal 记录 `generation 28` 进入 `Running` / `harness: Ready`。

## 尚未覆盖

- 仓库没有发布签名 keystore，无法重新打正式签名 APK；本次只替换已安装 APK 目录中的单个 `.so` 做验证。重启设备或覆盖安装后需重新安装包含修复的 APK。
- 未复测 Droidspaces、其他 ROM、非 KernelSU 的系统 `su` 管理器和 16 KiB 页设备。
- 托管门禁：`ChrootNativeGateTests` + `ChrootLauncherTests` 20/20 通过。
