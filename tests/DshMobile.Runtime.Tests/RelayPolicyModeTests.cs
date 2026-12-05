#region

using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     切片 S1：四档手机操控策略（Off / ReadOnly / SafeAsk / TimedSession）、能力组级会话授权，
///     以及 AskOnly / 系统同意界面的安全红线。全部使用手控单调时钟，不依赖真实等待。
/// </summary>
public sealed class RelayPolicyModeTests
{
    private const string Self = "org.example.dshmobile";

    private static GateCall Call(string capability, bool consentScreen = false, bool hostBringToFront = false)
    {
        return new GateCall
            (capability, "args", ProbeResult.GrantedResult, 30_000, consentScreen, hostBringToFront);
    }

    private static (RelayGate Gate, RelayTierStore Store, ManualClock Clock) NewGate
        (Dictionary<string, string?>? prefs = null)
    {
        var clock = new ManualClock();
        var store = new RelayTierStore
            (key => prefs is not null && prefs.TryGetValue(key, out var value) ? value : null, clock.Now);
        return (new RelayGate(store, clock.Now), store, clock);
    }

    [Fact]
    public void FourModes_Matrix_RespectsGroupsBringsToFrontAndDeniesEverythingOff()
    {
        var prefs = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [RelayTierStore.Key("sys.shell")] = "ALWAYS",
            [RelayTierStore.Key("app.install")] = "ALWAYS",
            [RelayTierStore.Key("ui.snapshot")] = "ASK",
            [RelayTierStore.Key("ui.click")] = "ASK",
            [RelayTierStore.Key("pkg.query")] = "ASK"
        };
        var (gate, store, _) = NewGate(prefs);
        var uiRead = Call("ui.snapshot");
        var uiInteract = Call("ui.click");
        var ungrouped = Call("pkg.query");
        var bringToFront = Call("app.launch", hostBringToFront: true);

        // ── Off：全部拒绝，包括把宿主切到前台 ──
        store.SetPolicyMode(RelayPolicyMode.Off);
        foreach (var call in new[] { uiRead, uiInteract, ungrouped, bringToFront })
        {
            var denied = Assert.IsType<GateResult>(gate.DecideWithoutPrompt(call));
            Assert.False(denied.Allowed);
            Assert.Equal(AccessTier.Denied, denied.Tier);
            Assert.Equal(RelayError.GateHostDenied, denied.Error);
            Assert.Equal("tier_denied", denied.DecisionLabel);
        }

        Assert.Equal(AccessTier.Denied, store.TierOf("ui.snapshot"));
        Assert.Equal(AccessTier.Denied, store.TierOf("app.launch"));

        // ── ReadOnly：仅界面观察组免弹窗；交互、未归组能力拒绝；切前台仍允许 ──
        store.SetPolicyMode(RelayPolicyMode.ReadOnly);
        var read = Assert.IsType<GateResult>(gate.DecideWithoutPrompt(uiRead));
        Assert.True(read.Allowed);
        Assert.Equal("auto_readonly", read.DecisionLabel);
        var interactDenied = Assert.IsType<GateResult>(gate.DecideWithoutPrompt(uiInteract));
        Assert.False(interactDenied.Allowed);
        Assert.Equal(AccessTier.Denied, interactDenied.Tier);
        var ungroupedDenied = Assert.IsType<GateResult>(gate.DecideWithoutPrompt(ungrouped));
        Assert.False(ungroupedDenied.Allowed);
        Assert.Equal(AccessTier.Denied, ungroupedDenied.Tier);
        Assert.False(Assert.IsType<GateResult>(gate.DecideWithoutPrompt(Call("sys.shell"))).Allowed);
        Assert.True(Assert.IsType<GateResult>(gate.DecideWithoutPrompt(bringToFront)).Allowed);
        Assert.Equal(AccessTier.Denied, store.TierOf("ui.click"));
        Assert.Equal(AccessTier.Denied, store.TierOf("pkg.query"));

        // 系统同意界面即使属于界面观察组也必须逐次审批。
        Assert.Null(gate.DecideWithoutPrompt(uiRead with { ConsentScreen = true }));

        // ── SafeAsk（默认）：沿用既有审批闸门 ──
        store.SetPolicyMode(RelayPolicyMode.SafeAsk);
        Assert.Null(gate.DecideWithoutPrompt(uiRead));
        Assert.Null(gate.DecideWithoutPrompt(uiInteract));
        Assert.Null(gate.DecideWithoutPrompt(ungrouped));
        Assert.True(Assert.IsType<GateResult>(gate.DecideWithoutPrompt(bringToFront)).Allowed);

