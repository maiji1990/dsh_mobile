// W15 启动轨迹边界单元测试：覆盖负耗时夹紧、sink 异常吞并与 Disabled 零观测行为。
using DshMobile.Core.Diagnostics;
using System.Text.Json;

namespace DshMobile.Core.Tests;

// 启动轨迹边界补充测试，只验证 StartupTrace 的观测安全边界。
public sealed class StartupTraceW15Tests
{
    // 解析 startup-perf 前缀后的 JSON 记录
    private static JsonElement ParseLine(string line)
    {
        Assert.StartsWith(StartupTrace.LogPrefix + " {", line, StringComparison.Ordinal);
        Assert.EndsWith("}", line, StringComparison.Ordinal);
        return JsonElement.Parse(line[(StartupTrace.LogPrefix.Length + 1)..]);
    }

    // 读取单条记录中的 elapsedMs 与 sinceStartMs
    private static (double ElapsedMs, double SinceStartMs) ReadTimes(string line)
    {
        var record = ParseLine(line);
        return
            (
            record.GetProperty("elapsedMs").GetDouble(),
            record.GetProperty("sinceStartMs").GetDouble()
            );
    }

    [Fact]
    public void EmitElapsed_NegativeDuration_ClampsElapsedToZero_AndKeepsSinceStartMonotonic()
    {
        var clock = new ManualClock(100d);
        var lines = new List<string>();
        var trace = StartupTrace.Start(lines.Add, "neg-elapsed", clock.Read);
        clock.Now = 250d;

        // 传入负耗时：elapsedMs 必须夹紧为 0，sinceStartMs 仍按当前时钟计算且不回退
        trace.EmitElapsed("dsh.first_output", -12.5d, StartupTrace.Ok);

        var (elapsedMs, sinceStartMs) = ReadTimes(Assert.Single(lines));
        Assert.Equal(0d, elapsedMs, 3);
        Assert.Equal(150d, sinceStartMs, 3);
        Assert.True(sinceStartMs >= 0d);
    }

    [Fact]
    public void Measure_ClockRollback_ClampsElapsedAndSinceStartToNonNegative()
    {
        var clock = new ManualClock(100d);
        var lines = new List<string>();
        var trace = StartupTrace.Start(lines.Add, "rollback-measure", clock.Read);
        clock.Now = 200d;
        var span = trace.Measure("sandbox.spawn");
        // 时钟回调发生负倒退，但仍在起点之后：elapsedMs 应夹紧为 0，sinceStartMs 不小于 0
        clock.Now = 150d;
        span.End();

        var (elapsedMs, sinceStartMs) = ReadTimes(Assert.Single(lines));
        Assert.Equal(0d, elapsedMs, 3);
        Assert.Equal(50d, sinceStartMs, 3);
        Assert.True(elapsedMs >= 0d);
        Assert.True(sinceStartMs >= 0d);
    }

    [Fact]
    public void EmitSpan_ClockRollback_ClampsElapsedAndSinceStartToNonNegative()
    {
        var clock = new ManualClock(100d);
        var lines = new List<string>();
        var trace = StartupTrace.Start(lines.Add, "rollback-emit", clock.Read);
        clock.Now = 150d;

        // startedMs 晚于当前时钟：结束时刻早于开始时刻，耗时必须夹紧为 0
        trace.EmitSpan("host.ready", 200d, StartupTrace.Ok);

        var (elapsedMs, sinceStartMs) = ReadTimes(Assert.Single(lines));
        Assert.Equal(0d, elapsedMs, 3);
        Assert.Equal(50d, sinceStartMs, 3);
        Assert.True(elapsedMs >= 0d);
        Assert.True(sinceStartMs >= 0d);
    }

    [Fact]
    public void ThrowingSink_NeverPropagates_OnEmitElapsed()
    {
        var trace = StartupTrace.Start(_ => throw new InvalidOperationException("sink failed"), "throw-elapsed");

        // EmitElapsed 属于发射路径：sink 异常必须被吞并
        var exception = Record.Exception
            (() => trace.EmitElapsed("dsh.first_output", 10d, StartupTrace.Ok));
        Assert.Null(exception);
        Assert.True(trace.Enabled);
    }

    [Fact]
    public void ThrowingSink_NeverPropagates_OnTraceSync_AndReturnsBodyResult()
    {
        var trace = StartupTrace.Start(_ => throw new InvalidOperationException("sink failed"), "throw-sync");
        var bodyRuns = 0;

        // TraceSync 应原样返回业务结果，且 sink 异常不传播
        var result = trace.TraceSync
            (
             "host.preconditions",
             () =>
             {
                 bodyRuns++;
                 return 42;
             }
            );
        Assert.Equal(42, result);
        Assert.Equal(1, bodyRuns);
    }

