# 复现实验

实验 APK 使用单独的包名，不能替换日常使用的包。只在新建的工作目录操作，实验补丁不要加入产品的 `native/proot/patches`。本目录中的三个 .txt 源文件用于重建基准，移除文件名尾部的 `.txt` 后放入 `app/`。需要仓库的 .NET 11 SDK、Android 工作负载、NDK 27.0.12077973、ADB 与已授权的 arm64 测试机。

## 准备各组二进制

用现行源码复现初次对照时，需在实验副本中排除新增的 `01-statx-batch-exit.patch`。只有[后续复测](../statx.md)中的 H 使用这份补丁。

为每组使用独立源码副本和构建目录，使用对应版本的 `native/proot/build.ps1` 或 `build.sh`。各组应保留同一套编译参数。先核对构建结果与 [SHA256SUMS](../SHA256SUMS)。将下表各组的 arm64-v8a 主程序按表中名称放入 `app/arm64-v8a/`。A 的 loader 重命名为 `libproot-loader90.so`，D 的 loader 保留 `libproot-loader.so`。另放入相同的 `libtalloc.so`、`libandroid-shmem.so` 和 `libdshmobile_native.so`。

| 组 | 构建配方 | 文件 |
| --- | --- | --- |
| A | 仓库 `f32897039fabbaa918b9bf367008cfbcff07f082`，.90 原四补丁 | libproot90.so |
| B | 本次 .105 构建配方，暂不应用 03、04 | libprootPlain.so |
| C | 同 B，仅加 03 | libprootCache.so |
| D | 本次 .105 构建配方，含 03、04 | libproot.so |
| E | D 的补丁目录末尾追加 `E-105-statx.patch` | libprootStatx.so |
| F | A 的补丁目录末尾追加 `F-90-statx.patch` | libprootExit.so |
| G | 仅补测，在 D 的补丁目录末尾追加 `G-105-statx-learn.patch` | libprootAdaptive.so |

## 构建与运行

1. 从 A 对应的提交提取 `Directory.Build.props`、`src/DshMobile.Core`、`src/DshMobile.Native`、`src/DshMobile.Runtime` 和 `runtime-bundle/plugins`，保留相对目录。把同一提交的 `src/DshMobile.Android/Assets/{toolchain-cache,dshmobile}` 复制到 `app/Assets/`，`Resources/xml/network_security_config.xml` 复制到 `app/Resources/xml/`。
2. 在该工作目录应用 `git apply --ignore-space-change <本目录>/main.patch`，它只为独立 APK 选取主程序和配套 loader。运行 `dotnet build app/Perf.csproj -c Debug`。如目录不在本仓库下，使用同一版本的 SDK 和工作负载。主对照实测 APK SHA-256 为 `69c44983d37292fed191e1bc4df42447ed4d085e6f0e67a61421e7ff9d6a9eca`，本地签名及构建路径可能使复现包哈希不同。
3. 确认 `adb shell pm list packages io.github.maiji1990.dshmobile.prootbench` 没有已有安装。用 `adb install` 安装单独的签名 Debug APK。参考 [报告](../README.md) 中的 SHA-256，准备锁定版本的 ZIP 与 DSH 层。通过 `adb push` 放入测试设备专用的临时目录，文件名为 `bundle.zip` 和 `dsh.tar.zst`。使用 `run-as` 将它们复制到该包私有的 `files/` 中。以下为本次测试机的路径与命令，执行前确认路径属于本次实验。

```sh
adb shell run-as io.github.maiji1990.dshmobile.prootbench mkdir -p files
adb shell 'run-as io.github.maiji1990.dshmobile.prootbench sh -c "cat > files/bundle.zip" < /data/local/tmp/dsh-pr105-20261226/bundle.zip'
adb shell 'run-as io.github.maiji1990.dshmobile.prootbench sh -c "cat > files/dsh.tar.zst" < /data/local/tmp/dsh-pr105-20261226/dsh.tar.zst'
adb shell am start -W -n io.github.maiji1990.dshmobile.prootbench/.PerfActivity
adb shell run-as io.github.maiji1990.dshmobile.prootbench cat files/results.txt
```

4. 确保端口 3080 空闲并保持测试 Activity 在前台。首次执行会校验层包并安装。等待 `DONE`，完整保留输出，取标题和数字行生成 `main.csv`。出错时保留失败记录。完成后停止该测试包，将其私有的 `files/results.txt` 改名保存，保证补测独立记录。
5. 补测在上述主对照副本追加 `follow-up.patch`、`extra.patch` 和 G 程序，重新构建。仅对本次测试包使用 `adb install -r` 保留运行层和缓存，再运行同一 Activity，得到 `extra.csv` 和附加检查。补测实测 APK SHA-256 为 `c47a9638c21f9cd71aff0b025b301ad42b4f8bf1026b14b36a4c497823887679`。结束后卸载实验包并清理本次上传的临时层包。

## 新版 01 复测

1. 在已应用 `main.patch`、`follow-up.patch`、`extra.patch` 的独立工作目录上再应用 [statx.patch](statx.patch)。使用新 01 + 03 + 04 构建 H，将其 `libproot.so` 复制为 `app/arm64-v8a/libprootBatch.so`，保留 D 的默认文件名和 .105 loader。把 [probe.c.txt](probe.c.txt) 存为工作目录下的 `probe.c`，用 NDK 27.0.12077973 的 clang 构建，再按上文构建、安装独立应用。

```sh
clang --target=aarch64-linux-android34 -ffreestanding -nostdlib -static -fno-stack-protector -O2 -Wl,-z,max-page-size=16384 -o app/arm64-v8a/libprobe.so probe.c
```

2. 本轮 APK SHA-256 为 `e546ebb1f2371b7726afae90a9dba71df9062fed14465293ccc0a1f24eaeeff8`。沿用上文的层包和安装方式，确认 13890 空闲。仅在实验包私有目录准备下列测试覆盖文件 `files/user-data/.dsh/dshmobile/safe-mode/absolute-safe-mode.yml`。生产端口保持 3080。确保本轮首次运行前已准备工作区和目录，且没有上一轮的 `files/results.txt`。

```yaml
- id: webserver
  config:
    host: 127.0.0.1
    port: 13890
    tls: !!js ctx.webStartup.tls
    compression: gzip
    compressionLevel: 1
    compressionThresholdBytes: 1024
```

3. 启动实验 Activity 后等待 `DONE`。从 `results.txt` 导出标题和数字行作为 [statx.csv](../statx.csv)，余下行作为 [statx-checks.txt](../statx-checks.txt)。逐项检查 D、H 的 native、eperm、enosys 均为 `ok=True exit=0`，且后两项打印相应的 `fallback OK`。任何一项失败均不能通过兼容性验收。复算见[复测报告](../statx.md)。
