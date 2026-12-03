#region

using DshMobile.Application.Network;
using Microsoft.Extensions.Time.Testing;

#endregion

namespace DshMobile.Application.Tests.Network;

public sealed class NetworkChangeCoalescerTests
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void Offer_IsLeadingEdge_AndCollapsesTheBurst()
    {
        var coalescer = new NetworkChangeCoalescer(TimeSpan.FromMilliseconds(1500), _time);

        Assert.True(coalescer.Offer());
        _time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.False(coalescer.Offer());
        _time.Advance(TimeSpan.FromMilliseconds(900));
        Assert.False(coalescer.Offer());
    }

    [Fact]
    public void Offer_AfterTheWindow_SchedulesAgain()
    {
        var coalescer = new NetworkChangeCoalescer(TimeSpan.FromMilliseconds(1500), _time);
        Assert.True(coalescer.Offer());

        _time.Advance(TimeSpan.FromMilliseconds(1600));

        Assert.True(coalescer.Offer());
    }

    [Fact]
    public void Reset_AllowsTheNextChangeImmediately()
    {
        var coalescer = new NetworkChangeCoalescer(TimeSpan.FromMilliseconds(1500), _time);
        Assert.True(coalescer.Offer());
        coalescer.Reset();

        Assert.True(coalescer.Offer());
    }

    [Fact]
    public void DefaultDebounce_IsOneAndAHalfSeconds()
    {
        Assert.Equal(1500, NetworkChangeCoalescer.DefaultDebounce.TotalMilliseconds);
    }
}
