using DshMobile.Runtime.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace DshMobile.Runtime.Tests;

public sealed class PortalEntryRequestTests
{
    [Fact]
    public void FirstTokenRaceKeepsOnlyTheOriginalExplicitRequest()
    {
        var cases = Repo.Vectors("portal-entry.json").GetProperty("cases");
        Assert.Equal(9, cases.GetArrayLength());
        foreach (var scenario in cases.EnumerateArray())
        {
            var clock = new FakeTimeProvider();
            var entry = new PortalEntryRequest(clock);
            var current = new WebReadiness(clock);
            var process = current.Begin();
            var requested = scenario.GetProperty("tap").GetBoolean();
            var name = scenario.GetProperty("name").GetString();
            entry.Set(requested);
            entry.Reconcile(true, false, true, false, current.Read());
            Assert.Equal(requested, entry.Requested);
            current.Health(process, true, 401);
            entry.Reconcile(true, false, false, true, current.Read());
            Assert.Equal(requested, entry.Requested);
            Assert.False(current.Read().CanIssue);

            switch (scenario.GetProperty("event").GetString())
            {
                case "cancel":
                    entry.Set(false);
                    break;
                case "stop":
                    entry.Reconcile(true, false, false, false, current.Read());
                    break;
                case "browser-off":
                    entry.Reconcile(false, false, false, true, current.Read());
                    break;
                case "new-process":
                    process = current.Begin();
                    current.Health(process, true, 401);
                    break;
                case "network-lost":
                    current.Health(process, true, null);
                    entry.Reconcile(true, false, false, true, current.Read());
                    current.Health(process, true, 401);
                    break;
                case "token":
                    break;
                default:
                    Assert.Fail(name);
                    break;
            }

            clock.Advance(TimeSpan.FromMilliseconds(scenario.GetProperty("ms").GetInt32()));
            current.Rotate(process);
            Assert.True(current.Read().CanIssue);
            entry.Reconcile(true, true, false, true, current.Read());
            Assert.True(scenario.GetProperty("keep").GetBoolean() == entry.Requested, name);
            Assert.False(current.Read().Authenticated);
        }
    }

    [Fact]
    public void WaitingDoesNotExtendTheDeadlineAndAnExplicitRetryStillWorks()
    {
        var clock = new FakeTimeProvider();
        var entry = new PortalEntryRequest(clock);
        var current = new WebReadiness(clock);
        var process = current.Begin();
        current.Health(process, true, 401);
        entry.Set(true);
        for (var i = 0; i < 15; ++i)
        {
            entry.Reconcile(true, false, false, true, current.Read());
            Assert.True(entry.Requested);
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        entry.Reconcile(true, false, false, true, current.Read());
        Assert.False(entry.Requested);
        current.Rotate(process);
        entry.Reconcile(true, true, false, true, current.Read());
        Assert.False(entry.Requested);
        entry.Set(true);
        entry.Reconcile(true, true, false, true, current.Read());
        Assert.True(entry.Requested);
    }

    [Fact]
    public void OnlyAnAuthenticatedDocumentOfTheSameGenerationCanSurviveAProbeFailure()
    {
        var probe = Repo.Vectors("portal-entry.json").GetProperty("probeFailure");
        var clock = new FakeTimeProvider();
        var current = new WebReadiness(clock);
        var process = current.Begin();
        current.Health(process, true, 401);
        current.Rotate(process);
        var mounted = current.Read().Key;
        Assert.True(current.Page(mounted, false));

        current.Health(process, true, null);
        var offline = current.Read();
        Assert.False(offline.CanIssue);
        Assert.False(offline.Authenticated);
        Assert.Equal(WebPageState.Hold, offline.PageState(mounted, true));
        Assert.Equal(WebPageState.Unavailable, offline.PageState(mounted, false));
        Assert.Equal(WebPageState.Credential, offline.PageState(mounted with { Credential = 0 }, true));
        Assert.Equal(WebPageState.Process, offline.PageState(mounted with { Process = 0 }, true));
        Assert.False(current.Page(mounted, true));

        clock.Advance(TimeSpan.FromMilliseconds(probe.GetProperty("durationMs").GetInt32()));
        current.Health(process, true, 401);
        Assert.Equal(WebPageState.Current, current.Read().PageState(mounted, true));
        Assert.False(current.Read().Authenticated);
        current.Rotate(process);
        Assert.Equal(WebPageState.Credential, current.Read().PageState(mounted, true));
        current.End();
        Assert.Equal(WebPageState.Process, current.Read().PageState(mounted, true));
    }

    [Fact]
    public void TokenBeforeHttpOpensWithoutWaitingAndLossOfEligibilityClearsIntent()
    {
        var clock = new FakeTimeProvider();
        var entry = new PortalEntryRequest(clock);
        var current = new WebReadiness(clock);
        var id = current.Begin();
        entry.Set(true);
        current.Rotate(id);
        entry.Reconcile(true, false, true, false, current.Read());
        current.Health(id, true, 401);
        entry.Reconcile(true, true, false, true, current.Read());
        clock.Advance(TimeSpan.FromMinutes(1));
        entry.Reconcile(true, true, false, true, current.Read());
        Assert.True(entry.Requested);
        current.Health(id, true, 503);
        entry.Reconcile(true, false, false, true, current.Read());
        Assert.False(entry.Requested);
    }
}
