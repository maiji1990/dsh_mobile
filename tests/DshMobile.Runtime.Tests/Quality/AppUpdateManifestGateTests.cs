#region

using System.Xml.Linq;

#endregion

namespace DshMobile.Runtime.Tests.Quality;

/// <summary>
///     ADR-0049 静态门禁：App 自更新必须声明系统安装权限、注册不导出的安装状态接收器、走
///     <c>PackageInstaller.Session</c> 而非共享文件路径，并且在极简启动页更新入口中暴露固定 id。
/// </summary>
public sealed class AppUpdateManifestGateTests
{
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";

    [Fact]
    public void Manifest_DeclaresInstallPermissionAndNonExportedReceiver_WithoutFileProvider()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        var manifestPath = Path.Combine(repoRoot, "src", "DshMobile.Android", "AndroidManifest.xml");
        var manifestText = File.ReadAllText(manifestPath);
        var manifest = XDocument.Parse(manifestText);

        var permissions = manifest.Descendants("uses-permission")
                                  .Select(e => (string?)e.Attribute(Android + "name"))
                                  .ToList();
        Assert.Contains("android.permission.REQUEST_INSTALL_PACKAGES", permissions, StringComparer.Ordinal);

        var receiver = manifest.Descendants("receiver")
                               .SingleOrDefault
                                   (e => string.Equals
                                        ((string?)e.Attribute(Android + "name"),
                                         "dshmobile.app.AppUpdateInstallReceiver", StringComparison.Ordinal));
        Assert.NotNull(receiver);
        Assert.Equal("false", (string?)receiver.Attribute(Android + "exported"));

        // ADR-0049 决策 5：APK 直接流式写入 PackageInstaller 会话，禁止引入 FileProvider 暴露共享路径。
        var providers = manifest.Descendants("provider")
                                .Select(e => (string?)e.Attribute(Android + "name") ?? string.Empty)
                                .ToList();
        Assert.DoesNotContain(providers, name => name.Contains("FileProvider", StringComparison.Ordinal));
    }

    [Fact]
    public void LaunchOverlay_ExposesPrimaryActionAndProgress_WithoutRetiredUpdateEntryLayouts()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        var layoutRoot = Path.Combine(repoRoot, "src", "DshMobile.Android", "Resources", "layout");

        var launchXml = File.ReadAllText(Path.Combine(layoutRoot, "view_launch_overlay.xml"));
        Assert.Contains("@+id/launch_btn_primary", launchXml, StringComparison.Ordinal);
        Assert.Contains("@+id/launch_progress", launchXml, StringComparison.Ordinal);

        Assert.False
            (File.Exists(Path.Combine(layoutRoot, "fragment_more.xml")), "fragment_more.xml 已退场，不应再存在");
        Assert.False
            (File.Exists(Path.Combine(layoutRoot, "activity_runtime.xml")),
             "activity_runtime.xml 已退场，不应再存在");
    }
}
