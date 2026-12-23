using DshMobile.Runtime.Hosting;

namespace DshMobile.Runtime.Tests;

/// <summary>
/// W08-03 / W08-04：受限门户页返回策略与恢复跟踪器的纯逻辑单元测试。
/// </summary>
public sealed class PortalRecoveryPolicyTests
{
    private const int Port = 48001;
    private static readonly WebGeneration Active = new(4, 2);

    // 同源普通路径（含非法 hash 路由）可安全页内返回；空历史、启动票据页、跨源、其他端口、非当前页与代次不一致都交回原生出口。
    [Fact]
    public void DecideBack_AllowsSameOriginSafeHistory_AndRejectsTicketOrCrossOriginWithoutStoppingHost()
    {
        // 同源普通路径：放行页内返回。
        Assert.Equal(PortalBackDecision.GoBack,
            PortalRecoveryPolicy.DecideBack(true, "http://127.0.0.1:48001/", Port, Active, Active));
        Assert.Equal(PortalBackDecision.GoBack,
            PortalRecoveryPolicy.DecideBack(true, "http://127.0.0.1:48001/#/chat", Port, Active, Active));

        // 空历史：交回原生出口。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true, null, Port, Active, Active));
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true, "", Port, Active, Active));

        // 含 nonce 的启动票据页（当前代次完全匹配也不允许在页内返回）。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true,
                "http://127.0.0.1:48001/__dshmobile/launch?nonce=" + new string('0', 32),
                Port, Active, Active));

        // 跨源地址。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true, "https://example.com/", Port, Active, Active));

        // 其他端口。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true, "http://127.0.0.1:48002/", Port, Active, Active));

        // 非当前页。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(false, "http://127.0.0.1:48001/", Port, Active, Active));

        // 代次不一致。
        Assert.Equal(PortalBackDecision.ExitToNative,
            PortalRecoveryPolicy.DecideBack(true, "http://127.0.0.1:48001/", Port, Active, new WebGeneration(5, 2)));
    }

    // 同一代次内超过自动恢复上限后锁定；显式 Reset 与换代次都能重置计数与锁定。
    [Fact]
    public void Tracker_LimitsAutomaticRecoveriesPerGeneration_AndResetsOnNewGenerationOrExplicitReload()
    {
        var tracker = new PortalRecoveryTracker();
        Assert.Equal(2, PortalRecoveryTracker.DefaultMaxAutoRecoveries);
        var generation = new WebGeneration(4, 2);
        tracker.BeginNavigation(generation);

        // 第 1 次失败：允许自动恢复。
        var first = tracker.RecordFailure(generation, PortalFailureKind.RendererGone);
        Assert.Equal(PortalRecoveryAction.AutoRetry, first.Action);
        Assert.False(first.LockGeneration);
        Assert.Equal(1, first.FailureCount);
        Assert.Equal(nameof(PortalFailureKind.RendererGone), first.FailureReason);
        Assert.False(tracker.IsLocked);
        Assert.Equal(1, tracker.FailureCount);

        // 第 2 次失败：仍允许自动恢复。
        var second = tracker.RecordFailure(generation, PortalFailureKind.BlankTimeout);
        Assert.Equal(PortalRecoveryAction.AutoRetry, second.Action);
        Assert.False(second.LockGeneration);
        Assert.Equal(2, second.FailureCount);
        Assert.Equal(nameof(PortalFailureKind.BlankTimeout), second.FailureReason);
        Assert.False(tracker.IsLocked);
        Assert.Equal(2, tracker.FailureCount);

        // 第 3 次失败：超过上限，锁定本代次，禁止无限重载。
        var third = tracker.RecordFailure(generation, PortalFailureKind.LoadError);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, third.Action);
        Assert.True(third.LockGeneration);
        Assert.Equal(3, third.FailureCount);
        Assert.Equal(nameof(PortalFailureKind.LoadError), third.FailureReason);
        Assert.True(tracker.IsLocked);
        Assert.Equal(3, tracker.FailureCount);

        // 显式重载：计数清零且解除锁定。
        tracker.Reset();
        Assert.Equal(0, tracker.FailureCount);
        Assert.False(tracker.IsLocked);
        Assert.Equal(generation, tracker.Generation);

        // 再次锁定当前代次，随后换代次自动清零计数与锁定状态。
        var again = tracker.RecordFailure(generation, PortalFailureKind.LoadError);
        Assert.Equal(PortalRecoveryAction.AutoRetry, again.Action);
        Assert.False(again.LockGeneration);
        Assert.Equal(1, again.FailureCount);

        // 第 2 次仍为 AutoRetry 且不锁定（计数 = 2）。
        var secondAgain = tracker.RecordFailure(generation, PortalFailureKind.LoadError);
        Assert.Equal(PortalRecoveryAction.AutoRetry, secondAgain.Action);
        Assert.False(secondAgain.LockGeneration);
        Assert.Equal(2, secondAgain.FailureCount);
        Assert.False(tracker.IsLocked);

        // 第 3 次超过上限（FailureCount == 3 > 2）才锁定。
        var thirdAgain = tracker.RecordFailure(generation, PortalFailureKind.LoadError);
        Assert.True(thirdAgain.LockGeneration);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, thirdAgain.Action);
        Assert.Equal(3, thirdAgain.FailureCount);
        Assert.True(tracker.IsLocked);

        var nextGeneration = new WebGeneration(5, 1);
        tracker.BeginNavigation(nextGeneration);
        Assert.Equal(nextGeneration, tracker.Generation);
        Assert.Equal(0, tracker.FailureCount);
        Assert.False(tracker.IsLocked);

        // RecordFailure 遇到新代次时也会自动切换并重置，且首次失败重新计数为 1。
        var switched = tracker.RecordFailure(new WebGeneration(5, 3), PortalFailureKind.BlankTimeout);
        Assert.Equal(new WebGeneration(5, 3), tracker.Generation);
        Assert.Equal(1, switched.FailureCount);
        Assert.Equal(PortalRecoveryAction.AutoRetry, switched.Action);
        Assert.False(switched.LockGeneration);
        Assert.False(tracker.IsLocked);
    }

    // 缺引擎与认证失败首次即锁定，不浪费自动恢复机会。
    [Fact]
    public void Tracker_EngineMissingAndAuthFailure_LockGenerationImmediately()
    {
        var engineTracker = new PortalRecoveryTracker();
        var engineGeneration = new WebGeneration(4, 2);
        engineTracker.BeginNavigation(engineGeneration);
        var engineOutcome = engineTracker.RecordFailure(engineGeneration, PortalFailureKind.EngineMissing);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, engineOutcome.Action);
        Assert.True(engineOutcome.LockGeneration);
        Assert.Equal(1, engineOutcome.FailureCount);
        Assert.Equal(nameof(PortalFailureKind.EngineMissing), engineOutcome.FailureReason);
        Assert.True(engineTracker.IsLocked);
        Assert.Equal(1, engineTracker.FailureCount);

        var authTracker = new PortalRecoveryTracker();
        var authGeneration = new WebGeneration(4, 2);
        authTracker.BeginNavigation(authGeneration);
        var authOutcome = authTracker.RecordFailure(authGeneration, PortalFailureKind.AuthFailed);
        Assert.Equal(PortalRecoveryAction.LockedNativeFallback, authOutcome.Action);
        Assert.True(authOutcome.LockGeneration);
        Assert.Equal(1, authOutcome.FailureCount);
        Assert.Equal(nameof(PortalFailureKind.AuthFailed), authOutcome.FailureReason);
        Assert.True(authTracker.IsLocked);
        Assert.Equal(1, authTracker.FailureCount);
    }

    // 回收草稿提示跨代次保留，直到首次提交或显式消费才清除。
    [Fact]
    public void Tracker_LowMemoryOrProcessRecreation_PreservesRecycledDraftNoticeUntilCommitted()
    {
        var tracker = new PortalRecoveryTracker();
        tracker.BeginNavigation(new WebGeneration(4, 2));

        tracker.MarkRecycled();
        Assert.True(tracker.RecycledDraftNoticePending);

        // 跨代次开始导航不会清除回收草稿提示。
        tracker.BeginNavigation(new WebGeneration(6, 1));
        Assert.True(tracker.RecycledDraftNoticePending);

        // 显式消费后清零，再次消费返回 false。
        Assert.True(tracker.ConsumeRecycledNotice());
        Assert.False(tracker.RecycledDraftNoticePending);
        Assert.False(tracker.ConsumeRecycledNotice());

        // 再次回收后由首次提交清除。
        tracker.MarkRecycled();
        Assert.True(tracker.RecycledDraftNoticePending);
        tracker.MarkCommitted();
        Assert.False(tracker.RecycledDraftNoticePending);
        Assert.False(tracker.ConsumeRecycledNotice());
    }
}
