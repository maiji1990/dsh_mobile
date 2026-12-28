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

    [Fact]
    public void LaunchOverlay_HasAnIndependentCheckBetweenChannelAndNetwork()
    {
        var android = Path.Combine(RepoLocator.FindRepoRoot(), "src", "DshMobile.Android");
        var launch = XDocument.Load(Path.Combine(android, "Resources", "layout", "view_launch_overlay.xml"));
        XElement ById(string id) => launch.Descendants().Single(e =>
            (string?)e.Attribute(Android + "id") == "@+id/" + id);

        // The primary setup action becomes Start once the layers exist. Check must survive that change.
        var check = ById("launch_btn_check_updates");
        Assert.Same(check, ById("launch_channel_group").Parent!.ElementsAfterSelf().First());
        Assert.Same(ById("launch_btn_network"), check.ElementsAfterSelf().First());
        Assert.Equal("com.google.android.material.button.MaterialButton", check.Name.LocalName);
        Assert.Equal("@string/update_check", (string?)check.Attribute(Android + "text"));
        Assert.Equal("48dp", (string?)check.Attribute(Android + "minHeight"));
        Assert.Equal("visible", (string?)check.Attribute(Android + "visibility") ?? "visible");

        var activity = File.ReadAllText(Path.Combine(android, "MainActivity.Launch.cs"));
        Assert.Contains("ResourceConstant.Id.launch_btn_check_updates", activity, StringComparison.Ordinal);
        Assert.Contains("UpdateUi.ShowCheckResult(", activity, StringComparison.Ordinal);
    }
}
