#region

using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.A11y;
using DshMobile.Runtime.Automation.Relay.Exec.Direct;
using DshMobile.Runtime.Automation.Relay.Exec.Shizuku;
using DshMobile.Runtime.Automation.Relay.Interlock;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.Runtime.Tests;

public sealed class RelayRuntimePhaseTests
{
    [Fact]
    public void StoppedThroughStartingToRunning()
    {
        var machine = new RelayRuntimeStateMachine();
        Assert.True(machine.BeginStart());
        Assert.Equal(RelayRuntimePhase.Starting, machine.Phase);
        machine.CommitRunning();
        Assert.Equal(RelayRuntimePhase.Running, machine.Phase);
        Assert.Null(machine.DegradedReason);
    }

    [Fact]
    public void FailureWhileStartingDegradesWithReason()
    {
        var machine = new RelayRuntimeStateMachine();
        Assert.True(machine.BeginStart());
        Assert.True(machine.Fail("mailbox IllegalStateException: x"));
        Assert.Equal(RelayRuntimePhase.Degraded, machine.Phase);
        Assert.Equal("mailbox IllegalStateException: x", machine.DegradedReason);
    }

    [Fact]
    public void DegradedAllowsRetry()
    {
        var machine = new RelayRuntimeStateMachine();
        machine.BeginStart();
        machine.Fail("ledger IOException: slow disk");
        Assert.True(machine.BeginStart());
        Assert.Equal(RelayRuntimePhase.Starting, machine.Phase);
        machine.CommitRunning();
        Assert.Equal(RelayRuntimePhase.Running, machine.Phase);
        Assert.Null(machine.DegradedReason);
    }

    [Fact]
    public void RepeatedStartWhileRunningIsRefused()
    {
        var machine = new RelayRuntimeStateMachine();
        machine.BeginStart();
        machine.CommitRunning();
        Assert.False(machine.BeginStart());
        Assert.Equal(RelayRuntimePhase.Running, machine.Phase);
    }

    [Fact]
    public void StopWhileStoppedIsRefused()
    {
        var machine = new RelayRuntimeStateMachine();
        Assert.False(machine.BeginStop());
        Assert.Equal(RelayRuntimePhase.Stopped, machine.Phase);
    }

    [Fact]
    public void StartingAndRunningBothStop()
    {
        var starting = new RelayRuntimeStateMachine();
        Assert.True(starting.BeginStart());
        Assert.True(starting.BeginStop());
        Assert.Equal(RelayRuntimePhase.Stopped, starting.Phase);
        var running = new RelayRuntimeStateMachine();
        running.BeginStart();
        running.CommitRunning();
        Assert.True(running.BeginStop());
        Assert.Equal(RelayRuntimePhase.Stopped, running.Phase);
    }

    [Fact]
    public void FailOutsideStartingIsRefused()
    {
        var machine = new RelayRuntimeStateMachine();
        Assert.False(machine.Fail("nowhere"));
        machine.BeginStart();
        machine.CommitRunning();
        Assert.False(machine.Fail("too late"));
        Assert.Equal(RelayRuntimePhase.Running, machine.Phase);
    }

    [Fact]
    public void LateCommitRunningIsNoOp()
    {
        var machine = new RelayRuntimeStateMachine();
        machine.BeginStart();
        Assert.True(machine.BeginStop());
        machine.CommitRunning();
        Assert.Equal(RelayRuntimePhase.Stopped, machine.Phase);
    }

    [Fact]
    public void TransitionsNotifyInOrder()
    {
        var seen = new List<RelayRuntimePhase>();
        var machine = new RelayRuntimeStateMachine(seen.Add);
        machine.BeginStart();
        machine.CommitRunning();
        machine.BeginStop();
        machine.BeginStart();
        machine.Fail("assets boom");
        Assert.Equal
            (
             [
                 RelayRuntimePhase.Starting, RelayRuntimePhase.Running, RelayRuntimePhase.Stopped,
                 RelayRuntimePhase.Starting, RelayRuntimePhase.Degraded
             ],
             seen
            );
    }

    [Fact]
    public async Task ConcurrentBeginStartOnlyOneWins()
    {
        var machine = new RelayRuntimeStateMachine();
        const int threads = 8;
        using var barrier = new Barrier(threads);
        var successes = 0;
        var tasks = Enumerable.Range(0, threads).Select
            (_ => Task.Factory.StartNew
                 (
                  () =>
                  {
                      barrier.SignalAndWait();
                      if (machine.BeginStart()) Interlocked.Increment(ref successes);
                  }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default
                 )
            );
        await Task.WhenAll(tasks);
        Assert.Equal(1, successes);
        Assert.Equal(RelayRuntimePhase.Starting, machine.Phase);
    }
}

