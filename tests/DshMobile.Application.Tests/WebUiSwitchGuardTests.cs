using DshMobile.Application.Runtime;

namespace DshMobile.Application.Tests;

public sealed class WebUiSwitchGuardTests
{
    [Fact]
    public void ConfirmedTransitionCannotDiscardWorkOrRestartUnknownBrowserTasks()
    {
        var ready = new WebUiSwitchGuard(false, false, false, false, false, true, true);
        Assert.Equal("OK", ready.Check(true, WebUiProfile.Full, true));
        Assert.Equal("WEBUI_NO_BROWSER", ready.Check(true, WebUiProfile.Full, false));
        Assert.Equal("WEBUI_STOP_REQUIRED", ready.Check(false, WebUiProfile.Full, true));
        Assert.Equal("OK", default(WebUiSwitchGuard).Check(false, null, false));
        Assert.Equal("WEBUI_STOP_REQUIRED", (ready with { HostReady = false }).Check(true, null, true));
        foreach (var busy in new[] { ready with { HasDraft = true }, ready with { ActiveWork = true },
                     ready with { TerminalOpen = true }, ready with { PortalBusy = true } })
            Assert.Equal("WEBUI_BUSY", busy.Check(true, WebUiProfile.Trimmed, true));
        var relay = ready with { RelayActive = true };
        Assert.Equal("WEBUI_RELAY_ACTIVE", relay.Check(true, WebUiProfile.Trimmed, true));
        Assert.Equal("WEBUI_RELAY_ACTIVE", relay.Check(true, WebUiProfile.Full, true));
        Assert.Equal("WEBUI_RELAY_ACTIVE", relay.Check(true, null, true));
        Assert.Equal("WEBUI_RELAY_ACTIVE", (relay with { ProcessOwned = false }).Check(false, null, false));
    }
}
