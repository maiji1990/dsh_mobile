using System.Text.Json;
using DshMobile.Application.Runtime;

namespace DshMobile.Application.Tests;

public sealed class ForegroundServiceLifetimeTests
{
    [Fact]
    public void EachTransitionDispatchesOnlyTheExpectedPlatformCall()
    {
        using var data = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, "foreground-service.json")));
        Assert.True(data.RootElement.GetArrayLength() >= 8);
        foreach (var sequence in data.RootElement.EnumerateArray())
        {
            var lifetime = new ForegroundServiceLifetime();
            Assert.True(sequence.GetArrayLength() > 0);
            foreach (var step in sequence.EnumerateArray())
            {
                var calls = new List<string>();
                switch (step[0].GetString())
                {
                    case "acquire": lifetime.Acquire(() => calls.Add("start")); break;
                    case "release": lifetime.Release(() => calls.Add("stop")); break;
                    case "promote": lifetime.Promoted(() => calls.Add("stopSelf")); break;
                    default: throw new InvalidDataException(step.GetRawText());
                }
                Assert.Equal(step[1].GetString(), string.Join(",", calls));
            }
        }
    }

    [Fact]
    public void DeniedStartCanBeRetriedAndDoesNotLoseAPreviousService()
    {
        var lifetime = new ForegroundServiceLifetime();
        var denied = new ForegroundServiceUnavailableException(new InvalidOperationException());
        Assert.Same(denied, Assert.Throws<ForegroundServiceUnavailableException>(
            () => lifetime.Acquire(() => throw denied)));
        lifetime.Release(() => Assert.Fail("No start was accepted."));
        var starts = 0;
        lifetime.Acquire(() => starts++);
        Assert.Equal(1, starts);
        lifetime.Promoted(() => Assert.Fail("Still needed."));
        Assert.Same(denied, Assert.Throws<ForegroundServiceUnavailableException>(
            () => lifetime.Acquire(() => throw denied)));
        var stops = 0;
        lifetime.Release(() => stops++);
        Assert.Equal(1, stops);
    }

    [Fact]
    public async Task PromotionRacingWithReleaseStopsExactlyOnce()
    {
        var lifetime = new ForegroundServiceLifetime();
        var ct = TestContext.Current.CancellationToken;
        for (var i = 0; i < 100; i++)
        {
            var stops = 0;
            lifetime.Acquire(() => { });
            await Task.WhenAll(
                Task.Run(() => lifetime.Promoted(() => Interlocked.Increment(ref stops)), ct),
                Task.Run(() => lifetime.Release(() => Interlocked.Increment(ref stops)), ct));
            Assert.Equal(1, stops);
        }
    }
}
