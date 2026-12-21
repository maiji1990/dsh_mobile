#region

using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;
using System.Collections.Concurrent;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     改造 3：挂起中的审批在可见性变化后重路由到悬浮窗时，队列必须主动拉起
///     <see cref="IOverlayApprovalChannel.PresentAsync" />，且同一 <see cref="InterlockQueue.Request" /> 只能被认领一次；
///     请求已结算 / 取消后的重路由或迟到的悬浮窗回调不得再叠卡；悬浮窗返回 UnableToShow / 被平台阻塞时按既有
///     降级路径回到通知栏，不能把审批卡死。
/// </summary>
public sealed class RelayApprovalRerouteTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DirectOverlay_CannotOverrideSettlementOrDeadline(bool parked)
    {
        var cases = Repo.Vectors("relay-approval.json").GetProperty("directOverlayRace");
        Assert.Equal(7, cases.GetArrayLength());
        foreach (var row in cases.EnumerateArray())
        {
            var env = new Env { CanNotify = true };
            var late = new TaskCompletionSource<InterlockChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            var overlay = new RecordingOverlay { CanShowFlag = true, Script = _ => late.Task };
            var routes = new ConcurrentQueue<InterlockChannel>();
            var queue = NewQueue(env, overlay, routes);
            var prompt = Prompt("ui.key", 100_000) with { AllowsSessionGrant = false };
            var ct = TestContext.Current.CancellationToken;
            var call = parked ? queue.PresentParkedAsync(prompt, 1000, ct) : queue.PresentForParkAsync(prompt, ct);
            var id = queue.Snapshot().Displayed!.Id;
            Assert.Single(overlay.Presented);
            var first = row.GetProperty("first").GetString();
            switch (first)
            {
                case "notification":
                case "page":
                    env.Foreground = first == "page";
                    if (env.Foreground) queue.Reroute();
                    else overlay.OnHidden!.Invoke();
                    Assert.Equal(env.Foreground ? InterlockChannel.Page : InterlockChannel.Notification, routes.Last());
                    Assert.True(queue.ResolveCurrent(InterlockChoice.Deny, id));
                    break;
                case "timeout":
                    env.Clock = prompt.DeadlineAtMs;
                    break;
                case "cancel":
                    queue.CancelAll();
                    break;
                case "overlay":
                    break;
                default:
                    throw new InvalidOperationException(first);
            }

            late.SetResult(Enum.Parse<InterlockChoice>(row.GetProperty("late").GetString()!));
            Assert.Equal(row.GetProperty("expected").GetString(), (await call.WaitAsync(TimeSpan.FromSeconds(3), ct)).ToString());
            Assert.False(queue.ResolveCurrent(InterlockChoice.AllowOnce, id));
            Assert.Null(queue.Snapshot().Displayed);
        }
    }

    [Fact]
    public async Task ParkedOverlay_OldCallbackCannotAnswerANewRequestWithIdenticalArgs()
    {
        var env = new Env { CanNotify = true };
        var overlay = new RecordingOverlay { CanShowFlag = true };
        var queue = NewQueue(env, overlay, new ConcurrentQueue<InterlockChannel>());
        var first = Prompt("ui.key", 100_000);
        var ct = TestContext.Current.CancellationToken;
        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentForParkAsync(first, ct));
        queue.CancelAll();
        env.Foreground = true;
        var next = first with { DeadlineAtMs = 101_000 };
        var call = queue.PresentParkedAsync(next, 5000, ct);
        var id = queue.Snapshot().Displayed!.Id;
        overlay.OnParkedChoice!.Invoke(first, InterlockChoice.AllowOnce);
        Assert.Equal(id, queue.Snapshot().Displayed!.Id);
        Assert.True(queue.ResolveCurrent(InterlockChoice.Deny, id));
        Assert.Equal(InterlockChoice.Deny, await call);
    }

    [Fact]
    public async Task ApprovalAtDeadline_IsNotAcceptedEvenBeforeTheTimerCallback()
    {
        var env = new Env { Foreground = true };
        var queue = NewQueue(env, new RecordingOverlay(), new ConcurrentQueue<InterlockChannel>());
        var prompt = Prompt("ui.key", 100_000);
        var call = queue.PresentParkedAsync(prompt, 5000, TestContext.Current.CancellationToken);
        var id = queue.Snapshot().Displayed!.Id;
        env.Clock = prompt.DeadlineAtMs;
        Assert.False(queue.ResolveCurrent(InterlockChoice.AllowOnce, id));
        Assert.Equal(InterlockChoice.Expired, await call);
        Assert.Null(queue.Snapshot().Displayed);
    }

    [Fact]
    public async Task Reroute_FromPageToOverlay_PresentsThePendingRequestOnlyOnce()
    {
        var env = new Env { Foreground = true };
        var overlay = new RecordingOverlay { CanShowFlag = true };
        var routes = new ConcurrentQueue<InterlockChannel>();
        var queue = NewQueue(env, overlay, routes);
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        var id = queue.Snapshot().Displayed!.Id;
        Assert.Empty(overlay.Presented);
        Assert.DoesNotContain(InterlockChannel.Overlay, routes);

        env.Foreground = false;
        queue.Reroute();
        await WaitUntil(() => overlay.Presented.Count == 1);

        // 同一 request.Id 只认领一次：并发 / 连续重路由不能再叠出第二张悬浮卡。
        for (var i = 0; i < 4; i++) queue.Reroute();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Single(overlay.Presented);
        Assert.Equal(id, queue.Snapshot().Displayed!.Id);
        Assert.Contains(InterlockChannel.Overlay, routes);

        queue.CancelAll();
    }

    [Fact]
    public async Task Reroute_FromNotificationToOverlay_PresentsTheSameRequest()
    {
        var env = new Env { Foreground = false, CanNotify = true };
        var overlay = new RecordingOverlay { CanShowFlag = false };
        var routes = new ConcurrentQueue<InterlockChannel>();
        var queue = NewQueue(env, overlay, routes);
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        var id = queue.Snapshot().Displayed!.Id;
        Assert.Contains(InterlockChannel.Notification, routes);
        Assert.Empty(overlay.Presented);

        // 悬浮窗权限恢复后重路由：必须主动拉起 PresentAsync，而不是只发一个路由事件继续干等。
        overlay.CanShowFlag = true;
        queue.Reroute();
        await WaitUntil(() => overlay.Presented.Count == 1);
        Assert.Equal(prompt, overlay.Presented[0]);
        Assert.Equal(id, queue.Snapshot().Displayed!.Id);

        queue.CancelAll();
    }

    [Fact]
    public async Task Reroute_AfterTheRequestWasAnswered_DoesNotPresentAnOverlay()
    {
        var env = new Env { Foreground = true };
        var overlay = new RecordingOverlay { CanShowFlag = true };
        var routes = new ConcurrentQueue<InterlockChannel>();
        var queue = NewQueue(env, overlay, routes);
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        var id = queue.Snapshot().Displayed!.Id;
        Assert.True(queue.ResolveCurrent(InterlockChoice.Deny, id));
        Assert.Null(queue.Snapshot().Displayed);

        env.Foreground = false;
        queue.Reroute();
        queue.Reroute();
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.Empty(overlay.Presented);
        Assert.Equal(0, overlay.WithdrawCount);
    }

    [Fact]
    public async Task CancelledRequest_DoesNotPresentOrKeepAnOverlay()
    {
        var env = new Env { Foreground = true };
        var overlay = new RecordingOverlay { CanShowFlag = true };
        var queue = NewQueue(env, overlay, new ConcurrentQueue<InterlockChannel>());
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        queue.CancelAll();
        env.Foreground = false;
        queue.Reroute();
        await Task.Delay(150, TestContext.Current.CancellationToken);

        Assert.Empty(overlay.Presented);
        Assert.Null(queue.Snapshot().Displayed);
    }

    [Fact]
    public async Task OverlayCompletion_AfterConcurrentSettle_WithdrawsInsteadOfLeavingACard()
    {
        var env = new Env { Foreground = true };
        var gate = new TaskCompletionSource<InterlockChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlay = new RecordingOverlay { CanShowFlag = true, Script = _ => gate.Task };
        var queue = NewQueue(env, overlay, new ConcurrentQueue<InterlockChannel>());
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        var id = queue.Snapshot().Displayed!.Id;

        env.Foreground = false;
        queue.Reroute();
        await WaitUntil(() => overlay.Presented.Count == 1);

        // 悬浮窗还在等用户时，请求被另一条路径（页内卡片 / 通知 / 取消）结算。
        Assert.True(queue.ResolveCurrent(InterlockChoice.Deny, id));
        Assert.Null(queue.Snapshot().Displayed);

        gate.TrySetResult(InterlockChoice.Awaiting);
        await WaitUntil(() => overlay.WithdrawCount > 0);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        // 迟到的 Awaiting 只负责撤下自己，绝不能再认领 / 拉起第二张卡。
        Assert.Single(overlay.Presented);
        Assert.False(overlay.IsPresented());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reroute_OverlayUnableToShowOrBlocked_FallsBackToNotification(bool throws)
    {
        var env = new Env { Foreground = true, CanNotify = true };
        var overlay = new RecordingOverlay { CanShowFlag = true };
        if (throws)
            overlay.Script = _ => throw new InvalidOperationException("window blocked by platform");
        else
            overlay.Script = _ => Task.FromResult(InterlockChoice.UnableToShow);
        var routes = new ConcurrentQueue<InterlockChannel>();
        var posted = new ConcurrentQueue<int>();
        var queue = new InterlockQueue
            (
             () => env.Foreground,
             p =>
             {
                 routes.Enqueue(p.Via);
                 if (p.Via == InterlockChannel.Notification && p.Request is { } r) posted.Enqueue(r.Id);
             },
             overlay,
             () => env.Blind,
             () => env.CanNotify,
             () => env.OtherCard,
             _ => { },
             () => env.Clock,
             0,
             1
            );
        var prompt = Prompt("ui.click", 100_000);

        Assert.Equal(InterlockChoice.Awaiting, await queue.PresentAsync(prompt, CancellationToken.None));
        var id = queue.Snapshot().Displayed!.Id;

        env.Foreground = false;
        queue.Reroute();
        await WaitUntil(() => posted.Contains(id));

        Assert.Single(overlay.Presented);
        Assert.Equal(InterlockChannel.Notification, routes.Last());
        // 请求仍在等待：降级只换呈现面，不假装成功/失败。
        Assert.Equal(id, queue.Snapshot().Displayed!.Id);

        queue.CancelAll();
    }

    private static InterlockQueue NewQueue
        (Env env, IOverlayApprovalChannel overlay, ConcurrentQueue<InterlockChannel> routes)
    {
        return new InterlockQueue
            (
             () => env.Foreground,
             p => routes.Enqueue(p.Via),
             overlay,
             () => env.Blind,
             () => env.CanNotify,
             () => env.OtherCard,
             _ => { },
             () => env.Clock,
             0,
             1
            );
    }

    private static ApprovalPrompt Prompt(string capability, long deadlineAtMs)
    {
        return new ApprovalPrompt
            (capability, "args", false, "节点 7", RiskLevel.Low, 1, "nodeId=7", true, deadlineAtMs,
             RelayCapabilityGroup.UiInteract);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "condition not reached");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    private sealed class Env
    {
        public bool Blind;
        public bool CanNotify;
        public long Clock;
        public bool Foreground;
        public bool OtherCard;
    }

    private sealed class RecordingOverlay : IOverlayApprovalChannel
    {
        private readonly Lock _gate = new();
        private readonly List<ApprovalPrompt> _presented = [];

        public Func<ApprovalPrompt, Task<InterlockChoice>>? Script { get; set; }

        public bool CanShowFlag { get; set; }

        public int WithdrawCount { get; private set; }

        public IReadOnlyList<ApprovalPrompt> Presented
        {
            get
            {
                lock (_gate)
                {
                    return [.. _presented];
                }
            }
        }

        public Action<ApprovalPrompt, InterlockChoice>? OnParkedChoice { get; set; }

        public Action? OnHidden { get; set; }

        public bool CanShow()
        {
            return CanShowFlag;
        }

        public async Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                _presented.Add(prompt);
            }

            var choice = Script is null ? InterlockChoice.Awaiting : await Script(prompt).ConfigureAwait(false);
            if (choice == InterlockChoice.Awaiting) lock (_gate) _presentedNow = true;
            return choice;
        }

        private bool _presentedNow;

        public bool IsPresented()
        {
            lock (_gate)
            {
                return _presentedNow;
            }
        }

        public void Withdraw()
        {
            lock (_gate)
            {
                WithdrawCount++;
                _presentedNow = false;
            }
        }
    }
}