        // ── TimedSession：仅界面读写组自动放行，未归组能力仍走安全审批 ──
        store.SetPolicyMode(RelayPolicyMode.TimedSession);
        Assert.Equal
            ("auto_timed_session", Assert.IsType<GateResult>(gate.DecideWithoutPrompt(uiRead)).DecisionLabel);
        Assert.Equal
            ("auto_timed_session", Assert.IsType<GateResult>(gate.DecideWithoutPrompt(uiInteract)).DecisionLabel);
        Assert.Null(gate.DecideWithoutPrompt(ungrouped));
        Assert.Null(gate.DecideWithoutPrompt(Call("screen.capture")));
        // AskOnly 即便配置为 ALWAYS 也只能逐次审批（sys.shell / app.install 均未归组）。
        Assert.Null(gate.DecideWithoutPrompt(Call("sys.shell")));
        Assert.Null(gate.DecideWithoutPrompt(Call("app.install")));
        // 纯判定路径不消耗限时托管步数。
        Assert.Equal(0, store.GetPolicyStatus().UsedSteps);
    }

    [Fact]
    public async Task SessionGrant_ForReadWriteGroups_IsGroupWide_AndUngroupedStaysPerWire()
    {
        var (gate, store, clock) = NewGate();
        var session = (GatePrompt p, CancellationToken _) => Task.FromResult(InterlockChoice.AllowSession);

        var read = await gate.AuthorizeAsync(Call("ui.snapshot"), session, CancellationToken.None);
        Assert.Equal("approved_session", read.DecisionLabel);
        Assert.True(store.SessionGranted("ui.node", clock.Ms));
        Assert.True(store.SessionGranted("ui.waitFor", clock.Ms));
        Assert.False(store.SessionGranted("ui.click", clock.Ms));
        Assert.True(store.GetPolicyStatus().HasActiveSessionGrants);

        var interact = await gate.AuthorizeAsync(Call("ui.click"), session, CancellationToken.None);
        Assert.Equal("approved_session", interact.DecisionLabel);
        Assert.True(store.SessionGranted("ui.tap", clock.Ms));
        Assert.True(store.SessionGranted("app.launch", clock.Ms));
        Assert.False(store.SessionGranted("pkg.query", clock.Ms));

        // 未归组能力只授予单 wire，不影响同类的其他未归组能力。
        var ungrouped = await gate.AuthorizeAsync(Call("pkg.query"), session, CancellationToken.None);
        Assert.Equal("approved_session", ungrouped.DecisionLabel);
        Assert.True(store.SessionGranted("pkg.query", clock.Ms));
        Assert.False(store.SessionGranted("notify.post", clock.Ms));
        Assert.False(store.SessionGranted("screen.capture", clock.Ms));
    }

    [Fact]
    public async Task AskOnlyAndConsentSurfaces_AlwaysPromptPerCall_WithoutGrantOrStepUse()
    {
        var prefs = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [RelayTierStore.Key("sys.shell")] = "ALWAYS",
            [RelayTierStore.Key("app.install")] = "ALWAYS",
            [RelayTierStore.Key("clip.read")] = "ALWAYS"
        };
        var (gate, store, clock) = NewGate(prefs);
        store.SetPolicyMode(RelayPolicyMode.TimedSession);

        foreach (var capability in new[] { "sys.shell", "app.install", "clip.read" })
        {
            GatePrompt? shown = null;
            var result = await gate.AuthorizeAsync
                             (
                              Call(capability), (p, _) =>
                              {
                                  shown = p;
                                  return Task.FromResult(InterlockChoice.AllowSession);
                              }, CancellationToken.None
                             );
            Assert.True(result.Allowed);
            Assert.Equal("approved_session", result.DecisionLabel);
            Assert.NotNull(shown);
            Assert.False(shown.AllowsSessionGrant);
            Assert.False(store.SessionGranted(capability, clock.Ms));
        }

        // 系统同意界面：即使属于界面交互组、处于限时托管，也必须逐次审批且不写组授权。
        GatePrompt? consent = null;
        var consentResult = await gate.AuthorizeAsync
                                (
                                 Call("ui.click", consentScreen: true), (p, _) =>
                                 {
                                     consent = p;
                                     return Task.FromResult(InterlockChoice.AllowSession);
                                 }, CancellationToken.None
                                );
        Assert.True(consentResult.Allowed);
        Assert.Equal("approved_session", consentResult.DecisionLabel);
        Assert.NotNull(consent);
        Assert.False(consent.AllowsSessionGrant);
        Assert.False(store.SessionGranted("ui.tap", clock.Ms));
        Assert.Equal(0, store.GetPolicyStatus().UsedSteps);

        // 只读模式下的同意界面同样逐次审批。
        store.SetPolicyMode(RelayPolicyMode.ReadOnly);
        GatePrompt? readonlyConsent = null;
        await gate.AuthorizeAsync
            (
             Call("ui.snapshot", consentScreen: true), (p, _) =>
             {
                 readonlyConsent = p;
                 return Task.FromResult(InterlockChoice.AllowSession);
             }, CancellationToken.None
            );
        Assert.NotNull(readonlyConsent);
        Assert.False(readonlyConsent.AllowsSessionGrant);
        Assert.False(store.SessionGranted("ui.node", clock.Ms));
    }

    [Fact]
    public async Task TimedSession_ExpiresAfterFifteenMinutes_AndFallsBackToSafeAsk()
    {
        var (gate, store, clock) = NewGate();
        var events = new List<RelayPolicyStatus>();
        store.PolicyChanged += events.Add;

        store.SetPolicyMode(RelayPolicyMode.TimedSession);
        var opened = store.GetPolicyStatus();
        Assert.Equal(RelayPolicyMode.TimedSession, opened.Mode);
        Assert.Equal(RelayGatePolicy.DefaultTimedSessionMaxSteps, opened.MaxSteps);
        Assert.Equal(RelayGatePolicy.DefaultTimedSessionMaxSteps, opened.RemainingSteps);
        Assert.Equal(clock.Ms + (long)RelayGatePolicy.DefaultTimedSessionDuration.TotalMilliseconds, opened.ExpiresAtMs);

        for (var i = 0; i < 3; i++)
            Assert.True
                ((await gate.AuthorizeAsync
                     (Call("ui.click"), (_, _) => throw new InvalidOperationException("must not prompt"),
                      CancellationToken.None)).Allowed);
        Assert.Equal(3, store.GetPolicyStatus().UsedSteps);

        // 15 分钟到点：自动回落安全审批、清空步数与会话授权，并触发事件。
        clock.Advance((long)RelayGatePolicy.DefaultTimedSessionDuration.TotalMilliseconds);
        var expired = store.GetPolicyStatus();
        Assert.Equal(RelayPolicyMode.SafeAsk, expired.Mode);
        Assert.Null(expired.ExpiresAtMs);
        Assert.Equal(0, expired.UsedSteps);
        Assert.Equal(0, expired.RemainingSteps);
        Assert.True(events.Count >= 2);
        Assert.Null(gate.DecideWithoutPrompt(Call("ui.click")));
    }

    [Fact]
    public async Task TimedSession_StepBudgetExhaustion_FallsBackAndStopsAutoAllow()
    {
        Assert.Equal(25, RelayGatePolicy.DefaultTimedSessionMaxSteps);
        var (gate, store, _) = NewGate();
        var events = 0;
        store.PolicyChanged += _ => events++;
        store.SetPolicyMode(RelayPolicyMode.TimedSession, TimeSpan.FromHours(1), 2);

        for (var i = 0; i < 2; i++)
            Assert.True
                ((await gate.AuthorizeAsync
                     (Call("ui.node"), (_, _) => throw new InvalidOperationException("must not prompt"),
                      CancellationToken.None)).Allowed);

        var exhausted = store.GetPolicyStatus();
        Assert.Equal(RelayPolicyMode.SafeAsk, exhausted.Mode);
        Assert.Equal(0, exhausted.UsedSteps);
        Assert.Equal(0, exhausted.RemainingSteps);
        Assert.True(events >= 2);
        Assert.Null(gate.DecideWithoutPrompt(Call("ui.node")));

        // 默认 25 步：并发自动放行最多 25 次，之后必须回到逐次审批且不再自动放行。
        store.SetPolicyMode(RelayPolicyMode.TimedSession);
        Assert.Equal(RelayGatePolicy.DefaultTimedSessionMaxSteps, store.GetPolicyStatus().MaxSteps);

        const int surplus = 15;
        var prompts = 0;
        var labels = await Task.WhenAll
            (
             Enumerable.Range(0, RelayGatePolicy.DefaultTimedSessionMaxSteps + surplus).Select
                 (_ => Task.Run
                      (async () =>
                       {
                           var result = await gate.AuthorizeAsync
                                             (
                                              Call("ui.node"), (_, _) =>
                                              {
                                                  Interlocked.Increment(ref prompts);
                                                  return Task.FromResult(InterlockChoice.Deny);
                                              }, CancellationToken.None
                                             );
                           return result.DecisionLabel;
                       }))
            );

        var autoAllowed = labels.Count(label => label == "auto_timed_session");
        Assert.Equal(RelayGatePolicy.DefaultTimedSessionMaxSteps, autoAllowed);
        Assert.Equal(surplus, labels.Length - autoAllowed);
        Assert.True(prompts <= surplus, $"不应出现超过步数上限的并发放行（prompts={prompts}）");
        var converged = store.GetPolicyStatus();
        Assert.Equal(RelayPolicyMode.SafeAsk, converged.Mode);
        Assert.Equal(0, converged.UsedSteps);
        Assert.Equal(0, converged.RemainingSteps);
    }

    [Fact]
    public async Task RevokeSetPolicyModeAndClearSession_ClearGrantsAndRaisePolicyChanged()
    {
        var (gate, store, clock) = NewGate();
        var events = new List<RelayPolicyStatus>();
        store.PolicyChanged += events.Add;

        store.SetPolicyMode(RelayPolicyMode.SafeAsk);
        await gate.AuthorizeAsync
            (Call("ui.snapshot"), (_, _) => Task.FromResult(InterlockChoice.AllowSession), CancellationToken.None);
        Assert.True(store.GetPolicyStatus().HasActiveSessionGrants);

        events.Clear();
        store.RevokeSessionGrants();
        Assert.False(store.SessionGranted("ui.node", clock.Ms));
        Assert.False(store.GetPolicyStatus().HasActiveSessionGrants);
        Assert.Single(events);

        // 切换模式必须清空全部组 / 单能力授权。
        await gate.AuthorizeAsync
            (Call("ui.click"), (_, _) => Task.FromResult(InterlockChoice.AllowSession), CancellationToken.None);
        Assert.True(store.SessionGranted("ui.tap", clock.Ms));
        events.Clear();
        store.SetPolicyMode(RelayPolicyMode.ReadOnly);
        Assert.False(store.SessionGranted("ui.tap", clock.Ms));
        Assert.False(store.GetPolicyStatus().HasActiveSessionGrants);
        Assert.Single(events);

        // 会话边界：限时托管立即回落安全审批，并清空授权。
        store.SetPolicyMode(RelayPolicyMode.TimedSession);
        store.GrantGroupForSession(RelayCapabilityGroup.UiInteract, clock.Ms + 60_000);
        events.Clear();
        store.ClearSession();
        var cleared = store.GetPolicyStatus();
        Assert.Equal(RelayPolicyMode.SafeAsk, cleared.Mode);
        Assert.False(cleared.HasActiveSessionGrants);
        Assert.Single(events);
    }

    [Fact]
    public void ApprovalPrompt_CarriesTheGroupLabel()
    {
        var prompt = new ApprovalPrompt
            ("ui.click", "a", true, null, RiskLevel.Low, 1, null, true, 1_000, RelayCapabilityGroup.UiInteract);
        Assert.Equal("界面交互操作", prompt.GroupLabel);
        Assert.Equal("读屏与界面观察", RelayGatePolicy.GroupDisplayLabel(RelayCapabilityGroup.UiRead));
        Assert.Null(RelayGatePolicy.GroupDisplayLabel(RelayCapabilityGroup.None));
        Assert.Equal(RelayCapabilityGroup.UiRead, RelayGatePolicy.GroupOf("ui.snapshot"));
        Assert.Equal(RelayCapabilityGroup.UiInteract, RelayGatePolicy.GroupOf("app.launch"));
        Assert.Equal(RelayCapabilityGroup.None, RelayGatePolicy.GroupOf("screen.capture"));
        Assert.Equal(RelayCapabilityGroup.None, RelayGatePolicy.GroupOf("not.a.capability"));
        // 九参构造保持可用（默认未归组）。
        var legacy = new ApprovalPrompt("pkg.query", "a", false, null, RiskLevel.Low, 1, null, true, 2_000);
        Assert.Equal(RelayCapabilityGroup.None, legacy.Group);
        Assert.Null(legacy.GroupLabel);
    }

    /// <summary>手控单调时钟，单位毫秒。</summary>
    private sealed class ManualClock
    {
        public long Ms { get; private set; }

        public long Now()
        {
            return Ms;
        }

        public void Advance(long deltaMs)
        {
            Ms += deltaMs;
        }
    }
}
