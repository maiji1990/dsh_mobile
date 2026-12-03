#region

using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Application.Updates;

/// <summary>
///     App APK 安装移交结果（ADR-0049）。<see cref="Code" /> 必须是稳定错误码；失败绝不能映射为成功。
/// </summary>
/// <param name="Ok">是否已成功移交给系统安装器。</param>
/// <param name="Code">稳定结果码；成功为 <see cref="DshMobile.Runtime.RuntimeErrorCodes.Ok" />。</param>
/// <param name="Message">可展示给用户的说明；可为 null。</param>
/// <param name="RequiresPermissionSettings">失败是否因缺少“安装未知应用”权限，需要引导用户前往系统设置。</param>
public sealed record AppInstallResult(bool Ok, string Code, string? Message, bool RequiresPermissionSettings = false);

/// <summary>
///     App 自身 APK 的安装器抽象（ADR-0049 决策 5）：编排层只负责验签下载与整文件 SHA-256 校验，平台实现负责打开
///     <c>PackageInstaller.Session</c> 并把 APK 移交给系统安装确认页。接口保持纯托管，零 Android 依赖。
/// </summary>
public interface IAppPackageInstaller
{
    /// <summary>本应用当前是否已获得用户授予的“安装未知应用”权限。</summary>
    bool CanRequestPackageInstalls();

    /// <summary>
    ///     把已通过整文件 SHA-256 校验的 APK 移交给系统安装器。实现方必须在打开安装会话前复核包名、versionCode 与
    ///     签名证书，并以稳定错误码如实返回失败原因。
    /// </summary>
    /// <param name="apkPath">已校验的 APK 本地路径。</param>
    /// <param name="artifact">清单中的 APK 制品（用于核对版本与校验信息）。</param>
    /// <param name="ct">取消令牌，仅控制本方法自身的等待与文件读取。</param>
    Task<AppInstallResult> InstallApkAsync(string apkPath, ReleaseArtifact artifact, CancellationToken ct);
}
