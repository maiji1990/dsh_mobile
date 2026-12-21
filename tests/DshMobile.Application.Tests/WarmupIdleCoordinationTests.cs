#region

using DshMobile.Application.Runtime;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>5C：空闲自动停机与回前台预热的闭环——只有用户手动停止才抑制预热，空闲回收不抑制。</summary>
public sealed class WarmupIdleCoordinationTests
{
    [Fact]
    public void MissingDshLayerCannotStartWarmupAfterRuntimeImport()
    {
        Assert.False(WarmupPolicy.LayersReady(true, null));
        Assert.False(WarmupPolicy.LayersReady(true, " "));
        Assert.False(WarmupPolicy.LayersReady(false, "0.3.0-rc.3"));
        Assert.True(WarmupPolicy.LayersReady(true, "0.3.0-rc.3"));
    }

    [Fact]
    public void IdleAutoStop_KeepsWarmupEligible_WhenBackToForeground()
    {
        // 后台满 3 分钟且无租约、Agent Idle：允许空闲优雅停机。
        Assert.Equal
            (
             IdleStopDecision.Stop,
             IdleStopPolicy.Decide
                 (
                  true,
                  true,
                  false,
                  true,
                  TimeSpan.FromMinutes(3),
                  TimeSpan.FromMinutes(3)
                 )
            );

        // 空闲停机不置位“用户已停止”，回前台后仍可按 WarmupPolicy 自动预热。
        Assert.Equal
            (
             WarmupDecision.Start,
             WarmupPolicy.Decide(true, false, false, true, false, false)
            );

        // 只有用户主动停止（_userStopped）才抑制预热。
        Assert.Equal
            (
             WarmupDecision.UserStopped,
             WarmupPolicy.Decide(true, true, false, true, false, false)
            );
    }

    [Fact]
    public void IdleThreshold_RemainsThreeMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(3), IdleStopPolicy.DefaultIdleThreshold);
    }
}
