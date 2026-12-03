namespace DshMobile.Runtime.Plugins;

/// <summary>运行时安装器的三态结果：已是最新、已安装（需重启 DSH 生效）、失败。</summary>
public enum SduiDescribeInstallStatus
{
    /// <summary>文件与 cordis 补丁都已是期望内容，无需重启。</summary>
    UpToDate,

    /// <summary>写入了文件或追加了补丁行：重启 DSH 后 <c>sduiDescribe/describe</c> 才可用。</summary>
    InstalledRestartRequired,

    /// <summary>安装失败；<see cref="SduiDescribeInstallResult.Diagnostic" /> 给出可读原因，绝不假装成功。</summary>
    Failed
}

/// <summary>安装器结果；<see cref="Code" /> 为稳定错误码（成功为 <see cref="RuntimeErrorCodes.Ok" />）。</summary>
public sealed record SduiDescribeInstallResult(SduiDescribeInstallStatus Status, string Code, string? Diagnostic)
{
    /// <summary>非失败即视为安装器完成（是否需要重启由 <see cref="Status" /> 表达）。</summary>
    public bool Ok => Status != SduiDescribeInstallStatus.Failed;
}

/// <summary>
///     <c>@dshmobile/sdui-describe</c> Host-only 插件的运行时安装器（ADR-0038 B2）：
///     把内嵌的 <c>package.json</c> / <c>index.js</c> 原子写入 web profile 的 <c>node_modules</c>，
///     并在 <c>cordis.patch.yml</c> 缺少对应 <c>insert</c> 行时原子追加。
///     <para>
///         边界：只写本插件自己的两个文件与一条补丁记录；不联网、不执行包管理器、不改动其它条目与注释。
///         目标文件不是 YAML 序列时拒绝改写（返回失败），避免破坏用户自定义的 profile 补丁。
///     </para>
/// </summary>
public static class SduiDescribePluginInstaller
{
    /// <summary>Host 侧 Typert 服务包名（同时是 Cordis 插件名）。</summary>
    public const string PackageName = "@dshmobile/sdui-describe";

    /// <summary><c>cordis.patch.yml</c> 中本插件的稳定 entry id。</summary>
    private const string PatchEntryId = "dshmobile-sdui-describe";

    /// <summary>安装失败时的稳定错误码。</summary>
    public const string InstallFailedCode = "SDUI_DESCRIBE_INSTALL_FAILED";

    /// <summary>包在 profile 内的相对目录（POSIX 形式，便于诊断展示）。</summary>
    public const string PackageRelativeDirectory = "node_modules/@dshmobile/sdui-describe";

    private const string PackageJsonResource = "DshMobile.SduiDescribe.package.json";
    private const string IndexJsResource = "DshMobile.SduiDescribe.index.js";
    private const string PackageJsonFileName = "package.json";
    private const string IndexJsFileName = "index.js";

    /// <summary>目标包在宿主文件系统上的绝对目录。</summary>
    public static string PackageDirectory(RuntimeLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return Path.Combine
            (
             GuestPluginService.WebProfileHostDir(layout),
             "node_modules",
             "@dshmobile",
             "sdui-describe"
            );
    }

    /// <summary>
    ///     确保 Host-only describe 插件已安装并已在 profile 补丁中启用。
    ///     幂等：内容一致且补丁已存在时返回 <see cref="SduiDescribeInstallStatus.UpToDate" />。
    /// </summary>
    /// <param name="layout">运行层布局（使用 <c>user-data/.dsh/profiles/web</c>）。</param>
    public static SduiDescribeInstallResult EnsureInstalled(RuntimeLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var assembly = typeof(SduiDescribePluginInstaller).Assembly;
        var packageJson = SduiHostPluginInstallerCore.ReadEmbeddedResource(assembly, PackageJsonResource);
        var indexJs = SduiHostPluginInstallerCore.ReadEmbeddedResource(assembly, IndexJsResource);
        if (packageJson is null || indexJs is null)
        {
            return new SduiDescribeInstallResult(
                SduiDescribeInstallStatus.Failed,
                InstallFailedCode,
                "内置的 describe 插件资源缺失，无法安装。");
        }

        try
        {
            var directory = PackageDirectory(layout);
            var changed = SduiHostPluginInstallerCore.WriteIfChanged
                (
                 Path.Combine(directory, PackageJsonFileName),
                 packageJson
                );
            changed |= SduiHostPluginInstallerCore.WriteIfChanged
                (
                 Path.Combine(directory, IndexJsFileName),
                 indexJs
                );

            var patchFile = GuestPluginService.WebProfilePatchFile(layout);
            var patch = SduiHostPluginInstallerCore.EnsurePatchEntry(patchFile, PatchEntryId, PackageName);
            if (!patch.Ok)
            {
                return new SduiDescribeInstallResult(
                    SduiDescribeInstallStatus.Failed,
                    InstallFailedCode,
                    patch.Diagnostic);
            }

            return new SduiDescribeInstallResult(
                changed || patch.Changed
                    ? SduiDescribeInstallStatus.InstalledRestartRequired
                    : SduiDescribeInstallStatus.UpToDate,
                RuntimeErrorCodes.Ok,
                null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new SduiDescribeInstallResult(
                SduiDescribeInstallStatus.Failed,
                InstallFailedCode,
                $"写入 describe 插件失败：{ex.GetType().Name}");
        }
    }
}
