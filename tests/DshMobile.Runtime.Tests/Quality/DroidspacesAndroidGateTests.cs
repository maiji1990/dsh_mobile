using System.Xml.Linq;

namespace DshMobile.Runtime.Tests.Quality;

/// <summary>ADR-0056 / 0057. Native selection changes how the same local WebUI starts.</summary>
public sealed class DroidspacesAndroidGateTests
{
    private static readonly string AndroidRoot = Path.Combine(RepoLocator.FindRepoRoot(), "src", "DshMobile.Android");
    private static readonly XNamespace Android = "http://schemas.android.com/apk/res/android";
    private static readonly XNamespace App = "http://schemas.android.com/apk/res-auto";

    [Fact]
    public void BackendSelector_IsAlwaysOnTheStatusCardAndIsNotRestoredByAndroid()
    {
        var launch = XDocument.Load(Path.Combine(AndroidRoot, "Resources", "layout", "view_launch_overlay.xml"));
        var card = Assert.Single(launch.Descendants(),
            element => (string?)element.Attribute(Android + "id") == "@+id/launch_status_card");
        var selector = Assert.Single(card.Descendants("com.google.android.material.button.MaterialButtonToggleGroup"));
        Assert.Equal("true", (string?)selector.Attribute(App + "singleSelection"));
        Assert.Equal("true", (string?)selector.Attribute(App + "selectionRequired"));
        Assert.Equal("false", (string?)selector.Attribute(Android + "saveEnabled"));
        Assert.DoesNotContain(selector.AncestorsAndSelf(), e => e.Attribute(Android + "visibility") is not null);
        var buttons = selector.Elements("com.google.android.material.button.MaterialButton").ToArray();
        Assert.Equal(new[] { "@+id/launch_btn_backend_proot", "@+id/launch_btn_backend_chroot", "@+id/launch_btn_backend_droidspaces" },
            buttons.Select(button => (string?)button.Attribute(Android + "id")));
        foreach (var button in buttons)
        {
            Assert.Equal("true", (string?)button.Attribute(Android + "filterTouchesWhenObscured"));
            Assert.Equal("false", (string?)button.Attribute(Android + "saveEnabled"));
            Assert.Equal("48dp", (string?)button.Attribute(Android + "minHeight"));
            Assert.Equal("wrap_content", (string?)button.Attribute(Android + "layout_width"));
            Assert.Equal("1", (string?)button.Attribute(Android + "layout_weight"));
        }
    }

    [Fact]
    public void NativeSelection_RequiresConfirmationAndNeverStartsOrInstallsTheRuntime()
    {
        var launch = File.ReadAllText(Path.Combine(AndroidRoot, "MainActivity.Launch.cs"));
        var begin = launch.IndexOf("private int? BackendBlockReason(", StringComparison.Ordinal);
        var end = launch.IndexOf("private void RenderTools(", StringComparison.Ordinal);
        Assert.True(begin >= 0 && end > begin);
        var selection = launch[begin..end];
        Assert.Contains("_bridge.Runtime.HostOwnsProcesses", selection);
        Assert.Contains("_bridge.Runtime.Terminals.Count", selection);
        Assert.Contains("GuestBackend.Droidspaces => (ResourceConstant.Id.launch_btn_backend_droidspaces", selection);
        Assert.Contains("GuestBackend.Chroot => (ResourceConstant.Id.launch_btn_backend_chroot", selection);
        Assert.Contains("if (backend == GuestBackend.PRoot)", selection);
        Assert.Contains("chroot ? ResourceConstant.String.launch_backend_chroot_message", selection);
        Assert.Contains("SetPositiveButton(ResourceConstant.String.launch_backend_confirm_action", selection);
        Assert.Contains("SelectBackendAsync(backend));", selection);
        Assert.Contains("FilterTouchesWhenObscured = true", selection);
        Assert.Contains("Orientation.Vertical", selection);
        Assert.Contains("CHROOT_ROOT_REQUIRED", selection);
        Assert.Contains("await _bridge.Runtime.SelectBackendAsync(backend)", selection);
        Assert.Contains("ResourceConstant.String.launch_backend_error", selection);
        Assert.Contains("_terminalBtn.Enabled = !_selectingBackend && backend == GuestBackend.PRoot", selection);
        foreach (var forbidden in new[]
                 {
                     "StartActivity(", "RunStartAsync(", "OnlineInstall", "RuntimeInstalled", "OpenOfficialChat(",
                     "UiPrefs.", "GetSharedPreferences(", "Process.Start(", "Ssh", "WebView"
                 })
            Assert.DoesNotContain(forbidden, selection);

        Assert.DoesNotContain("DroidspacesExtra", launch);
        Assert.False(File.Exists(Path.Combine(AndroidRoot, "Terminal", "TerminalActivity.Droidspaces.cs")));
        Assert.False(File.Exists(Path.Combine(AndroidRoot, "Resources", "layout", "activity_droidspaces.xml")));
    }
}
