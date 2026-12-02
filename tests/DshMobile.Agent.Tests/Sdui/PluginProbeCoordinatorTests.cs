#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using System.Globalization;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>ADR-0042：应用级只读试跑协调器的单飞、复用、迟到结果与失效语义。</summary>
public sealed class PluginProbeCoordinatorTests
{
    [Fact]
    public async Task Start_RunsInBackground_AndPublishesSucceeded()
    {
        var gateway = new GatedGateway();
        using var coordinator = new PluginProbeCoordinator(gateway, maxConcurrency: 3);
        var document = Document();
        var completion = NextCompletion(coordinator);

        var running = coordinator.Start("pkg", "1.0.0", document);

        Assert.Equal(PluginProbeState.Running, running.State);
        Assert.Equal(2, gateway.Calls); // 后台已启动（等待闸门）
        gateway.Release();
        var snapshot = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginProbeState.Succeeded, snapshot.State);
        Assert.Equal(2, snapshot.SourceCount);
        Assert.Equal(0, snapshot.FailureCount);
        Assert.Equal(PluginProbeState.Succeeded, coordinator.TryGet("pkg", "1.0.0")!.State);
    }

    [Fact]
    public async Task Start_SameDocument_IsSingleFlight_AndReusesCompletedResult()
    {
        var gateway = new GatedGateway();
        using var coordinator = new PluginProbeCoordinator(gateway);
        var document = Document();
        var completion = NextCompletion(coordinator);

        var first = coordinator.Start("pkg", "1.0.0", document);
        var second = coordinator.Start("pkg", "1.0.0", document);
        Assert.Equal(first.DocumentKey, second.DocumentKey);
        Assert.Equal(2, gateway.Calls); // 第二次没有启动新探测

        gateway.Release();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var reused = coordinator.Start("pkg", "1.0.0", document);
        Assert.Equal(PluginProbeState.Succeeded, reused.State);
        Assert.Equal(2, gateway.Calls); // TTL 内复用，不再压插件
    }

    [Fact]
    public async Task Start_Forced_ReProbesAfterCompletion()
    {
        var gateway = new GatedGateway();
        using var coordinator = new PluginProbeCoordinator(gateway);
        var document = Document();
        var completion = NextCompletion(coordinator);
        coordinator.Start("pkg", "1.0.0", document);
        gateway.Release();
        await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));

        _ = coordinator.Start("pkg", "1.0.0", document, true);
        Assert.Equal(4, gateway.Calls);
    }

    [Fact]
    public async Task LateResult_ForChangedDocument_IsDiscarded()
    {
        var gateway = new GatedGateway();
        using var coordinator = new PluginProbeCoordinator(gateway);
        var stale = Document("old");
        var fresh = Document("new");
        var events = new List<PluginProbeSnapshot>();
        var completed = new TaskCompletionSource<PluginProbeSnapshot>
            (TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += snapshot =>
        {
            lock (events)
            {
                events.Add(snapshot);
            }

            if (snapshot.State != PluginProbeState.Running) completed.TrySetResult(snapshot);
        };

        _ = coordinator.Start("pkg", "1.0.0", stale);
        var freshSnapshot = coordinator.Start("pkg", "1.0.0", fresh);
        gateway.Release();

        var final = await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);
        Assert.Equal(freshSnapshot.DocumentKey, final.DocumentKey);
        Assert.Equal(freshSnapshot.DocumentKey, coordinator.TryGet("pkg", "1.0.0")!.DocumentKey);
        lock (events)
        {
            Assert.DoesNotContain
                (
                 events, snapshot =>
                     snapshot.State != PluginProbeState.Running &&
                     string.Equals(snapshot.DocumentKey, PluginSduiProbeCoordinatorKey(stale), StringComparison.Ordinal)
                );
        }
    }

    [Fact]
    public async Task AllProtocolFailures_PublishesAllFailed()
    {
        var gateway = new GatedGateway { FailProtocol = true };
        using var coordinator = new PluginProbeCoordinator(gateway);
        var completion = NextCompletion(coordinator);

        _ = coordinator.Start("pkg", "1.0.0", Document());
        gateway.Release();

        var snapshot = await completion.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PluginProbeState.AllFailed, snapshot.State);
        Assert.Equal(2, snapshot.FailureCount);
        Assert.Equal(2, snapshot.Diagnostics.Count);
    }

    [Fact]
    public void Invalidate_DropsEntry()
    {
        var gateway = new GatedGateway();
        using var coordinator = new PluginProbeCoordinator(gateway);
        _ = coordinator.Start("pkg", "1.0.0", Document());
        coordinator.Invalidate("pkg");
        Assert.Null(coordinator.TryGet("pkg", "1.0.0"));
    }

    private static string PluginSduiProbeCoordinatorKey(PluginSduiDocument document)
    {
        return PluginProbeCoordinator.DocumentKey(document);
    }

    private static TaskCompletionSource<PluginProbeSnapshot> NextCompletion(PluginProbeCoordinator coordinator)
    {
        var source = new TaskCompletionSource<PluginProbeSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += snapshot =>
        {
            if (snapshot.State != PluginProbeState.Running) source.TrySetResult(snapshot);
        };
        return source;
    }

    private static PluginSduiDocument Document(string tabId = "main", int sourceCount = 2)
    {
        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = "pkg",
            PluginVersion = "1.0.0",
            Sources = Enumerable.Range(0, sourceCount)
                                .Select
                                     (index => new SduiDataSource
                                      {
                                          Id = string.Concat
                                              ("s", index.ToString(CultureInfo.InvariantCulture)),
                                          Kind = SduiDataSourceKinds.Rpc,
                                          Endpoint = string.Concat
                                              (
                                               "ns/m", index.ToString(CultureInfo.InvariantCulture)
                                              ),
                                          AutoLoad = true
                                      }
                                     )
                                .ToArray(),
            Tabs = [new SduiTabSpec { Id = tabId, Label = "T", Blocks = [] }]
        };
    }

    private sealed class GatedGateway : DefaultDshGateway
    {
        private readonly TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public bool FailProtocol { get; init; }

        public int Calls => Volatile.Read(ref _calls);

        public void Release()
        {
            _gate.TrySetResult();
        }

        public override async Task<Outcome<JsonElement>> InvokePluginRpcAsync
        (
            string endpoint,
            JsonElement args,
            CancellationToken ct = default
        )
        {
            Interlocked.Increment(ref _calls);
            await _gate.Task.WaitAsync(ct).ConfigureAwait(false);
            return FailProtocol
                       ? Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid")
                       : Outcome<JsonElement>.Ok(ParseElement("""{"ok":true}"""));
        }

        private static JsonElement ParseElement(string json)
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
    }
}
