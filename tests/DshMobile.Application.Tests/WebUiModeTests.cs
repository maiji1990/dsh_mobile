using System.Text.Json;
using DshMobile.Application.Runtime;

namespace DshMobile.Application.Tests;

public sealed class WebUiModeTests
{
    private static readonly WebUiPreferences Initial = new(WebUiMode.Native, WebUiMode.Native);
    private static readonly WebUiChoice Native = new(WebUiMode.Native);
    private static readonly WebUiChoice Browser = new(WebUiMode.Browser);

    private static JsonDocument Vectors() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "webui-mode.json")));

    [Fact]
    public void UpgradeIsIdempotentAndNeverPromotesLegacyToEmbedded()
    {
        using var data = Vectors();
        var rows = data.RootElement.GetProperty("migration");
        Assert.True(rows.GetArrayLength() >= 8);
        foreach (var row in rows.EnumerateArray())
        {
            var pref = WebUiPreferences.Restore(row[0].GetBoolean(), row[1].GetString(), row[2].GetString());
            Assert.Equal(row[3].GetString(), pref.Requested.ToString());
            var key = WebUiPreferences.Key(pref.Requested);
            var saved = pref.LastSuccessful is { } last ? WebUiPreferences.Key(last) : null;
            Assert.Equal(pref, WebUiPreferences.Restore(row[0].GetBoolean(), key, saved));
        }
        Assert.Equal(["LastSuccessful", "Requested"],
            typeof(WebUiPreferences).GetProperties().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void CommitOnlyWhenTheMatchingPageOpens()
    {
        using var data = Vectors();
        var cases = data.RootElement.GetProperty("cases");
        var messages = data.RootElement.GetProperty("messages");
        Assert.True(cases.GetArrayLength() >= 12);
        foreach (var row in cases.EnumerateArray())
        {
            var flow = new WebUiSwitch(Initial, Native, WebUiProfile.Trimmed);
            Assert.Equal("OK", flow.Request(Browser, false));
            var code = "";
            foreach (var step in row[0].GetString()!.Split(' '))
            {
                code = flow.Advance(flow.Generation, flow.Step, Enum.Parse<WebUiSignal>(step));
                Assert.False(string.IsNullOrWhiteSpace(messages.GetProperty(code).GetString()));
            }
            Assert.Equal(row[1].GetString(), flow.Step.ToString());
            Assert.Equal(row[2].GetString(), code);
            if (flow.Active == Browser)
            {
                Assert.EndsWith("Authenticated Opened", row[0].GetString());
                Assert.Equal(new WebUiPreferences(WebUiMode.Browser, WebUiMode.Browser), flow.Preferences);
            }
            else Assert.Equal(Initial, flow.Preferences);
            if (code == "WEBUI_CANCELED") Assert.Equal(Native, flow.Active);
        }
    }

    [Fact]
    public void StaleAndDuplicateCallbacksCannotChangeTheCurrentSwitch()
    {
        var flow = new WebUiSwitch(Initial, Native, WebUiProfile.Trimmed);
        Assert.Equal("WEBUI_BUSY", flow.Request(Browser, true));
        Assert.Equal("OK", flow.Request(Browser, false));
        var old = flow.Generation;
        Assert.Equal("WEBUI_BUSY", flow.Request(Native, false));
        Assert.Equal("OK", flow.Advance(old, WebUiStep.Confirm, WebUiSignal.Confirmed));
        Assert.Equal("WEBUI_STALE", flow.Advance(old, WebUiStep.Confirm, WebUiSignal.Failed));
        Assert.Equal(WebUiStep.Revoke, flow.Step);
        flow.Invalidate(null);
        Assert.Equal("OK", flow.Request(Native, false));
        Assert.Equal("WEBUI_STALE", flow.Advance(old, WebUiStep.Confirm, WebUiSignal.Confirmed));
        Assert.Equal(Native, flow.Pending);
        Assert.Equal(WebUiStep.Confirm, flow.Step);
        Assert.Null(flow.Running);
        Assert.Equal(Initial, flow.Preferences);
    }

    [Fact]
    public void FailedStopCannotSpawnAnotherProcess()
    {
        var flow = new WebUiSwitch(Initial, Native, WebUiProfile.Trimmed);
        flow.Request(Browser, false);
        flow.Advance(flow.Generation, WebUiStep.Confirm, WebUiSignal.Confirmed);
        flow.Advance(flow.Generation, WebUiStep.Revoke, WebUiSignal.Revoked);
        Assert.Equal("WEBUI_SWITCH_FAILED", flow.Advance(flow.Generation, WebUiStep.Stop, WebUiSignal.Failed));
        Assert.Equal("WEBUI_STALE", flow.Advance(flow.Generation, WebUiStep.Stop, WebUiSignal.Stopped));
        Assert.Equal("WEBUI_BUSY", flow.Request(Browser, false));
        Assert.Equal(WebUiProfile.Trimmed, flow.Running);
    }

    [Theory]
    [InlineData(WebUiTarget.Local)]
    [InlineData(WebUiTarget.Remote)]
    public void ReuseLocalRuntimeAndKeepRemoteTransient(WebUiTarget target)
    {
        var flow = new WebUiSwitch(Initial, Native, WebUiProfile.Full);
        var next = new WebUiChoice(WebUiMode.Browser, target);
        Assert.Equal("OK", flow.Request(next, false, remoteIsolated: target == WebUiTarget.Remote));
        foreach (var ev in new[] { WebUiSignal.Confirmed, WebUiSignal.Revoked, WebUiSignal.Authenticated, WebUiSignal.Opened })
            Assert.Equal("OK", flow.Advance(flow.Generation, flow.Step, ev));
        Assert.Equal(next, flow.Active);
        Assert.Equal(WebUiProfile.Full, flow.Running);
        Assert.Equal(target == WebUiTarget.Remote ? Initial : new(WebUiMode.Browser, WebUiMode.Browser), flow.Preferences);
    }

    [Fact]
    public void RestartForPermissionChangesButNotForContainerChanges()
    {
        using var data = Vectors();
        var rows = data.RootElement.GetProperty("switchProfile");
        Assert.True(rows.GetArrayLength() >= 5);
        foreach (var row in rows.EnumerateArray())
        {
            var from = new WebUiChoice(Enum.Parse<WebUiMode>(row[0].GetString()!));
            var to = new WebUiChoice(Enum.Parse<WebUiMode>(row[1].GetString()!));
            var flow = new WebUiSwitch(new(from.Mode, from.Mode), from, from.LocalProfile);
            Assert.Equal("OK", flow.Request(to, false, true));
            Assert.Equal("OK", flow.Advance(flow.Generation, WebUiStep.Confirm, WebUiSignal.Confirmed));
            Assert.Equal("OK", flow.Advance(flow.Generation, WebUiStep.Revoke, WebUiSignal.Revoked));
            Assert.Equal(row[2].GetString(), flow.Step.ToString());
            Assert.Equal(from.Mode, flow.Preferences.Requested);
        }
    }

    [Fact]
    public void InterruptedRemoteSwitchesCannotCommitAcrossGenerationsOrStopLocalRuntime()
    {
        var saved = new WebUiPreferences(WebUiMode.Browser, WebUiMode.Browser);
        var flow = new WebUiSwitch(saved, Browser, WebUiProfile.Full);
        var remote = new WebUiChoice(WebUiMode.Browser, WebUiTarget.Remote);
        // Exercise the future isolated transport contract with synthetic identities only.
        foreach (var signal in new[] { WebUiSignal.Authenticated, WebUiSignal.Opened })
        {
            Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(remote, false));
            Assert.Equal("OK", flow.Request(remote, false, remoteIsolated: true));
            var old = flow.Generation;
            Assert.Equal("OK", flow.Advance(old, WebUiStep.Confirm, WebUiSignal.Confirmed));
            Assert.Equal("OK", flow.Advance(old, WebUiStep.Revoke, WebUiSignal.Revoked));
            if (signal == WebUiSignal.Opened)
                Assert.Equal("OK", flow.Advance(old, WebUiStep.Authenticate, WebUiSignal.Authenticated));
            var late = flow.Step;
            flow.Invalidate(WebUiProfile.Full);
            Assert.Equal("WEBUI_STALE", flow.Advance(old, late, signal));
            Assert.Null(flow.Active);
            Assert.Equal(saved, flow.Preferences);
            Assert.Equal(WebUiProfile.Full, flow.Running);
        }
        Assert.Equal("OK", flow.Request(Browser, false));
        foreach (var ev in new[] { WebUiSignal.Confirmed, WebUiSignal.Revoked, WebUiSignal.Authenticated, WebUiSignal.Opened })
            Assert.Equal("OK", flow.Advance(flow.Generation, flow.Step, ev));
        Assert.Equal(Browser, flow.Active);
    }

    [Fact]
    public void UnsupportedTargetsDoNotMutateState()
    {
        var flow = new WebUiSwitch(Initial, Native, WebUiProfile.Trimmed);
        Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(new(WebUiMode.Embedded), false));
        Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(new(WebUiMode.Compatible, WebUiTarget.Remote), false));
        Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(new(WebUiMode.Browser, WebUiTarget.Remote), false));
        Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(new(WebUiMode.Embedded, WebUiTarget.Remote), false, true));
        Assert.Equal("WEBUI_UNAVAILABLE", flow.Request(new((WebUiMode)99), false));
        Assert.Equal(WebUiStep.Idle, flow.Step);
        Assert.Equal(0, flow.Generation);
        Assert.Equal(Native, flow.Active);
    }
}