    [Fact]
    public async Task ThrowingSink_NeverPropagates_OnTraceAsyncWithResult()
    {
        var trace = StartupTrace.Start(_ => throw new InvalidOperationException("sink failed"), "throw-async-result");
        var detailsFactoryCalls = 0;

        // 泛型 TraceAsync 应返回业务值；sink 异常不传播，details 工厂仍按成功路径调用一次
        var result = await trace.TraceAsync
            (
             "coordinator.sync",
             () => Task.FromResult("completed"),
             _ =>
             {
                 detailsFactoryCalls++;
                 return new Dictionary<string, object?> { ["stream"] = "stdout" };
             }
            );
        Assert.Equal("completed", result);
        Assert.Equal(1, detailsFactoryCalls);
    }

    [Fact]
    public async Task ThrowingSink_NeverPropagates_OnTraceAsyncWithoutResult()
    {
        var trace = StartupTrace.Start(_ => throw new InvalidOperationException("sink failed"), "throw-async-void");
        var bodyRuns = 0;

        // 无返回值 TraceAsync 应正常执行业务体，sink 异常不传播
        await trace.TraceAsync
            (
             "host.ready",
             () =>
             {
                 bodyRuns++;
                 return Task.CompletedTask;
             }
            );
        Assert.Equal(1, bodyRuns);
    }

    [Fact]
    public void DisabledTrace_HasNoSink_AndAllEmitPathsAreNoOps()
    {
        var trace = StartupTrace.Disabled;
        Assert.False(trace.Enabled);
        Assert.Equal("", trace.RunId);

        // 所有观测入口都应是无副作用的空操作
        var span = trace.Measure("sandbox.spawn");
        var exception = Record.Exception
            (() =>
             {
                 span.End();
                 trace.EmitSpan("host.ready", 0d, StartupTrace.Ok);
                 trace.EmitElapsed("dsh.first_output", 5d, StartupTrace.Ok);
             });
        Assert.Null(exception);
        Assert.True(span.Ended);
    }

    [Fact]
    public void DisabledTrace_TraceSync_TransparentlyRunsBody_AndDoesNotTrace()
    {
        var runs = 0;
        var result = StartupTrace.Disabled.TraceSync
            (
             "host.preconditions",
             () =>
             {
                 runs++;
                 return 42;
             }
            );
        Assert.Equal(42, result);
        Assert.Equal(1, runs);

        // 业务异常必须原样透传，不能被静默吞掉
        var exception = Assert.Throws<InvalidOperationException>
            (() => StartupTrace.Disabled.TraceSync<int>("host.preconditions", () => throw new InvalidOperationException("body")));
        Assert.Equal("body", exception.Message);
    }

    [Fact]
    public async Task DisabledTrace_TraceAsync_TransparentlyRunsBody_AndSkipsDetailsFactory()
    {
        var runs = 0;
        var detailsFactoryCalls = 0;

        // 禁用轨迹下 details 工厂不应被调用，业务值原样返回
        var result = await StartupTrace.Disabled.TraceAsync
            (
             "coordinator.sync",
             () =>
             {
                 runs++;
                 return Task.FromResult(7);
             },
             _ =>
             {
                 detailsFactoryCalls++;
                 return new Dictionary<string, object?> { ["stream"] = "stdout" };
             }
            );
        Assert.Equal(7, result);
        Assert.Equal(1, runs);
        Assert.Equal(0, detailsFactoryCalls);

        // 无返回值重载同样透传业务体
        var voidRuns = 0;
        await StartupTrace.Disabled.TraceAsync
            (
             "host.ready",
             () =>
             {
                 voidRuns++;
                 return Task.CompletedTask;
             }
            );
        Assert.Equal(1, voidRuns);

        // 业务异常在异步路径下也必须原样透传
        var exception = await Assert.ThrowsAsync<InvalidOperationException>
            (() => StartupTrace.Disabled.TraceAsync("coordinator.sync", () => throw new InvalidOperationException("async-body")));
        Assert.Equal("async-body", exception.Message);
    }

    // 可按需推进或倒退的手动时钟
    private sealed class ManualClock(double now)
    {
        public double Now { get; set; } = now;

        public double Read()
        {
            return Now;
        }
    }
}
