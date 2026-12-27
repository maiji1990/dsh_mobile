#region

using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Exec;
using DshMobile.Runtime.Automation.Relay.Interlock;
using DshMobile.Runtime.Automation.Relay.Logging;
using DshMobile.Runtime.Automation.Relay.Storage;
using DshMobile.Runtime.Automation.Relay.Transport;
using Microsoft.Extensions.Time.Testing;
using System.Text.Json;
using System.Text.Json.Nodes;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     切片 S1：停放审批的连续等待与“8 秒硬超时 vs 54 秒倒计时”回归。
///     协调器测试使用 <see cref="FakeTimeProvider" /> 推进时钟，停放呈现者用任务完成源应答，
///     因此 9 秒 / 25 秒 / 55 秒的场景都在毫秒级完成，不依赖真实 <c>Task.Delay(8000)</c>。
/// </summary>
public sealed class RelayApprovalParkingTests : IDisposable
{
    private const string Self = "org.example.dshmobile";
    private readonly Harness _h = new();

    [Fact]
    public async Task WebPrimary_RechecksEveryOperationAndProtectsParkedApproval()
    {
        var rows = Repo.Vectors("webui-relay.json").GetProperty("rows");
        Assert.Equal(6, rows.GetArrayLength());
        foreach (var row in rows.EnumerateArray())
        {
            using var h = new Harness { SingleApproval = true };
            h.Store.SetPolicyMode(Enum.Parse<RelayPolicyMode>(row[0].GetString()!));
            if (row[1].GetBoolean()) h.Store.GrantForSession("ui.click", h.Now + 60000);
            var request = new RelayRequest("web", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30000);
            var parked = Assert.IsType<HandlerResult.Parked>(
                await h.Coordinator.Handler(request, 30000, TestContext.Current.CancellationToken));
            await h.Presenter.ParkedStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.False(h.Presenter.FirstPrompt!.AllowsSessionGrant);
            Assert.False(h.Presenter.ParkedPrompt!.AllowsSessionGrant);
            Assert.Equal(1, Volatile.Read(ref h.Leases));
            h.Presenter.Answer(Enum.Parse<InterlockChoice>(row[2].GetString()!));
            await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await h.Drained.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(0, Volatile.Read(ref h.Leases));
            var response = await parked.Park.Resume(CancellationToken.None);
            Assert.Equal(row[3].GetBoolean(), response.Ok);
            if (!row[1].GetBoolean()) Assert.False(h.Store.SessionGranted("ui.click", h.Now));
        }
    }

    public void Dispose()
    {
        _h.Dispose();
    }

    [Fact]
    public void ApprovalWindow_ReservesReplyMarginAndDispatchTime_AndCapsAtSixtySeconds()
    {
        Assert.Equal(26_500, RelayCoordinator.MaxApprovalWindowForBudget(30_000, 0));
        Assert.Equal(56_500, RelayCoordinator.MaxApprovalWindowForBudget(60_000, 0));
        Assert.Equal(60_000, RelayCoordinator.MaxApprovalWindowForBudget(90_000, 0));
        Assert.Equal(6_000, RelayCoordinator.MaxApprovalWindowForBudget(10_000, 500));
        Assert.Equal(0, RelayCoordinator.MaxApprovalWindowForBudget(3_500, 0));
    }

    [Fact]
    public void CanPark_IsTrueForEveryDefaultTtl_AndFalseWhenTheWindowDisappears()
    {
        var coordinator = _h.NewBareCoordinator(new FakeParkBridge());
        var start = _h.Now;
        Assert.True(coordinator.CanPark(30_000, start));
        Assert.True(coordinator.CanPark(60_000, start));
        Assert.True(coordinator.CanPark(90_000, start));
        Assert.False(coordinator.CanPark(3_500, start));

        var noCapacity = new FakeParkBridge { HasCapacity = false };
        Assert.False(_h.NewBareCoordinator(noCapacity).CanPark(30_000, start));
        var noScope = _h.NewBareCoordinator(new FakeParkBridge(), parkScope: () => null);
        Assert.False(noScope.CanPark(30_000, start));
    }

