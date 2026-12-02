#region

using DshMobile.Application.Runtime;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>ADR-0031: the eager-warmup decision, independent of Android and of the host.</summary>
public sealed class WarmupPolicyTests
{
    [Fact]
    public void StartsOnlyWhenEveryConstraintPasses()
    {
        Assert.Equal(WarmupDecision.Start, WarmupPolicy.Decide(true, false, false, true, false, false));
    }

    [Theory]
    [InlineData(WarmupDecision.Disabled, false, false, false, true, false, false)]
    [InlineData(WarmupDecision.UserStopped, true, true, false, true, false, false)]
    [InlineData(WarmupDecision.Busy, true, false, true, true, false, false)]
    [InlineData(WarmupDecision.RuntimeNotReady, true, false, false, false, false, false)]
    [InlineData(WarmupDecision.LowBattery, true, false, false, true, true, false)]
    [InlineData(WarmupDecision.PowerSave, true, false, false, true, false, true)]
    public void EachConstraintSuppressesTheStart
        (WarmupDecision expected, bool enabled, bool userStopped, bool busy, bool idle, bool lowBattery, bool powerSave)
    {
        Assert.Equal(expected, WarmupPolicy.Decide(enabled, userStopped, busy, idle, lowBattery, powerSave));
    }

    [Fact]
    public void DisabledWinsOverEverything()
    {
        Assert.Equal(WarmupDecision.Disabled, WarmupPolicy.Decide(false, true, true, false, true, true));
    }

    [Fact]
    public void UserStopWinsOverBusyAndRuntimeState()
    {
        Assert.Equal(WarmupDecision.UserStopped, WarmupPolicy.Decide(true, true, true, false, false, false));
    }
}