public sealed class RelayHostTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "relay-host-" + Guid.NewGuid().ToString("N"));

    public RelayHostTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
    }

    private static RelaySystemFacts FactsOf(bool bound, bool listed)
    {
        return new RelaySystemFacts
            (
             35, bound, listed, false, false,
             false, new HashSet<string>(), false
            );
    }

    private (RelayHost Host, MemoryPrefs Prefs, List<string> Service) NewHost
        (Func<bool>? foreground = null, Func<RelaySystemFacts>? facts = null, IOverlayApprovalChannel? overlay = null)
    {
        var prefs = new MemoryPrefs();
        var service = new List<string>();
        var host = new RelayHost
            (
             new RelayHostPlatform
             {
                 FilesDir = _root,
                 SelfPackage = "org.example.dshmobile",
                 SdkInt = 35,
                 Prefs = prefs,
                 A11y = Stub.Of<IA11yPlatform>(),
                 Direct = Stub.Of<IDirectPlatform>(),
                 Audio = Stub.Of<IAudioRecorder>(),
                 Projection = Stub.Of<IProjectionPlatform>(),
                 Shizuku = Stub.Of<IShizukuPlatform>(),
                 DeviceFacts = facts ?? (() => FactsOf(false, false)),
                 UiInForeground = foreground ?? (() => false),
                 Overlay = overlay,
                 AppInForeground = () => false,
                 StartChannelService = () => service.Add("start"),
                 StopChannelService = () => service.Add("stop")
             }
            );
        return (host, prefs, service);
    }

    [Fact]
    public void StartRunsEveryStepThenStopTearsDown()
    {
        var (host, prefs, service) = NewHost();
        using (host)
        {
            var phases = new List<RelayRuntimePhase>();
            host.PhaseChanged += phases.Add;
            host.StartInline();
            Assert.Equal(RelayRuntimePhase.Running, host.Phase);
            Assert.True(host.IsChannelRunning);
            Assert.True(Directory.Exists(host.Paths.InboxDir));
            Assert.Equal(["start"], service);
            Assert.Matches("^[0-9a-f]{32}$", prefs.Strings["relay/digest_salt"]);

            host.StartInline(); // already running: refused, nothing re-runs
            Assert.Equal(["start"], service);

            host.Stop();
            Assert.Equal(RelayRuntimePhase.Stopped, host.Phase);
            Assert.False(host.IsChannelRunning);
            Assert.Equal(["start", "stop"], service);
            Assert.Equal([RelayRuntimePhase.Starting, RelayRuntimePhase.Running, RelayRuntimePhase.Stopped], phases);
            var log = File.ReadAllText(Path.Combine(host.Paths.LogsDir, "relay.log"));
            Assert.Contains("runtime starting", log, StringComparison.Ordinal);
            Assert.Contains("runtime running", log, StringComparison.Ordinal);
            Assert.Contains("runtime stopped", log, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void FailedStepDegradesUndoesInReverseAndAllowsRetry()
    {
        // The mailbox directories cannot be created: a file sits where the run dir must go.
        var (host, _, service) = NewHost();
        using (host)
        {
            var blocker = host.Paths.RunDir;
            if (Directory.Exists(blocker)) Directory.Delete(blocker, true);
            Directory.CreateDirectory(Path.GetDirectoryName(blocker)!);
            File.WriteAllText(blocker, "blocker");
            host.StartInline();
            Assert.Equal(RelayRuntimePhase.Degraded, host.Phase);
            Assert.StartsWith("mailbox ", host.DegradedReason, StringComparison.Ordinal);
            Assert.Empty(service); // the channel service step never ran
            host.Stop();           // DEGRADED: nothing to stop
            Assert.Equal(RelayRuntimePhase.Degraded, host.Phase);

            File.Delete(blocker);
            host.StartInline();
            Assert.Equal(RelayRuntimePhase.Running, host.Phase);
            Assert.Null(host.DegradedReason);
            host.Stop();
        }
    }

    [Fact]
    public async Task RequestsFlowThroughMailboxCoordinatorAndBack()
    {
        var (host, _, _) = NewHost();
        using (host)
        {
            host.StartInline();
            var staging = Path.Combine(_root, "drop");
            Directory.CreateDirectory(staging);

            void Drop(string id, string capability, string args)
            {
                var temp = Path.Combine(staging, id + ".json");
                File.WriteAllText
                    (
                     temp, $$"""{"v":1,"id":"{{id}}","capability":"{{capability}}","args":{{args}},"ttlMs":20000}""",
                     new UTF8Encoding(false)
                    );
                File.Move(temp, Path.Combine(host.Paths.InboxDir, id + ".json"));
            }

            // Unknown capability: refused at admission. ui.snapshot: allowed by default policy, but the accessibility
            // service is revoked (not listed), so the gate refuses it as a missing system grant before any prompt.
            Drop("h1", "no.such", "{}");
            Drop("h2", "ui.snapshot", "{}");
            var sw = Stopwatch.StartNew();
            string? r1 = null, r2 = null;
            while (sw.Elapsed < TimeSpan.FromSeconds(20) && (r1 is null || r2 is null))
            {
                await Task.Delay(50);
                r1 ??= TryRead(Path.Combine(host.Paths.OutboxDir, "h1.json"));
                r2 ??= TryRead(Path.Combine(host.Paths.OutboxDir, "h2.json"));
            }

            Assert.NotNull(r1);
            Assert.NotNull(r2);
            using var a = JsonDocument.Parse(r1);
            using var b = JsonDocument.Parse(r2);
            Assert.False(a.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("E_NOT_IMPLEMENTED", a.RootElement.GetProperty("error").GetProperty("code").GetString());
            Assert.False(b.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("E_GATE_SYSTEM_MISSING", b.RootElement.GetProperty("error").GetProperty("code").GetString());
            host.Stop();
        }
    }

    [Fact]
    public async Task ApprovalIsPresentedOnThePageAndADenialAnswersTheCall()
    {
        var (host, _, _) = NewHost(() => true);
        using (host)
        {
            var routed = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            host.ApprovalRoutingChanged += p =>
            {
                if (p.Request is { } r && p.Via == InterlockChannel.Page) routed.TrySetResult(r.Id);
            };
            host.StartInline();
            var staging = Path.Combine(_root, "drop");
            Directory.CreateDirectory(staging);
            var temp = Path.Combine(staging, "h3.json");
            File.WriteAllText
                (
                 temp, """{"v":1,"id":"h3","capability":"pkg.query","args":{},"ttlMs":30000}""", new UTF8Encoding(false)
                );
            File.Move(temp, Path.Combine(host.Paths.InboxDir, "h3.json"));

            var requestId = await routed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal("pkg.query", host.ApprovalRouting!.Request!.Prompt.Capability);
            Assert.False
                (host.ResolveApproval(InterlockChoice.Deny, requestId + 1)); // another card's answer is not taken
            Assert.True(host.ResolveApproval(InterlockChoice.Deny, requestId));

            var sw = Stopwatch.StartNew();
            string? r3 = null;
            while (sw.Elapsed < TimeSpan.FromSeconds(20) && r3 is null)
            {
                await Task.Delay(50);
                r3 = TryRead(Path.Combine(host.Paths.OutboxDir, "h3.json"));
            }

            Assert.NotNull(r3);
            using var doc = JsonDocument.Parse(r3);
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal("E_GATE_HOST_DENIED", doc.RootElement.GetProperty("error").GetProperty("code").GetString());
            host.Stop();
        }
    }

    [Fact]
    public async Task StartPublishesTheGuestFilesAndAChangeIsRepublished()
    {
        var (host, prefs, _) = NewHost();
        using (host)
        {
            host.StartInline();
            Assert.True(File.Exists(host.Paths.ClientScript));
            Assert.True(File.Exists(host.Paths.UsageFile));
            var published = File.ReadAllText(host.Paths.CapabilitiesFile);
            Assert.Equal(host.CapabilitiesJson(), published);
            Assert.Equal(published, host.PublishedCapabilitiesJson);
            Assert.Contains("\"entry\": \"\\/opt\\/pilot\\/bin\\/relay\"", published, StringComparison.Ordinal);
            Assert.Contains("\"assistantTier\": \"ASK\"", published, StringComparison.Ordinal);

            // A tier the legacy page wrote: the next check publishes the new listing.
            prefs.PutString(RelaySurfaces.PrefsFile, RelayTierStore.Key("pkg.query"), "DENIED");
            host.RefreshAssetsIfChanged();
            var after = File.ReadAllText(host.Paths.CapabilitiesFile);
            Assert.NotEqual(published, after);
            Assert.Equal(after, host.PublishedCapabilitiesJson);

            // The guest rewrote the manual: unchanged listing, but the set is no longer intact, so it is republished.
            File.WriteAllText(host.Paths.UsageFile, "guest wrote this");
            host.RefreshAssetsIfChanged();
            Assert.NotEqual("guest wrote this", File.ReadAllText(host.Paths.UsageFile));

            // Stopped: a late trigger publishes nothing.
            host.Stop();
            File.WriteAllText(host.Paths.UsageFile, "after stop");
            host.RefreshAssetsIfChanged();
            host.RefreshAssets();
            await Task.Delay(50);
            Assert.Equal("after stop", File.ReadAllText(host.Paths.UsageFile));
        }
    }

    private void Drop(RelayHost host, string id, string capability, string args = "{}")
    {
        var staging = Path.Combine(_root, "drop");
        Directory.CreateDirectory(staging);
        var temp = Path.Combine(staging, id + ".json");
        File.WriteAllText
            (
             temp, $$"""{"v":1,"id":"{{id}}","capability":"{{capability}}","args":{{args}},"ttlMs":30000}""",
             new UTF8Encoding(false)
            );
        File.Move(temp, Path.Combine(host.Paths.InboxDir, id + ".json"));
    }

    private static async Task<string> ReplyCode(RelayHost host, string id)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(20))
        {
            if (TryRead(Path.Combine(host.Paths.OutboxDir, id + ".json")) is { } reply)
            {
                using var doc = JsonDocument.Parse(reply);
                return doc.RootElement.GetProperty("ok").GetBoolean()
                           ? "ok"
                           : doc.RootElement.GetProperty("error").GetProperty("code").GetString()!;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("no reply for " + id);
    }

    private static async Task Until(Func<bool> condition)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), "condition not reached");
            await Task.Delay(20);
        }
    }

    [Fact]
    public void AnAccessibilityGapIsShownOnceUntilDismissedAndComesBackWhenTheBindingMoves()
    {
        var listed = false;
        var (host, _, _) = NewHost(facts: () => FactsOf(false, listed));
        using (host)
        {
            var seen = new List<RelayHost.AccessibilityNoticeInfo?>();
            host.AccessibilityNoticeChanged += seen.Add;

            // The listing probes every capability without the hook: no hint while the assistant has tried nothing.
            Assert.NotEmpty(host.CapabilityRows());
            Assert.Empty(seen);

            host.Probe("ui.snapshot", SurfaceKind.Foreground);
            Assert.Equal
                (
                 new RelayHost.AccessibilityNoticeInfo(AccessibilityGap.Revoked, "ui.snapshot"),
                 host.AccessibilityNotice
                );
            host.Probe("ui.tap", SurfaceKind.Foreground); // the same gap again: still the one hint
            Assert.Single(seen);

            host.DismissAccessibilityNotice();
            Assert.Null(host.AccessibilityNotice);
            host.Probe("ui.snapshot", SurfaceKind.Foreground); // dismissed: the same gap stays quiet
            Assert.Null(host.AccessibilityNotice);

            listed = true; // enabled in Settings but not bound: a different gap is not silenced
            host.Probe("ui.snapshot", SurfaceKind.Foreground);
            Assert.Equal(AccessibilityGap.NotBound, host.AccessibilityNotice?.Gap);
            host.DismissAccessibilityNotice();

            listed = false;
            host.OnAccessibilityBoundChanged(); // the binding moved: the earlier "seen" no longer holds
            host.Probe("ui.snapshot", SurfaceKind.Foreground);
            Assert.Equal(AccessibilityGap.Revoked, host.AccessibilityNotice?.Gap);
            Assert.Equal
                (
                 [AccessibilityGap.Revoked, null, AccessibilityGap.NotBound, null, AccessibilityGap.Revoked],
                 seen.Select(n => n?.Gap)
                );
        }
    }

    [Fact]
    public async Task AnApprovalTakesTheGapHintDownAndHoldsItBackUntilAnswered()
    {
        var (host, _, _) = NewHost(() => true);
        using (host)
        {
            host.StartInline();
            host.Probe("ui.snapshot", SurfaceKind.Foreground);
            Assert.NotNull(host.AccessibilityNotice);

            Drop(host, "g1", "pkg.query");
            await Until(() => host.ApprovalRouting?.Request is not null);
            Assert.Equal(InterlockChannel.Page, host.ApprovalRouting!.Via);
            Assert.Null(host.AccessibilityNotice);             // cleared, not silenced
            host.Probe("ui.snapshot", SurfaceKind.Foreground); // a second dialog would hide the question
            Assert.Null(host.AccessibilityNotice);

            Assert.True(host.ResolveApproval(InterlockChoice.Deny, host.ApprovalRouting.Request!.Id));
            Assert.Equal("E_GATE_HOST_DENIED", await ReplyCode(host, "g1"));
            await Until(() => host.ApprovalRouting?.Request is null);
            host.Probe("ui.snapshot", SurfaceKind.Foreground);
            Assert.Equal(AccessibilityGap.Revoked, host.AccessibilityNotice?.Gap);
            host.Stop();
        }
    }

    [Fact]
    public async Task OutsideThePageTheFloatingCardAsksAndItsAnswerSettlesTheCall()
    {
        var overlay = new FakeOverlay(InterlockChoice.Deny);
        var (host, _, _) = NewHost(() => false, overlay: overlay);
        using (host)
        {
            var vias = new List<InterlockChannel>();
            host.ApprovalRoutingChanged += p =>
            {
                if (p.Request is not null)
                    lock (vias)
                    {
                        vias.Add(p.Via);
                    }
            };
            host.StartInline();
            Drop(host, "o1", "pkg.query");
            Assert.Equal("E_GATE_HOST_DENIED", await ReplyCode(host, "o1"));
            Assert.Equal(["pkg.query"], overlay.Asked);
            lock (vias)
            {
                Assert.Equal([InterlockChannel.Overlay], vias.Distinct());
            }

            host.Stop();
        }
    }

    [Fact]
    public void StatusReportsTheTiersTheGapAndTheGuestEntry()
    {
        var (host, prefs, _) = NewHost(facts: () => FactsOf(false, true));
        using (host)
        {
            prefs.PutString(RelaySurfaces.PrefsFile, RelayTierStore.Key("pkg.query"), "DENIED");
            var s = host.Status();
            Assert.Equal(RelayRuntimePhase.Stopped, s.Phase);
            Assert.False(s.ChannelRunning);
            Assert.Equal(AccessibilityGap.NotBound, s.AccessibilityGap);
            Assert.DoesNotContain("pkg.query", s.Allowed);
            Assert.Contains("ui.snapshot", s.Allowed);
            Assert.Equal(host.Paths.GuestScript, s.GuestEntry);
        }
    }

    [Fact]
    public async Task APreferenceWrittenByThisAppIsPublishedWithoutWaitingForTheHeartbeat()
    {
        var (host, prefs, _) = NewHost();
        using (host)
        {
            host.StartInline();
            var before = host.PublishedCapabilitiesJson;
            Assert.NotNull(before);
            prefs.PutString(RelaySurfaces.PrefsFile, RelayTierStore.Key("pkg.query"), "DENIED");
            host.OnPreferencesChanged();
            await Until(() => host.PublishedCapabilitiesJson != before);
            Assert.Equal(host.PublishedCapabilitiesJson, File.ReadAllText(host.Paths.CapabilitiesFile));
            host.Stop();
        }
    }

    private static string? TryRead(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private sealed class MemoryPrefs : IRelayPrefs
    {
        public Dictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);

        public string? GetString(string file, string key)
        {
            return Strings.GetValueOrDefault(file + "/" + key);
        }

        public void PutString(string file, string key, string value)
        {
            Strings[file + "/" + key] = value;
        }

        public bool GetBoolean(string file, string key, bool defValue)
        {
            return defValue;
        }
    }

    /// <summary>An interface stub answering every member with its default (null / false / 0).</summary>
    public class Stub : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            var type = targetMethod?.ReturnType;
            return type is null || type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }

        public static T Of<T>() where T : class
        {
            return Create<T, Stub>();
        }
    }

    private sealed class FakeOverlay(InterlockChoice answer) : IOverlayApprovalChannel
    {
        public List<string> Asked { get; } = [];

        public bool CanShow()
        {
            return true;
        }

        public Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            lock (Asked)
            {
                Asked.Add(prompt.Capability);
            }

            return Task.FromResult(answer);
        }

        public bool IsPresented()
        {
            return false;
        }

        public void Withdraw()
        {
        }

        public Action<ApprovalPrompt, InterlockChoice>? OnParkedChoice { get; set; }

        public Action? OnHidden { get; set; }
    }
}
