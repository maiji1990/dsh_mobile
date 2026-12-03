#region

using System.Security.Cryptography;
using System.Text;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using DshMobile.Application.Updates;
using DshMobile.Runtime;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.App.Updates;

/// <summary>
///     ADR-0049 决策 5：Android 平台的 App APK 安装器。打开 <see cref="PackageInstaller.Session" /> 前执行四重本地核验
///     （整文件 SHA-256、包名、versionCode、签名证书），任何一项不通过都 fail-closed 并返回稳定错误码；
///     APK 以流式写入会话，不落共享文件路径、不引入 <c>FileProvider</c>。
/// </summary>
public sealed class AndroidAppPackageInstaller : IAppPackageInstaller
{
    private const string SessionApkName = "base.apk";
    private const long MaxApkBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>等待系统安装回调的合理上限：超时即放弃会话，避免系统异常时永久挂起。</summary>
    private static readonly TimeSpan InstallStatusTimeout = TimeSpan.FromSeconds(30);

    private readonly Context _context;

    public AndroidAppPackageInstaller(Context context)
    {
        _context = context.ApplicationContext ?? context;
    }

    /// <summary>本应用当前是否已获得用户授予的“安装未知应用”权限；缺失时返回 false，绝不假定已授权。</summary>
    public bool CanRequestPackageInstalls()
    {
        return _context.PackageManager?.CanRequestPackageInstalls() ?? false;
    }

    /// <summary>
    ///     构造引导用户授予“安装未知应用”权限的系统设置页 Intent。仅供 UI 跳转，不授予任何权限，
    ///     也不替代系统自己的确认流程。
    /// </summary>
    public static Intent CreateUnknownSourcesSettingsIntent(Context context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new Intent
            (Settings.ActionManageUnknownAppSources, Android.Net.Uri.Parse($"package:{context.PackageName}"));
    }

    public async Task<AppInstallResult> InstallApkAsync(string apkPath, ReleaseArtifact artifact, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        // 1) 权限门禁先于任何文件与网络动作：未授权时如实失败，绝不尝试绕过系统设置。
        if (!CanRequestPackageInstalls())
            return new AppInstallResult
                (false, UpdateTransactionCodes.AppInstallPermissionRequired, "请先开启“允许安装来自此来源的应用”",
                 RequiresPermissionSettings: true);

        if (string.IsNullOrWhiteSpace(apkPath))
            return InvalidApk("APK 路径为空，无法安装");

        FileInfo apkFile;
        try
        {
            apkFile = new FileInfo(apkPath);
            if (!apkFile.Exists || apkFile.Length is <= 0 or > MaxApkBytes)
                return InvalidApk("APK 文件不存在、为空或超出大小上限");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return InvalidApk($"无法读取 APK 文件：{e.Message}");
        }

        // 2) 整文件 SHA-256：从磁盘流式重算，再与签名清单做常数时间比对；缺失或不可读一律失败。
        try
        {
            var actualSha = await ComputeSha256Async(apkFile.FullName, ct).ConfigureAwait(false);
            if (!FixedTimeEquals(actualSha, artifact.Sha256))
                return new AppInstallResult
                    (false, DownloadErrorCodes.Sha256Mismatch, "APK 整文件 SHA-256 与签名清单不一致");
        }
        catch (OperationCanceledException)
        {
            return new AppInstallResult(false, UpdateTransactionCodes.AppInstallCancelled, "安装已取消");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return InvalidApk($"计算 APK 摘要失败：{e.Message}");
        }

        // 3) 包名 / versionCode / 签名证书：读取 APK 归档与当前已安装应用的包信息后逐一比对。
        var packageManager = _context.PackageManager;
        var packageName = _context.PackageName;
        if (packageManager is null || string.IsNullOrWhiteSpace(packageName))
            return InvalidApk("无法读取当前应用包信息");

        PackageInfo? archiveInfo;
        PackageInfo? currentInfo;
        try
        {
            var flags = PackageManager.PackageInfoFlags.Of((long)PackageInfoFlags.SigningCertificates);
            archiveInfo = packageManager.GetPackageArchiveInfo(apkFile.FullName, flags);
            currentInfo = packageManager.GetPackageInfo(packageName, flags);
        }
        catch (PackageManager.NameNotFoundException)
        {
            return InvalidApk("系统无法读取当前应用或 APK 的包信息");
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            return InvalidApk($"读取 APK 包信息失败：{e.Message}");
        }

        if (archiveInfo is null || archiveInfo.PackageName is not { Length: > 0 })
            return InvalidApk("APK 结构无效或缺少包名，系统无法解析");

        if (!string.Equals(archiveInfo.PackageName, packageName, StringComparison.Ordinal))
            return new AppInstallResult
                (
                 false, UpdateTransactionCodes.AppPackageMismatch,
                 $"APK 包名 {archiveInfo.PackageName} 与当前应用 {packageName} 不一致"
                );

        if (currentInfo is null || currentInfo.PackageName is null)
            return InvalidApk("无法读取当前已安装应用的版本信息");

        if (archiveInfo.LongVersionCode <= currentInfo.LongVersionCode)
            return new AppInstallResult
                (
                 false, UpdateTransactionCodes.AppVersionDowngrade,
                 $"APK versionCode {archiveInfo.LongVersionCode} 不高于当前已安装版本 {currentInfo.LongVersionCode}"
                );

        // 双方都优先取当前签名者，并并入系统提供的轮换历史；没有交集就说明不是同一签名血脉。
        var archiveSigners = SignatureFingerprints(archiveInfo.SigningInfo, includeHistory: true);
        var currentSigners = SignatureFingerprints(currentInfo.SigningInfo, includeHistory: true);
        if (archiveSigners.Count == 0 || currentSigners.Count == 0 || !archiveSigners.Overlaps(currentSigners))
            return new AppInstallResult
                (false, UpdateTransactionCodes.AppSignatureMismatch, "APK 签名证书与当前已安装应用不一致");

        // 4) 四重核验全部通过后才打开系统安装会话；提交后由系统接管。
        return await CommitSessionAsync
                   (packageManager, packageName, apkFile, ct).ConfigureAwait(false);
    }

