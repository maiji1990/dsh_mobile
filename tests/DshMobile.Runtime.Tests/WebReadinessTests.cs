using DshMobile.Runtime.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace DshMobile.Runtime.Tests;

public sealed class WebReadinessTests
{
    [Fact]
    public void HttpDoesNotGrantAnAuthenticatedPage()
    {
        var rows = Repo.Vectors("dsh-health-policy.json").GetProperty("web");
        Assert.Equal(6, rows.GetArrayLength());
        foreach (var r in rows.EnumerateArray())
        {
            var tracker = new WebReadiness(new FakeTimeProvider());
            var id = tracker.Begin();
            if (r.GetProperty("token").GetBoolean()) tracker.Rotate(id);
            tracker.Health(id, r.GetProperty("alive").GetBoolean(), r.GetProperty("status").GetInt32());
            var s = tracker.Read();
            Assert.Equal(r.GetProperty("http").GetBoolean(), s.HttpAlive);
            Assert.Equal(r.GetProperty("issue").GetBoolean(), s.CanIssue);
            Assert.False(s.Authenticated);
            Assert.False(s.Interactive);
        }
    }

    [Fact]
    public void TimeoutLateTokenAndOldCallbacksRemainIndependent()
    {
        var clock = new FakeTimeProvider();
        var tracker = new WebReadiness(clock);
        var id = tracker.Begin();
        tracker.Health(id, true, 401);
        clock.Advance(WebReadiness.TokenBudget);
        Assert.Equal("WEB_TOKEN_TIMEOUT", tracker.Read().Error);
        tracker.Rotate(id);
        var issued = tracker.Read();
        Assert.True(issued.CanIssue);
        Assert.Null(issued.Error);
        Assert.False(tracker.Page(issued.Key, true));
        Assert.True(tracker.Page(issued.Key, false));
        Assert.True(tracker.Page(issued.Key, true));
        Assert.True(tracker.Read().Interactive);
        tracker.Rotate(id);
        Assert.False(tracker.Page(issued.Key, true));
        Assert.False(tracker.Read().Authenticated);
        tracker.End();
        tracker.Rotate(id);
        tracker.Health(id, true, 200);
        Assert.False(tracker.Read().CanIssue);
        var next = tracker.Begin();
        Assert.NotEqual(id, next);
        tracker.Health(next, true, 401);
        tracker.Rotate(id);
        Assert.False(tracker.Read().CanIssue);
    }

    [Fact]
    public async Task ObserverFailureBacksOffWithoutInvalidatingTickets()
    {
        var time = new FakeTimeProvider();
        var tracker = new WebReadiness(time);
        var id = tracker.Begin();
        tracker.Health(id, true, 401);
        tracker.Rotate(id);
        var calls = 0;
        Task<DshHostResult> Fail(CancellationToken ct)
        {
            calls++;
            return Task.FromResult(new DshHostResult(false, "PROTOCOL_FAILED", null));
        }
        var ct = TestContext.Current.CancellationToken;
        await tracker.ObserveAsync(Fail, ct);
        await tracker.ObserveAsync(Fail, ct);
        Assert.Equal(1, calls);
        Assert.True(tracker.Read().CanIssue);
        Assert.Equal("WEB_OBSERVER_OFFLINE", tracker.Read().Error);
        time.Advance(TimeSpan.FromSeconds(2));
        var done = new TaskCompletionSource<DshHostResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = tracker.ObserveAsync(_ => done.Task, ct);
        tracker.Rotate(id);
        done.SetResult(new DshHostResult(true, "OK", null));
        await pending;
        Assert.False(tracker.Read().Observer);
    }
}