    [Theory]
    [InlineData(30_000, 9_000)]
    [InlineData(30_000, 25_000)]
    [InlineData(60_000, 25_000)]
    [InlineData(90_000, 55_000)]
    public async Task ParkedAnswer_AfterEightSeconds_StillSucceeds(long ttlMs, long answerAtMs)
    {
        var request = new RelayRequest
            ("parked", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), ttlMs);
        var handle = _h.Coordinator.Handler(request, ttlMs, CancellationToken.None);
        var parked = Assert.IsType<HandlerResult.Parked>
            (await handle.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await _h.Presenter.ParkedStarted.Task.WaitAsync
            (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // 卡片与停放截止时刻完全一致，且旧公式下这里会因负数窗口直接拒绝停放。
        Assert.NotNull(_h.Presenter.FirstPrompt);
        Assert.NotNull(_h.Presenter.ParkedPrompt);
        Assert.Equal(parked.Park.ApprovalDeadlineAtMs, _h.Presenter.FirstPrompt.DeadlineAtMs);
        Assert.Equal(parked.Park.ApprovalDeadlineAtMs, _h.Presenter.ParkedPrompt.DeadlineAtMs);
        Assert.Equal(RelayCapabilityGroup.UiInteract, _h.Presenter.ParkedPrompt.Group);
        Assert.True(_h.Presenter.ParkedPrompt.VolatileTarget);

        _h.Time.Advance(TimeSpan.FromMilliseconds(answerAtMs));
        _h.Presenter.Answer(InterlockChoice.AllowOnce);
        await _h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var response = await parked.Park.Resume(CancellationToken.None);
        Assert.True(response.Ok);
        Assert.Null(response.Error);
        Assert.Contains("result=success", _h.LogText());
    }

    [Fact]
    public async Task ParkedAnswer_AtTheLastFiveSeconds_OfAVolatileUiClick_IsNotDropped()
    {
        // 30 秒 TTL 的审批窗口约为 26.5 秒：25 秒恰好落在最后 5 秒内（旧实现会先释放 Awaiting 再丢弃点击）。
        var request = new RelayRequest
            ("last-five", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
        var handle = _h.Coordinator.Handler(request, 30_000, CancellationToken.None);
        var parked = Assert.IsType<HandlerResult.Parked>
            (await handle.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await _h.Presenter.ParkedStarted.Task.WaitAsync
            (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(_h.Presenter.ParkedPrompt!.VolatileTarget);

        _h.Time.Advance(TimeSpan.FromMilliseconds(25_000));
        Assert.True(parked.Park.ApprovalDeadlineAtMs - _h.Now <= 5_000);
        _h.Presenter.Answer(InterlockChoice.AllowOnce);
        await _h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var response = await parked.Park.Resume(CancellationToken.None);
        Assert.True(response.Ok);
    }

    [Fact]
    public async Task ParkedApproval_AtTheDeadline_FailsClosedWithApprovalTimeout()
    {
        var request = new RelayRequest
            ("timeout", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
        var handle = _h.Coordinator.Handler(request, 30_000, CancellationToken.None);
        var parked = Assert.IsType<HandlerResult.Parked>
            (await handle.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        await _h.Presenter.ParkedStarted.Task.WaitAsync
            (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // 越过卡片截止时刻（不回答）：停放等待返回 EXPIRED，绝不伪造成功。
        _h.Time.Advance(TimeSpan.FromMilliseconds(parked.Park.ApprovalDeadlineAtMs - _h.Now + 100));
        await _h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        var response = await parked.Park.Resume(CancellationToken.None);
        Assert.False(response.Ok);
        Assert.Equal(RelayError.GateApprovalTimeout, response.Error);
        Assert.Equal("E_GATE_APPROVAL_TIMEOUT", response.Error!.Code);
        Assert.Contains("result=timeout", _h.LogText());
    }

    [Fact]
    public async Task NotParked_AwaitingConsent_IsRecordedAsAwaiting_NotDenied()
    {
        var request = new RelayRequest
            ("short", 0, "pkg.query", JsonElement.Parse("{}"), 3_000);
        var result = await _h.Coordinator.Handler(request, 3_000, CancellationToken.None);
        var done = Assert.IsType<HandlerResult.Done>(result);
        Assert.False(done.Response.Ok);
        Assert.Equal(RelayError.GateAwaitingConsent, done.Response.Error);
        Assert.Contains("result=awaiting", _h.LogText());
    }

    [Fact]
    public async Task InterlockQueue_ParkedWait_KeepsAwaitingTrue_SoTheLastSecondClickAnswers()
    {
        long clock = 0;
        var queue = new InterlockQueue
            (
             () => true, now: () => clock, inlineWaitMs: 0, idSeed: 0
            );
        var prompt = new ApprovalPrompt
            ("ui.click", "a", true, "节点 7", RiskLevel.Low, 1, null, true, 30_000, RelayCapabilityGroup.UiInteract);
        clock = 25_000;

        var waiting = queue.PresentParkedAsync(prompt, 5_000, CancellationToken.None);
        await WaitUntil(() => queue.Snapshot().Displayed is not null);
        var id = queue.Snapshot().Displayed!.Id;
        Assert.True(queue.Snapshot().Displayed!.Awaiting);

        Assert.True(queue.ResolveCurrent(InterlockChoice.AllowOnce, id));
        var choice = await waiting.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(InterlockChoice.AllowOnce, choice);
    }

    [Fact]
    public async Task InterlockQueue_AnswerInTheInlineToParkedGap_IsDeliveredToTheParkedWait()
    {
        long clock = 0;
        var queue = new InterlockQueue
            (() => true, now: () => clock, inlineWaitMs: 0, idSeed: 0);
        var prompt = new ApprovalPrompt
            ("pkg.query", "a", false, "pkg.query", RiskLevel.Low, 1, null, true, 30_000);
        Assert.Equal
            (InterlockChoice.Awaiting, await queue.PresentForParkAsync(prompt, TestContext.Current.CancellationToken));
        var id = queue.Snapshot().Displayed!.Id;
        // inline 等待已经结束，但停放续体还没接管：交接态必须保持 Awaiting，答案不能落进空窗。
        Assert.True(queue.Snapshot().Displayed!.Awaiting);

        clock = 9_000;
        Assert.True(queue.ResolveCurrent(InterlockChoice.AllowOnce, id));

        var choice = await queue.PresentParkedAsync(prompt, 18_000, TestContext.Current.CancellationToken);
        Assert.Equal(InterlockChoice.AllowOnce, choice);
        Assert.Null(queue.Snapshot().Displayed);
    }

    [Fact]
    public async Task InterlockQueue_ParkedWait_AtDeadline_WithdrawsTheCardAndReturnsExpired()
    {
        var revoked = new List<int>();
        var queue = new InterlockQueue
            (
             () => true, onRevokePresenters: r => revoked.Add(r.Id), now: () => 0, inlineWaitMs: 0, idSeed: 0
            );
        var prompt = new ApprovalPrompt
            ("ui.click", "a", true, null, RiskLevel.Low, 1, null, true, 100, RelayCapabilityGroup.UiInteract);

        var choice = await queue.PresentParkedAsync(prompt, 80, CancellationToken.None)
                              .WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(InterlockChoice.Expired, choice);
        Assert.Single(revoked);
        Assert.Null(queue.Snapshot().Displayed);
    }

    [Fact]
    public async Task SingleApproval_DenialExpiryAndNoSurface_NeverExecuteDeviceWrite()
    {
        using (var h = new Harness { SingleApproval = true })
        {
            var request = new RelayRequest("deny", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
            var parked = Assert.IsType<HandlerResult.Parked>
                (await h.Coordinator.Handler(request, 30_000, CancellationToken.None));
            await h.Presenter.ParkedStarted.Task.WaitAsync
                (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            h.Presenter.Answer(InterlockChoice.Deny);
            await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var response = await parked.Park.Resume(CancellationToken.None);
            Assert.False(response.Ok);
            Assert.Equal(RelayError.GateHostDenied, response.Error);
            Assert.Equal("E_GATE_HOST_DENIED", response.Error!.Code);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }

        using (var h = new Harness { SingleApproval = true })
        {
            var request = new RelayRequest("expired", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
            var parked = Assert.IsType<HandlerResult.Parked>
                (await h.Coordinator.Handler(request, 30_000, CancellationToken.None));
            await h.Presenter.ParkedStarted.Task.WaitAsync
                (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            h.Time.Advance(TimeSpan.FromMilliseconds(parked.Park.ApprovalDeadlineAtMs - h.Now + 100));
            await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var response = await parked.Park.Resume(CancellationToken.None);
            Assert.False(response.Ok);
            Assert.Equal(RelayError.GateApprovalTimeout, response.Error);
            Assert.Equal("E_GATE_APPROVAL_TIMEOUT", response.Error!.Code);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }

        using (var h = new Harness { SingleApproval = true })
        {
            var request = new RelayRequest("no-surface", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
            var parked = Assert.IsType<HandlerResult.Parked>
                (await h.Coordinator.Handler(request, 30_000, CancellationToken.None));
            await h.Presenter.ParkedStarted.Task.WaitAsync
                (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            h.Presenter.Answer(InterlockChoice.UnableToShow);
            await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var response = await parked.Park.Resume(CancellationToken.None);
            Assert.False(response.Ok);
            Assert.Equal(RelayError.GateNoForeground, response.Error);
            Assert.Equal("E_GATE_NO_FOREGROUND", response.Error!.Code);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }
    }

    [Fact]
    public async Task SingleApproval_InTimedSession_NeverAutoApprovesOrGrantsSession()
    {
        using var h = new Harness { SingleApproval = true };
        h.Store.SetPolicyMode(RelayPolicyMode.TimedSession);
        Assert.Equal(RelayPolicyMode.TimedSession, h.Store.PolicyMode);

        var firstRequest = new RelayRequest("timed-1", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
        var firstParked = Assert.IsType<HandlerResult.Parked>
            (await h.Coordinator.Handler(firstRequest, 30_000, CancellationToken.None));
        await h.Presenter.ParkedStarted.Task.WaitAsync
            (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(h.Presenter.FirstPrompt);
        Assert.False(h.Presenter.FirstPrompt!.AllowsSessionGrant);
        h.Presenter.Answer(InterlockChoice.AllowSession);
        await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var firstResponse = await firstParked.Park.Resume(CancellationToken.None);
        Assert.True(firstResponse.Ok);
        Assert.Equal(1, h.Backend.ExecutedCalls);
        Assert.False(h.Store.SessionGranted("ui.click", h.Now));
        await h.Drained.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        h.Presenter.ResetRound();
        h.Bridge.ResetRound();

        var secondRequest = new RelayRequest("timed-2", 1, "ui.click", JsonElement.Parse("""{"nodeId":9}"""), 30_000);
        var secondParked = Assert.IsType<HandlerResult.Parked>
            (await h.Coordinator.Handler(secondRequest, 30_000, CancellationToken.None));
        await WaitUntil(() => h.Presenter.ParkedCount >= 2);
        h.Presenter.Answer(InterlockChoice.AllowSession);
        await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        var secondResponse = await secondParked.Park.Resume(CancellationToken.None);
        Assert.True(secondResponse.Ok);
        Assert.Equal(2, h.Backend.ExecutedCalls);
        Assert.Equal(2, h.Presenter.ParkedPrompts.Count);
        Assert.All(h.Presenter.ParkedPrompts, prompt => Assert.False(prompt.AllowsSessionGrant));
        Assert.False(h.Store.SessionGranted("ui.click", h.Now));
        Assert.Equal(RelayPolicyMode.TimedSession, h.Store.PolicyMode);
    }

    [Theory]
    [InlineData("race")]
    [InlineData("page")]
    [InlineData("notification")]
    [InlineData("overlay")]
    public async Task SingleApproval_ConcurrentPageOverlayNotification_SettlesExactlyOnce(string first)
    {
        using var h = new Harness(useInterlockQueue: true) { SingleApproval = true };
        var queue = h.Queue!;
        var request = new RelayRequest("race", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
        var parked = Assert.IsType<HandlerResult.Parked>
            (await h.Coordinator.Handler(request, 30_000, CancellationToken.None));

        InterlockQueue.Request? displayed = null;
        await WaitUntil(() => (displayed = queue.Snapshot().Displayed) is { Awaiting: true, ParkHandoffWaiting: false });
        var id = displayed!.Id;
        var prompt = displayed.Prompt;
        var parkedChoice = h.Overlay!.OnParkedChoice!;
        Assert.NotNull(parkedChoice);

        // 所有入口使用同一张卡片。保留自由竞争，同时固定各入口先到的顺序，覆盖拒绝先于允许。
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = TestContext.Current.CancellationToken;
        var timeout = TimeSpan.FromSeconds(5);
        async Task Answer(string source, Action resolve)
        {
            await start.Task.WaitAsync(timeout, cancellation);
            if (first != "race" && first != source)
                await firstDone.Task.WaitAsync(timeout, cancellation);
            resolve();
            if (source == first) firstDone.SetResult();
        }

        var pageSettled = false;
        var notificationSettled = false;
        var pageTask = Answer("page", () => pageSettled = queue.ResolveCurrent(InterlockChoice.AllowOnce, id));
        var notificationTask = Answer("notification",
            () => notificationSettled = queue.ResolveCurrent(InterlockChoice.AllowOnce, id));
        var overlayTask = Answer("overlay", () => parkedChoice(prompt, InterlockChoice.Deny));
        start.SetResult();
        await Task.WhenAll(pageTask, notificationTask, overlayTask).WaitAsync(timeout, cancellation);

        await h.Bridge.Resumed.Task.WaitAsync(timeout, cancellation);
        await h.Drained.Task.WaitAsync(timeout, cancellation);
        var response = await parked.Park.Resume(CancellationToken.None);

        Assert.False(pageSettled && notificationSettled);
        if (first != "race")
        {
            Assert.Equal(first == "page", pageSettled);
            Assert.Equal(first == "notification", notificationSettled);
        }
        if (pageSettled || notificationSettled)
        {
            Assert.True(response.Ok);
            Assert.Null(response.Error);
            Assert.Equal(1, h.Backend.ExecutedCalls);
        }
        else
        {
            Assert.False(response.Ok);
            Assert.Equal(RelayError.GateHostDenied, response.Error);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }
        Assert.Null(queue.Snapshot().Displayed);
        Assert.Single
            (h.LogText().Split('\n').Where(l => l.Contains("approval decided", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SingleApproval_SystemAccessibilityMissingAndBackendUnavailable_NeverWritesDevice()
    {
        using (var h = new Harness
               {
                   SingleApproval = true,
                   SystemProbe = new ProbeResult(SystemGrantState.ManualOnly, ["accessibility"])
               })
        {
            var request = new RelayRequest("sys-missing", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
            var result = await h.Coordinator.Handler(request, 30_000, CancellationToken.None);
            var done = Assert.IsType<HandlerResult.Done>(result);
            Assert.False(done.Response.Ok);
            Assert.Equal(RelayError.GateSystemMissing, done.Response.Error);
            Assert.Equal("E_GATE_SYSTEM_MISSING", done.Response.Error!.Code);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }

        using (var h = new Harness { SingleApproval = true })
        {
            h.Backend.IsAvailable = false;
            var request = new RelayRequest("backend-down", 0, "ui.click", JsonElement.Parse("""{"nodeId":7}"""), 30_000);
            var parked = Assert.IsType<HandlerResult.Parked>
                (await h.Coordinator.Handler(request, 30_000, CancellationToken.None));
            await h.Presenter.ParkedStarted.Task.WaitAsync
                (TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            h.Presenter.Answer(InterlockChoice.AllowOnce);
            await h.Bridge.Resumed.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            var response = await parked.Park.Resume(CancellationToken.None);
            Assert.False(response.Ok);
            Assert.Equal(RelayError.BackendUnavailable, response.Error);
            Assert.Equal("E_BACKEND_UNAVAILABLE", response.Error!.Code);
            Assert.Equal(0, h.Backend.ExecutedCalls);
        }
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

    /// <summary>协调器测试装配：假时钟、假呈现者、内存停放桥、始终成功的后端。</summary>
    private sealed class Harness : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "relay-park-" + Guid.NewGuid().ToString("N"));
        private readonly RelayPaths _paths;
        private readonly RunLog _log;

        public bool SingleApproval { get; init; }
        public ProbeResult SystemProbe { get; init; } = ProbeResult.GrantedResult;
        public RelayTierStore Store { get; }
        public int Leases;
        public TaskCompletionSource Drained { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private sealed class Lease(Harness owner) : IDisposable
        {
            public void Dispose()
            {
                if (Interlocked.Decrement(ref owner.Leases) == 0) owner.Drained.TrySetResult();
            }
        }

        public Harness(bool useInterlockQueue = false)
        {
            Directory.CreateDirectory(_root);
            _paths = new RelayPaths(_root, RelayPathPolicy.DshMobile);
            _log = new RunLog(_paths.LogsDir);
            Time = new FakeTimeProvider();
            Func<long> mono = () => Now;
            var ledger = new QuotaLedger(_paths.QuotaFile);
            _ = new StorageReaper(_paths, ledger, _log, mono, () => 0, _ => long.MaxValue);
            var audit = new AuditLog(_paths.AuditDir, "salt", now: () => 1_700_000_000_000, mono: mono);
            var tiers = Store = new RelayTierStore(_ => null, mono);
            var gate = new RelayGate(tiers, mono);
            var admission = new RelayAdmission
                (RelayProtocol.Capabilities, Self, new RelayRateLimiter(mono, RelayRateLimiter.EntryLimit));
            var policy = new SurfacePolicy(() => SurfacePreference.Foreground, () => false, null, 37);
            var stage = new RelayExecutionStage
                (policy, _ => true, new RelayRateLimiter(mono, RelayRateLimiter.ExecutionLimit), Self);
            Backend = new AlwaysOkBackend();
            var dispatcher = new BackendDispatcher
                (
                 new Dictionary<RelayBackendId, IRelayBackend>
                 {
                     [RelayBackendId.Direct] = Backend, [RelayBackendId.A11y] = Backend,
                     [RelayBackendId.Shizuku] = Backend
                 }, _log, mono
                );
            Presenter = new FakePresenter(Time);
            IInterlockPresenter presenter = Presenter;
            if (useInterlockQueue)
            {
                Overlay = new TestOverlay();
                Queue = new InterlockQueue
                    (
                     () => true,
                     overlay: Overlay,
                     canNotify: () => true,
                     now: mono,
                     inlineWaitMs: 0,
                     idSeed: 0
                    );
                presenter = Queue;
            }

            Bridge = new FakeParkBridge();
            Coordinator = new RelayCoordinator
                (
                 new RelayCoordinatorParts
                     (
                      Self, admission, stage, gate, presenter, dispatcher,
                      (_, _) => SystemProbe, _paths, _log, audit, _ => "N chars"
                     )
                     {
                         ParkBridge = Bridge,
                         RequireSingleApproval = () => SingleApproval,
                         AcquireApprovalLease = () =>
                         {
                             Interlocked.Increment(ref Leases);
                             return new Lease(this);
                         },
                         ParkScope = () => CancellationToken.None,
                         Time = Time
                     }
                );
        }

        public FakeTimeProvider Time { get; }

        public FakePresenter Presenter { get; }

        public AlwaysOkBackend Backend { get; }

        public InterlockQueue? Queue { get; }

        public TestOverlay? Overlay { get; }

        public FakeParkBridge Bridge { get; }

        public RelayCoordinator Coordinator { get; }

        public long Now => Time.GetTimestamp() * 1000L / Time.TimestampFrequency;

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

        public string LogText()
        {
            return File.ReadAllText(Path.Combine(_paths.LogsDir, "relay.log"));
        }

        public RelayCoordinator NewBareCoordinator(FakeParkBridge bridge, Func<CancellationToken?>? parkScope = null)
        {
            return new RelayCoordinator
                (
                 new RelayCoordinatorParts
                     ("self", null!, null!, null!, null!, null!, null!, null!, null!, null!, _ => "x")
                     {
                         ParkBridge = bridge,
                         ParkScope = parkScope ?? (() => CancellationToken.None),
                         Time = this.Time
                     }
                );
        }
    }

    private sealed class FakePresenter(FakeTimeProvider time) : IInterlockPresenter
    {
        private TaskCompletionSource<InterlockChoice> _answer =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource _parkedStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ApprovalPrompt? FirstPrompt { get; private set; }

        public ApprovalPrompt? ParkedPrompt { get; private set; }

        public List<ApprovalPrompt> ParkedPrompts { get; } = [];

        public int ParkedCount => Volatile.Read(ref _parkedCount);

        private int _parkedCount;

        public TaskCompletionSource ParkedStarted => _parkedStarted;

        public void ResetRound()
        {
            _answer = new TaskCompletionSource<InterlockChoice>(TaskCreationOptions.RunContinuationsAsynchronously);
            _parkedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            FirstPrompt ??= prompt;
            return Task.FromResult(InterlockChoice.Awaiting);
        }

        public async Task<InterlockChoice> PresentParkedAsync
            (ApprovalPrompt prompt, long waitBudgetMs, CancellationToken cancellationToken)
        {
            ParkedPrompt ??= prompt;
            lock (ParkedPrompts)
            {
                ParkedPrompts.Add(prompt);
            }

            Interlocked.Increment(ref _parkedCount);
            // 先登记定时器再通知测试推进时钟，避免测试在定时器创建前把时间推到截止后。
            var answer = _answer;
            var timer = Task.Delay(TimeSpan.FromMilliseconds(waitBudgetMs), time, cancellationToken);
            ParkedStarted.TrySetResult();
            var completed = await Task.WhenAny(answer.Task, timer);
            return completed == answer.Task ? await answer.Task : InterlockChoice.Expired;
        }

        public void Answer(InterlockChoice choice)
        {
            _answer.TrySetResult(choice);
        }
    }

    private sealed class FakeParkBridge : IParkedRequestBridge
    {
        public TaskCompletionSource Resumed { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ResetRound()
        {
            Resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public bool HasCapacity { get; set; } = true;

        public bool HasParkCapacity()
        {
            return HasCapacity;
        }

        public bool Register(ParkedRequest park)
        {
            return true;
        }

        public void ResumeParked(string requestId)
        {
            Resumed.TrySetResult();
        }
    }

    private sealed class AlwaysOkBackend : IRelayBackend
    {
        private int _executedCalls;

        public int ExecutedCalls => Volatile.Read(ref _executedCalls);

        public bool IsAvailable { get; set; } = true;

        public Task<BackendResult> ExecuteAsync(BackendCall backendCall, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _executedCalls);
            return Task.FromResult<BackendResult>(new BackendResult.Ok(new JsonObject { ["dispatched"] = true }));
        }

        public bool Supports(string capability, SurfaceKind surface)
        {
            return true;
        }

        public bool Available()
        {
            return IsAvailable;
        }
    }

    private sealed class TestOverlay : IOverlayApprovalChannel
    {
        public Action<ApprovalPrompt, InterlockChoice>? OnParkedChoice { get; set; }

        public Action? OnHidden { get; set; }

        public bool CanShow()
        {
            return false;
        }

        public Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
        {
            return Task.FromResult(InterlockChoice.UnableToShow);
        }

        public bool IsPresented()
        {
            return false;
        }

        public void Withdraw()
        {
        }
    }
}