    /// <summary>
    ///     打开安装会话、流式写入 APK、注册显式可变 PendingIntent 并等待系统状态回调。
    ///     失败、取消或超时时放弃会话并清理回调表，绝不把“已提交”当成“已安装”。
    /// </summary>
    private async Task<AppInstallResult> CommitSessionAsync
        (PackageManager packageManager, string packageName, FileInfo apkFile, CancellationToken ct)
    {
        var sessionId = -1;
        PackageInstaller.Session? session = null;
        var completion = new TaskCompletionSource<AppInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handedOff = false;

        try
        {
            ct.ThrowIfCancellationRequested();

            var installer = packageManager.PackageInstaller
                            ?? throw new InvalidOperationException("系统未提供 PackageInstaller");
            var parameters = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            parameters.SetAppPackageName(packageName);
            parameters.SetSize(apkFile.Length);

            sessionId = installer.CreateSession(parameters);
            // 先登记等待者，再提交会话：系统可能在 Commit 返回前后立刻广播状态。
            AppUpdateInstallReceiver.RegisterSession(sessionId, completion);

            session = installer.OpenSession(sessionId);
            if (session is null)
                return FailSession
                    (installer, null, sessionId, UpdateTransactionCodes.AppInstallFailed, "无法打开系统安装会话");
            using (var input = new FileStream
                       (apkFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true))
            using (var output = session.OpenWrite(SessionApkName, 0, apkFile.Length))
            {
                await input.CopyToAsync(output, 64 * 1024, ct).ConfigureAwait(false);
                session.Fsync(output);
            }

            ct.ThrowIfCancellationRequested();

            // Android 14+（API 34+）要求显式声明可变性；这里使用指向本应用不导出接收器的显式 Intent。
            var statusIntent = new Intent(_context, typeof(AppUpdateInstallReceiver));
            using var pendingIntent = PendingIntent.GetBroadcast
                (
                 _context, sessionId, statusIntent,
                 PendingIntentFlags.Mutable | PendingIntentFlags.UpdateCurrent
                );
            if (pendingIntent is null)
                return FailSession
                    (installer, session, sessionId, UpdateTransactionCodes.AppInstallFailed, "无法创建系统安装状态回调");

            session.Commit(pendingIntent.IntentSender);

            // 30 秒只限制等待系统回调，并与调用方的取消令牌联动。
            using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            waitCts.CancelAfter(InstallStatusTimeout);
            AppInstallResult completed;
            try
            {
                completed = await completion.Task.WaitAsync(waitCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // 超时：与接收器竞争同一个完成源；若真实回调恰好先到，以真实结果为准，绝不伪造成功。
                var timeoutResult = new AppInstallResult
                    (false, UpdateTransactionCodes.AppInstallFailed, "等待系统安装确认超时，安装会话已放弃");
                if (!AppUpdateInstallReceiver.TryComplete(sessionId, timeoutResult) &&
                    completion.Task.IsCompletedSuccessfully)
                {
                    completed = await completion.Task.ConfigureAwait(false);
                    // 真实结果是失败时仍然放弃会话；真实结果是成功移交时保留系统的安装流程。
                    if (!completed.Ok) AbandonQuietly(installer, session, sessionId);
                }
                else
                {
                    AbandonQuietly(installer, session, sessionId);
                    return timeoutResult;
                }
            }

            handedOff = completed.Ok;
            return completed;
        }
        catch (OperationCanceledException)
        {
            AbandonQuietly(packageManager.PackageInstaller, session, sessionId);
            return new AppInstallResult(false, UpdateTransactionCodes.AppInstallCancelled, "安装已取消");
        }
        catch (Java.Lang.SecurityException)
        {
            AbandonQuietly(packageManager.PackageInstaller, session, sessionId);
            return new AppInstallResult
                (false, UpdateTransactionCodes.AppInstallPermissionRequired, "系统拒绝安装会话，请检查安装权限",
                 RequiresPermissionSettings: true);
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException
                                    or InvalidOperationException)
        {
            AbandonQuietly(packageManager.PackageInstaller, session, sessionId);
            return new AppInstallResult
                (false, UpdateTransactionCodes.AppInstallFailed, $"系统安装会话失败：{e.Message}");
        }
        finally
        {
            if (!handedOff) AppUpdateInstallReceiver.UnregisterSession(sessionId);
            session?.Dispose();
        }
    }

    private static AppInstallResult FailSession
        (
        PackageInstaller installer,
        PackageInstaller.Session? session,
        int sessionId,
        string code,
        string message
        )
    {
        AbandonQuietly(installer, session, sessionId);
        return new AppInstallResult(false, code, message);
    }

    /// <summary>放弃安装会话；清理失败不改变已经确定的失败结果，也不抛出到调用方。</summary>
    private static void AbandonQuietly(PackageInstaller? installer, PackageInstaller.Session? session, int sessionId)
    {
        try
        {
            session?.Abandon();
        }
        catch (Exception e) when (e is Java.Lang.Exception or ObjectDisposedException or InvalidOperationException)
        {
        }

        try
        {
            if (sessionId >= 0) installer?.AbandonSession(sessionId);
        }
        catch (Exception e) when (e is Java.Lang.Exception or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private static async Task<byte[]> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream
            (path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, true);
        return await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
    }

    /// <summary>以常数时间比较小写十六进制摘要，避免长度或前缀差异被用来掩盖篡改。</summary>
    private static bool FixedTimeEquals(byte[] actualHash, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(expectedHex)) return false;
        var actual = Encoding.ASCII.GetBytes(Convert.ToHexString(actualHash).ToLowerInvariant());
        var expected = Encoding.ASCII.GetBytes(expectedHex.Trim().ToLowerInvariant());
        return actual.Length == expected.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>
    ///     提取签名证书的 SHA-256 指纹集合。双方都优先取当前 APK 签名者，并并入系统提供的轮换历史；
    ///     任一集合为空或没有交集都视为签名不匹配（fail-closed）。
    /// </summary>
    private static HashSet<string> SignatureFingerprints(SigningInfo? signingInfo, bool includeHistory)
    {
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        if (signingInfo is null) return fingerprints;

        if (includeHistory)
            try
            {
                AddSignatures(fingerprints, signingInfo.GetSigningCertificateHistory());
            }
            catch (Java.Lang.Exception)
            {
                // 多签名者等情况系统可能不提供轮换历史；继续用当前签名者判断，空集合仍会 fail-closed。
            }

        try
        {
            AddSignatures(fingerprints, signingInfo.GetApkContentsSigners());
        }
        catch (Java.Lang.Exception)
        {
            // 签名信息不可读时保持空集合，由调用方按签名不匹配拒绝。
        }

        return fingerprints;
    }

    private static void AddSignatures(HashSet<string> fingerprints, Signature[]? signatures)
    {
        if (signatures is null) return;
        foreach (var signature in signatures)
        {
            if (signature is null) continue;
            byte[] bytes;
            try
            {
                bytes = signature.ToByteArray() ?? [];
            }
            catch (Java.Lang.Exception)
            {
                continue;
            }

            if (bytes.Length == 0) continue;
            fingerprints.Add(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        }
    }

    private static AppInstallResult InvalidApk(string message)
    {
        return new AppInstallResult(false, UpdateTransactionCodes.AppApkInvalid, message);
    }
}
