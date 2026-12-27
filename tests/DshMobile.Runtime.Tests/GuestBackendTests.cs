using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

public sealed class GuestBackendTests
{
    [Fact]
    public void OnlyTheLocalDshStartupUrlCanSupplyAContainerToken()
    {
        const string origin = "http://127.0.0.1:3080";
        Assert.Equal("aZ_3-Q", DshLaunchToken.TryParseLocal($"dsh web: {origin}/?token=aZ_3-Q"));
        foreach (var url in new[] { "https://127.0.0.1:3080/?token=x", "http://127.0.0.1:3081/?token=x",
                     "http://remote:3080/?token=x", "http://remote@127.0.0.1:3080/?token=x",
                     $"{origin}/admin?token=x", $"{origin}/?token=", $"{origin}/?token=x&token=y",
                     $"{origin}/?token=x#other", $"{origin}/?token=x other" })
            Assert.Null(DshLaunchToken.TryParseLocal($"dsh web: {url}"));
    }

    [Fact]
    public void OnlyCompleteProcListingsCanRejectTheKernel()
    {
        Assert.Null(GuestBackendSelection.CheckNamespaces([]));
        Assert.Null(GuestBackendSelection.CheckNamespaces(["mnt"]));
        Assert.Null(GuestBackendSelection.CheckNamespaces(["mnt", "uts", "pid", "ipc"]));
        foreach (var other in new[] { "ipc", "pid", "net" })
            Assert.Equal(DroidspacesLauncher.KernelUnsupported,
                GuestBackendSelection.CheckNamespaces(["mnt", "uts", other]));
    }

    [Fact]
    public void AllCommandsMustReleaseTheirLeaseBeforeSwitching()
    {
        var selection = new GuestBackendSelection();
        using var first = selection.Acquire();
        using var second = selection.Acquire();
        Assert.Equal(GuestBackend.PRoot, first.Backend);
        first.Dispose();
        first.Dispose();
        Assert.False(selection.TrySelect(GuestBackend.Droidspaces));
        second.Dispose();
        Assert.True(selection.TrySelect(GuestBackend.Droidspaces));
        Assert.False(selection.TrySelect((GuestBackend)99));
        using var third = selection.Acquire();
        Assert.Equal(GuestBackend.Droidspaces, third.Backend);
        Assert.False(selection.TrySelect(GuestBackend.PRoot));
    }

    [Fact]
    public void AReplacementHostCannotReuseThePreviousPortalGeneration()
    {
        var layout = new RuntimeLayout("files", null, "lib");
        var first = new WebReadiness(TimeProvider.System, layout.NextWebProcess);
        first.Rotate(first.Begin());
        var mounted = first.Read().Key;
        first.End();
        Assert.True(layout.Backends.TrySelect(GuestBackend.Droidspaces));
        var replacement = new WebReadiness(TimeProvider.System, layout.NextWebProcess);
        replacement.Rotate(replacement.Begin());
        Assert.Equal(mounted.Credential, replacement.Read().Key.Credential);
        Assert.Equal(WebPageState.Process, replacement.Read().PageState(mounted, true));
    }
}
