#region

using DshMobile.Runtime.Automation.Relay.Interlock;
using DshMobile.Runtime.Automation.Relay.Logging;

#endregion

namespace DshMobile.Runtime.Automation.Relay;

/// <summary>The assistant's access tier for one capability (upstream <c>AccessTier</c>).</summary>
public enum AccessTier
{
    Denied,
    Ask,
    Always
}

/// <summary>How far a tier may relax the prompt (upstream <c>TierCeiling</c>).</summary>
public enum TierCeiling
{
    Any,
    SessionOnly,
    AskOnly
}

/// <summary>What the system side allows right now (upstream <c>SystemGrantState</c>).</summary>
public enum SystemGrantState
{
    Granted,
    RuntimeAskable,
    ManualOnly,
    SessionConsent,
    ForegroundFocus,
    UnavailableOnDevice
}

/// <summary>The presenter's answer (upstream <c>InterlockChoice</c>).</summary>
public enum InterlockChoice
{
    AllowOnce,
    AllowSession,
    Deny,
    UnableToShow,
    Expired,
    Awaiting,
    WaitingTurn
}

/// <summary>The broker's outcome (upstream <c>ApprovalOutcome</c>).</summary>
public enum ApprovalOutcome
{
    AllowedOnce,
    AllowedForSession,
    Denied,
    TimedOut,
    AwaitingConsent,
    WaitingTurn,
    CannotPresent
}

/// <summary>
///     手机操控的四档策略模式：关闭、只读、安全审批（默认）与限时托管。
///     无论处于哪一档，<see cref="TierCeiling.AskOnly" /> 与系统同意界面都必须逐次审批。
/// </summary>
public enum RelayPolicyMode
{
    /// <summary>关闭：全部能力拒绝，包括把宿主应用切到前台。</summary>
    Off,

    /// <summary>只读：仅界面观察组（且未配置为拒绝、不是系统同意界面）免弹窗放行。</summary>
    ReadOnly,

    /// <summary>安全审批（默认）：沿用既有档位与审批闸门，支持能力组级会话授权。</summary>
    SafeAsk,

    /// <summary>限时托管：在时限与步数额度内，界面观察与界面交互组免弹窗放行。</summary>
    TimedSession
}

/// <summary>能力组：界面观察、界面交互，或不属于任何可托管能力组。</summary>
public enum RelayCapabilityGroup
{
    /// <summary>未归组：不参与只读 / 限时托管的自动放行。</summary>
    None,

    /// <summary>读屏与界面观察（<c>ui.snapshot</c> / <c>ui.node</c> / <c>ui.waitFor</c>）。</summary>
    UiRead,

    /// <summary>界面交互操作（点击、滚动、输入、启动应用等）。</summary>
    UiInteract
}

/// <summary>
///     策略状态快照（只读）：当前模式、限时托管到期时刻、已用步数与步数上限，以及是否存在有效的会话授权。
/// </summary>
public sealed record RelayPolicyStatus
(
    RelayPolicyMode Mode,
    long? ExpiresAtMs,
    int UsedSteps,
    int MaxSteps,
    bool HasActiveSessionGrants
)
{
    /// <summary>限时托管下剩余可用步数；其他模式恒为 0。</summary>
    public int RemainingSteps => Mode == RelayPolicyMode.TimedSession ? Math.Max(0, MaxSteps - UsedSteps) : 0;
}

/// <summary>The system-side snapshot plus what the user would have to turn on (upstream <c>ProbeResult</c>).</summary>
/// <param name="Gaps">"accessibility", "notificationListener", "shizuku" or "permission:&lt;name&gt;".</param>
public sealed record ProbeResult(SystemGrantState State, IReadOnlyList<string> Gaps)
{
    public static ProbeResult GrantedResult { get; } = new(SystemGrantState.Granted, []);
}

/// <summary>Upstream <c>GateResult</c>; <see cref="DecisionLabel" /> is what the audit record and the reason carry.</summary>
public sealed record GateResult
(
    bool Allowed,
    bool RequiresApproval = false,
    RelayError? Error = null,
    SystemGrantState SystemState = SystemGrantState.Granted,
    AccessTier Tier = AccessTier.Denied,
    string DecisionLabel = ""
);

/// <summary>What the presenter is asked (the parts of upstream <c>ApprovalPrompt</c> the gate decides).</summary>
public sealed record GatePrompt
    (string Capability, string ArgsIdentity, bool AllowsSessionGrant, int CallIndexInSession);

public static class RelayGatePolicy
{
    /// <summary>Upstream <c>InterlockGate.SESSION_GRANT_MS</c>: "allow for this session" lasts 30 minutes.</summary>
    public const long SessionGrantMs = 30L * 60L * 1000L;

    public const long DefaultApprovalWindowMs = 60_000;
    public const long MinPromptWindowMs = 5_000;
    public const int ScreenshotMinSdk = 30;

    /// <summary>限时托管的默认时长：15 分钟。</summary>
    public static readonly TimeSpan DefaultTimedSessionDuration = TimeSpan.FromMinutes(15);

    /// <summary>限时托管的默认最大自动放行步数：25 步。</summary>
    public const int DefaultTimedSessionMaxSteps = 25;

    internal const int ApprovalIdentityCapacity = 64;

    /// <summary>能力到能力组的静态映射；未列出的能力不属于任何可托管组。</summary>
    private static readonly Dictionary<string, RelayCapabilityGroup> GroupTable = new(StringComparer.Ordinal)
    {
        ["ui.snapshot"] = RelayCapabilityGroup.UiRead,
        ["ui.node"] = RelayCapabilityGroup.UiRead,
        ["ui.waitFor"] = RelayCapabilityGroup.UiRead,
        ["ui.click"] = RelayCapabilityGroup.UiInteract,
        ["ui.longClick"] = RelayCapabilityGroup.UiInteract,
        ["ui.select"] = RelayCapabilityGroup.UiInteract,
        ["ui.dismiss"] = RelayCapabilityGroup.UiInteract,
        ["ui.scroll"] = RelayCapabilityGroup.UiInteract,
        ["ui.setValue"] = RelayCapabilityGroup.UiInteract,
        ["ui.setProgress"] = RelayCapabilityGroup.UiInteract,
        ["ui.imeAction"] = RelayCapabilityGroup.UiInteract,
        ["ui.tap"] = RelayCapabilityGroup.UiInteract,
        ["ui.swipe"] = RelayCapabilityGroup.UiInteract,
        ["ui.text"] = RelayCapabilityGroup.UiInteract,
        ["ui.key"] = RelayCapabilityGroup.UiInteract,
        ["app.launch"] = RelayCapabilityGroup.UiInteract
    };

    /// <summary>能力所属的能力组；未归组（含未知能力）返回 <see cref="RelayCapabilityGroup.None" />。</summary>
    public static RelayCapabilityGroup GroupOf(string wire)
    {
        return wire is not null && GroupTable.TryGetValue(wire, out var group)
                   ? group
                   : RelayCapabilityGroup.None;
    }

    /// <summary>能力组在审批卡片上的中文标签；未归组没有标签。</summary>
    public static string? GroupDisplayLabel(RelayCapabilityGroup group)
    {
        return group switch
               {
                   RelayCapabilityGroup.UiRead     => "读屏与界面观察",
                   RelayCapabilityGroup.UiInteract => "界面交互操作",
                   _                               => null
               };
    }

    private static readonly Dictionary<string, (TierCeiling Ceiling, string[] Permissions)> Table = new
        (StringComparer.Ordinal)
        {
            ["ui.snapshot"] = (TierCeiling.Any, []),
            ["screen.capture"] = (TierCeiling.SessionOnly, []),
            ["screen.observe"] = (TierCeiling.SessionOnly, []),
            ["screen.record"] = (TierCeiling.SessionOnly, []),
            ["notify.read"] = (TierCeiling.SessionOnly, []),
            ["ui.tap"] = (TierCeiling.Any, []),
            ["ui.swipe"] = (TierCeiling.Any, []),
            ["ui.click"] = (TierCeiling.Any, []),
            ["ui.longClick"] = (TierCeiling.Any, []),
            ["ui.select"] = (TierCeiling.Any, []),
            ["ui.dismiss"] = (TierCeiling.Any, []),
            ["ui.scroll"] = (TierCeiling.Any, []),
            ["ui.setValue"] = (TierCeiling.Any, []),
            ["ui.waitFor"] = (TierCeiling.Any, []),
            ["ui.setProgress"] = (TierCeiling.Any, []),
            ["ui.imeAction"] = (TierCeiling.Any, []),
            ["ui.node"] = (TierCeiling.Any, []),
            ["ui.text"] = (TierCeiling.Any, []),
            ["ui.key"] = (TierCeiling.Any, []),
            ["app.launch"] = (TierCeiling.Any, []),
            ["sys.intent"] = (TierCeiling.Any, []),
            ["sys.shell"] = (TierCeiling.AskOnly, []),
            ["app.stop"] = (TierCeiling.AskOnly, []),
            ["surface.virtual"] = (TierCeiling.Any, []),
            ["clip.read"] = (TierCeiling.AskOnly, []),
            ["clip.write"] = (TierCeiling.AskOnly, []),
            ["contact.read"] = (TierCeiling.Any, ["android.permission.READ_CONTACTS"]),
            ["contact.write"] = (TierCeiling.AskOnly, ["android.permission.WRITE_CONTACTS"]),
            ["cal.read"] = (TierCeiling.Any, ["android.permission.READ_CALENDAR"]),
            ["cal.write"] = (TierCeiling.AskOnly, ["android.permission.WRITE_CALENDAR"]),
            ["loc.read"] = (TierCeiling.AskOnly,
                            ["android.permission.ACCESS_FINE_LOCATION", "android.permission.ACCESS_COARSE_LOCATION"]),
            ["media.read"] = (TierCeiling.SessionOnly,
                              [
                                  "android.permission.READ_MEDIA_IMAGES", "android.permission.READ_MEDIA_VIDEO",
                                  "android.permission.READ_MEDIA_AUDIO"
                              ]),
            ["media.write"] = (TierCeiling.AskOnly, []),
            ["audio.capture"] = (TierCeiling.AskOnly, ["android.permission.RECORD_AUDIO"]),
            ["pkg.query"] = (TierCeiling.Any, []),
            ["app.install"] = (TierCeiling.AskOnly, ["android.permission.REQUEST_INSTALL_PACKAGES"]),
            ["sys.settings.write"] = (TierCeiling.AskOnly, []),
            ["appops.set"] = (TierCeiling.AskOnly, []),
            ["notify.post"] = (TierCeiling.Any, ["android.permission.POST_NOTIFICATIONS"])
        };

    public static TierCeiling CeilingOf(string wire)
    {
        return Table.TryGetValue
                   (wire, out var e)
                   ? e.Ceiling
                   : throw new ArgumentException($"unknown capability {wire}", nameof(wire));
    }

    public static IReadOnlyList<string> RuntimePermissionsOf(string wire)
    {
        return Table.TryGetValue
                   (wire, out var e)
                   ? e.Permissions
                   : throw new ArgumentException($"unknown capability {wire}", nameof(wire));
    }

    /// <summary>
    ///     Upstream <c>systemBlocks</c>, shared by the gate and the capability list: the ones the user must go and grant.
    ///     Session consent and foreground focus do not block (the call is reachable).
    /// </summary>
    public static bool SystemBlocks(SystemGrantState state)
    {
        return state is SystemGrantState.RuntimeAskable or SystemGrantState.ManualOnly
                                                        or SystemGrantState.UnavailableOnDevice;
    }

    /// <summary>Upstream <c>verdict</c>: system first, then the tier; null = go on. Rate limits are not in this table.</summary>
    public static GateResult? Verdict(SystemGrantState system, AccessTier tier, TierCeiling ceiling)
    {
        _ = ceiling;
        if (SystemBlocks(system))
            return system == SystemGrantState.UnavailableOnDevice
                       ? new GateResult
                           (
                            false, Error: RelayError.CapabilityUnavailableOnDevice, SystemState: system, Tier: tier,
                            DecisionLabel: "unavailable_on_device"
                           )
                       : new GateResult
                           (
                            false, Error: RelayError.GateSystemMissing, SystemState: system, Tier: tier,
                            DecisionLabel: "system_missing"
                           );
        return tier == AccessTier.Denied
                   ? new GateResult
                       (
                        false, Error: RelayError.GateHostDenied, SystemState: system, Tier: tier,
                        DecisionLabel: "tier_denied"
                       )
                   : null;
    }

    /// <summary>
    ///     Upstream <c>requiresApproval</c>. A consent screen always asks; ask-only never skips; a session grant skips;
    ///     otherwise ask unless the tier is "always" under an "any" ceiling. The order is the security property.
    /// </summary>
    public static bool RequiresApproval
        (AccessTier tier, TierCeiling ceiling, bool sessionGranted, bool consentScreen = false)
    {
        if (consentScreen || ceiling == TierCeiling.AskOnly) return true;
        if (sessionGranted) return false;
        return tier == AccessTier.Ask || ceiling == TierCeiling.SessionOnly;
    }

    /// <summary>Upstream <c>approvalLabel</c>: four kinds of "not allowed" that must not read as a user refusal.</summary>
    public static string ApprovalLabel(ApprovalOutcome outcome, RelayError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return outcome switch
               {
                   ApprovalOutcome.AwaitingConsent => "awaiting_consent",
                   ApprovalOutcome.WaitingTurn     => "waiting_turn",
                   ApprovalOutcome.TimedOut        => "expired_" + error.Code,
                   ApprovalOutcome.CannotPresent   => "no_surface",
                   ApprovalOutcome.Denied          => "denied_" + error.Code,
                   _                               => "approved"
               };
    }

    /// <summary>Upstream <c>InterlockBroker.errorFor</c>.</summary>
    public static RelayError? ErrorFor(ApprovalOutcome outcome)
    {
        return outcome switch
               {
                   ApprovalOutcome.Denied          => RelayError.GateHostDenied,
                   ApprovalOutcome.TimedOut        => RelayError.GateApprovalTimeout,
                   ApprovalOutcome.AwaitingConsent => RelayError.GateAwaitingConsent,
                   ApprovalOutcome.WaitingTurn     => RelayError.GateWaitingTurn,
                   ApprovalOutcome.CannotPresent   => RelayError.GateNoForeground,
                   _                               => null
               };
    }

    /// <summary>Upstream broker mapping of a presenter choice.</summary>
    public static ApprovalOutcome OutcomeOf(InterlockChoice choice)
    {
        return choice switch
               {
                   InterlockChoice.AllowOnce    => ApprovalOutcome.AllowedOnce,
                   InterlockChoice.AllowSession => ApprovalOutcome.AllowedForSession,
                   InterlockChoice.Deny         => ApprovalOutcome.Denied,
                   InterlockChoice.UnableToShow => ApprovalOutcome.CannotPresent,
                   InterlockChoice.Awaiting     => ApprovalOutcome.AwaitingConsent,
                   InterlockChoice.WaitingTurn  => ApprovalOutcome.WaitingTurn,
                   _                            => ApprovalOutcome.TimedOut
               };
    }
}

/// <summary>
///     The device facts the system-state probe reads (upstream <c>SystemStateProbe</c> asks Android for each):
///     whether the accessibility service is bound right now and whether Settings lists it, Shizuku, the trusted display
///     (<c>trustedDisplayReady()</c>), the notification listener (bound or listed), granted runtime permissions, and
///     whether the microphone app-op is ignored.
/// </summary>
public sealed record RelaySystemFacts
(
    int SdkInt,
    bool A11yBound,
    bool A11yListed,
    bool ShellAvailable,
    bool TrustedDisplayAvailable,
    bool NotificationListener,
    IReadOnlySet<string> GrantedPermissions,
    bool MicrophoneBlocked
);

/// <summary>Upstream <c>AccessibilityGap</c>.</summary>
public enum AccessibilityGap
{
    Revoked,
    NotBound
}

/// <summary>Upstream <c>SystemStateProbe</c> as a pure function of <see cref="RelaySystemFacts" />.</summary>
public static class RelaySystemProbe
{
    private static readonly HashSet<string> ShellCaps = new(StringComparer.Ordinal)
    {
        "sys.settings.write", "appops.set", "app.install", "app.stop", "surface.virtual", "sys.shell"
    };

    private static readonly HashSet<string> TreeCaps = new(StringComparer.Ordinal)
    {
        "ui.snapshot", "ui.node", "ui.waitFor", "ui.setProgress", "ui.imeAction",
        "ui.click", "ui.longClick", "ui.select", "ui.dismiss", "ui.scroll", "ui.setValue"
    };

    private static readonly HashSet<string> CoordinateCaps = new(StringComparer.Ordinal)
        { "ui.tap", "ui.swipe", "ui.text", "ui.key" };

    private static readonly ProbeResult SessionConsent = new(SystemGrantState.SessionConsent, []);

    /// <summary>Upstream <c>accessibilityGap()</c>: null when bound.</summary>
    public static AccessibilityGap? Gap(RelaySystemFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.A11yBound ? null : facts.A11yListed ? AccessibilityGap.NotBound : AccessibilityGap.Revoked;
    }

    /// <summary>
    ///     Upstream <c>probe(descriptor, route)</c>: the route decides for a few capabilities, else all routes.
    ///     <paramref name="onGap" /> is upstream <c>onAccessibilityGap</c>: called (capability, gap) whenever the answer went
    ///     through the accessibility check and the service is not bound — the one place the gap is decided, so the gate,
    ///     the listing and the hint shown to the user never disagree.
    /// </summary>
    public static ProbeResult Probe
        (string wire, SurfaceKind? route, RelaySystemFacts facts, Action<string, AccessibilityGap>? onGap = null)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (route is { } r && RouteState(wire, r, facts, onGap) is { } routed) return routed;
        return AllRoutes(wire, facts, onGap);
    }

    private static ProbeResult? RouteState
        (string wire, SurfaceKind route, RelaySystemFacts f, Action<string, AccessibilityGap>? onGap)
    {
        if (CoordinateCaps.Contains
                (wire))
            return route == SurfaceKind.BackendTrusted ? ProbeResult.GrantedResult : Accessibility(wire, f, onGap);
        return wire switch
               {
                   "screen.capture" => route switch
                                       {
                                           SurfaceKind.BackendTrusted => ProbeResult.GrantedResult,
                                           SurfaceKind.Foreground => f.A11yBound &&
                                                                     f.SdkInt >= RelayGatePolicy.ScreenshotMinSdk
                                                                         ? ProbeResult.GrantedResult
                                                                         : SessionConsent,
                                           _ => SessionConsent
                                       },
                   "screen.record" => route == SurfaceKind.BackendTrusted ? ProbeResult.GrantedResult : SessionConsent,
                   _               => null
               };
    }

    private static ProbeResult AllRoutes(string wire, RelaySystemFacts f, Action<string, AccessibilityGap>? onGap)
    {
        if (ShellCaps.Contains
                (wire))
            return f.ShellAvailable
                       ? ProbeResult.GrantedResult
                       : new ProbeResult(SystemGrantState.ManualOnly, ["shizuku"]);
        if (TreeCaps.Contains(wire)) return Accessibility(wire, f, onGap);
        if (CoordinateCaps.Contains
                (wire))
            return f.TrustedDisplayAvailable ? ProbeResult.GrantedResult : Accessibility(wire, f, onGap);
        return wire switch
               {
                   "screen.capture" => f.A11yBound || f.A11yListed || f.TrustedDisplayAvailable
                                           ? ProbeResult.GrantedResult
                                           : SessionConsent,
                   "screen.record" => f.TrustedDisplayAvailable ? ProbeResult.GrantedResult : SessionConsent,
                   "screen.observe" => SessionConsent,
                   "clip.read" or "clip.write" => new ProbeResult(SystemGrantState.ForegroundFocus, []),
                   "notify.read" => f.NotificationListener
                                        ? ProbeResult.GrantedResult
                                        : new ProbeResult(SystemGrantState.ManualOnly, ["notificationListener"]),
                   "app.launch" or "pkg.query" or "media.write" or "sys.intent" => ProbeResult.GrantedResult,
                   "audio.capture" => f.MicrophoneBlocked
                                          ? new ProbeResult(SystemGrantState.UnavailableOnDevice, [])
                                          : Runtime(wire, f),
                   "contact.read" or "contact.write" or "cal.read" or "cal.write" or "loc.read" or "media.read"
                    or "notify.post" => Runtime(wire, f),
                   _ => throw new ArgumentException($"unknown capability {wire}", nameof(wire))
               };
    }

    private static ProbeResult Runtime(string wire, RelaySystemFacts f)
    {
        var missing = RelayGatePolicy.RuntimePermissionsOf(wire).Where(p => !f.GrantedPermissions.Contains(p)).ToList();
        return missing.Count == 0
                   ? ProbeResult.GrantedResult
                   : new ProbeResult(SystemGrantState.RuntimeAskable, [.. missing.Select(p => "permission:" + p)]);
    }

    /// <summary>
    ///     Upstream <c>accessibilityState</c>: listed but not bound counts as granted (the app was stopped, the permission is
    ///     still there); either gap is reported to <paramref name="onGap" />.
    /// </summary>
    private static ProbeResult Accessibility(string wire, RelaySystemFacts f, Action<string, AccessibilityGap>? onGap)
    {
        if (Gap(f) is not { } gap) return ProbeResult.GrantedResult;
        onGap?.Invoke(wire, gap);
        return gap == AccessibilityGap.Revoked
                   ? new ProbeResult(SystemGrantState.ManualOnly, ["accessibility"])
                   : ProbeResult.GrantedResult;
    }
}

/// <summary>
///     上游 <c>TierStore</c> 的 C# 实现：档位保存在宿主私有 <c>relay</c> 偏好（键
///     <c>tier_&lt;wire 的 . → _&gt;</c>，值为枚举名），默认 "ask"（<c>sys.shell</c> 在用户开启前为 denied）；
///     会话授权仅存于内存并会过期。本实现另外承载四档策略模式、能力组级授权与限时托管的步数/时限收敛。
/// </summary>
public sealed class RelayTierStore
{
    private readonly Dictionary<RelayCapabilityGroup, long> _groupGrants = [];
    private readonly Lock _lock = new();
    private readonly Func<long> _monotonicNowMs;
    private readonly Func<string, string?> _readPref;
    private readonly Dictionary<string, long> _sessionGrants = new(StringComparer.Ordinal);
    private long? _expiresAtMs;
    private int _maxSteps;
    private RelayPolicyMode _mode = RelayPolicyMode.SafeAsk;
    private int _usedSteps;

    /// <param name="readPref">读取档位偏好的函数（<see cref="Key" /> 为键）。</param>
    /// <param name="monotonicNowMs">单调时钟（毫秒）；默认使用 <see cref="RelayClock.MonotonicNow" />。</param>
    public RelayTierStore(Func<string, string?> readPref, Func<long>? monotonicNowMs = null)
    {
        _readPref = readPref;
        _monotonicNowMs = monotonicNowMs ?? RelayClock.MonotonicNow;
    }

    /// <summary>策略或会话授权发生变化时在锁外触发；监听方可以安全地回调本对象。</summary>
    public event Action<RelayPolicyStatus>? PolicyChanged;

    public static string Key(string wire)
    {
        return "tier_" + wire.Replace('.', '_');
    }

    /// <summary>当前有效策略模式（限时托管到点 / 步数用尽后按 <see cref="RelayPolicyMode.SafeAsk" /> 收敛）。</summary>
    public RelayPolicyMode PolicyMode
    {
        get
        {
            var now = _monotonicNowMs();
            RelayPolicyStatus? changed = null;
            RelayPolicyMode mode;
            lock (_lock)
            {
                if (ConvergeTimedSessionLocked(now)) changed = StatusLocked(now);
                mode = _mode;
            }

            if (changed is { } status) RaisePolicyChanged(status);
            return mode;
        }
    }

    /// <summary>
    ///     按策略模式收敛后的有效档位：<c>Off</c> 全部拒绝；<c>ReadOnly</c> 只保留界面观察组。
    ///     本方法只读，不做策略收敛，供 <c>DecideWithoutPrompt</c> 与能力列表等纯读取路径使用。
    /// </summary>
    public AccessTier TierOf(string wire)
    {
        var configured = ConfiguredTierOf(wire);
        return EffectivePolicyMode() switch
               {
                   RelayPolicyMode.Off => AccessTier.Denied,
                   RelayPolicyMode.ReadOnly when RelayGatePolicy.GroupOf(wire) != RelayCapabilityGroup.UiRead =>
                       AccessTier.Denied,
                   _ => configured
               };
    }

    /// <summary>配置中的档位（不含策略模式收敛），供策略层与测试对照使用。</summary>
    public AccessTier ConfiguredTierOf(string wire)
    {
        return _readPref(Key(wire)) switch
               {
                   "DENIED" => AccessTier.Denied,
                   "ASK"    => AccessTier.Ask,
                   "ALWAYS" => AccessTier.Always,
                   _        => wire == "sys.shell" ? AccessTier.Denied : AccessTier.Ask
               };
    }

    /// <summary>
    ///     当前有效策略模式：限时托管在步数用尽或到期后按 <see cref="RelayPolicyMode.SafeAsk" /> 对待。
    ///     本方法只读，不清理状态，供 <c>DecideWithoutPrompt</c> 等纯判定路径使用。
    /// </summary>
    public RelayPolicyMode EffectivePolicyMode(long? nowMs = null)
    {
        lock (_lock)
        {
            return EffectiveModeLocked(nowMs ?? _monotonicNowMs());
        }
    }

    /// <summary>
    ///     读取状态快照，并顺带把已到期 / 步数用尽的限时托管收敛回安全审批（清理临时托管状态与全部会话授权）。
    /// </summary>
    public RelayPolicyStatus GetPolicyStatus(long? nowMs = null)
    {
        var now = nowMs ?? _monotonicNowMs();
        RelayPolicyStatus status;
        bool changed;
        lock (_lock)
        {
            changed = ConvergeTimedSessionLocked(now);
            status = StatusLocked(now);
        }

        if (changed) RaisePolicyChanged(status);
        return status;
    }

    /// <summary>
    ///     切换策略模式。<paramref name="duration" /> / <paramref name="maxSteps" /> 仅对限时托管生效。
    ///     每次切换都会清空组 / 单能力会话授权；进入限时托管时从 0 步开始。
    /// </summary>
    public void SetPolicyMode
        (RelayPolicyMode mode, TimeSpan? duration = null, int? maxSteps = null, long? nowMs = null)
    {
        var now = nowMs ?? _monotonicNowMs();
        RelayPolicyStatus status;
        lock (_lock)
        {
            _sessionGrants.Clear();
            _groupGrants.Clear();
            if (mode == RelayPolicyMode.TimedSession)
            {
                var window = duration ?? RelayGatePolicy.DefaultTimedSessionDuration;
                var steps = maxSteps ?? RelayGatePolicy.DefaultTimedSessionMaxSteps;
                _mode = RelayPolicyMode.TimedSession;
                _expiresAtMs = now + Math.Max(0L, (long)window.TotalMilliseconds);
                _maxSteps = Math.Max(0, steps);
                _usedSteps = 0;
                // 0 步或 0 时长的会话立即回落，避免出现“已进入托管但永远不能自动放行”的不一致状态。
                _ = ConvergeTimedSessionLocked(now);
            }
            else
            {
                _mode = mode;
                _expiresAtMs = null;
                _maxSteps = 0;
                _usedSteps = 0;
            }

            status = StatusLocked(now);
        }

        RaisePolicyChanged(status);
    }

    /// <summary>
    ///     撤销全部组 / 单能力会话授权；若正处于限时托管，也一并回落安全审批并清零
    ///     到期时刻 / 步数上限 / 已用步数（与 <see cref="ClearSession" /> 一致）。
    /// </summary>
    public void RevokeSessionGrants(long? nowMs = null)
    {
        var now = nowMs ?? _monotonicNowMs();
        RelayPolicyStatus status;
        lock (_lock)
        {
            _sessionGrants.Clear();
            _groupGrants.Clear();
            if (_mode == RelayPolicyMode.TimedSession)
            {
                _mode = RelayPolicyMode.SafeAsk;
                _expiresAtMs = null;
                _maxSteps = 0;
                _usedSteps = 0;
            }

            status = StatusLocked(now);
        }

        RaisePolicyChanged(status);
    }

    /// <summary>
    ///     会话边界（<see cref="RelayHost.Stop" /> 调用）：清空全部会话授权；若正处于限时托管，则一并回落安全审批。
    /// </summary>
    public void ClearSession()
    {
        var now = _monotonicNowMs();
        RelayPolicyStatus status;
        lock (_lock)
        {
            _sessionGrants.Clear();
            _groupGrants.Clear();
            if (_mode == RelayPolicyMode.TimedSession)
            {
                _mode = RelayPolicyMode.SafeAsk;
                _expiresAtMs = null;
                _maxSteps = 0;
                _usedSteps = 0;
            }

            status = StatusLocked(now);
        }

        RaisePolicyChanged(status);
    }

    /// <summary>把已到期 / 步数用尽的限时托管收敛回安全审批；没有变化时不做任何事。</summary>
    public void ConvergePolicy(long? nowMs = null)
    {
        var now = nowMs ?? _monotonicNowMs();
        RelayPolicyStatus status;
        bool changed;
        lock (_lock)
        {
            changed = ConvergeTimedSessionLocked(now);
            status = StatusLocked(now);
        }

        if (changed) RaisePolicyChanged(status);
    }

    /// <summary>授予单能力的会话授权（旧调用点兼容：不检查组归属）。</summary>
    public void GrantForSession(string wire, long expiresAtMs)
    {
        lock (_lock)
        {
            _sessionGrants[wire] = expiresAtMs;
        }
    }

    /// <summary>授予整个能力组的会话授权；<see cref="RelayCapabilityGroup.None" /> 不授予。</summary>
    public void GrantGroupForSession(RelayCapabilityGroup group, long expiresAtMs)
    {
        if (group == RelayCapabilityGroup.None) return;
        lock (_lock)
        {
            _groupGrants[group] = expiresAtMs;
        }
    }

    /// <summary>授予“本次会话”：界面读写能力组授予组级授权，未归组能力保持单 wire 授权。</summary>
    public void GrantSessionOrGroup(string wire, long expiresAtMs)
    {
        var group = RelayGatePolicy.GroupOf(wire);
        lock (_lock)
        {
            if (group == RelayCapabilityGroup.None)
                _sessionGrants[wire] = expiresAtMs;
            else
                _groupGrants[group] = expiresAtMs;
        }
    }

    /// <summary>该能力当前是否被单能力或所属能力组的有效会话授权覆盖。</summary>
    public bool SessionGranted(string wire, long nowMs)
    {
        lock (_lock)
        {
            if (ActiveGrantLocked(_sessionGrants, wire, nowMs)) return true;
            var group = RelayGatePolicy.GroupOf(wire);
            return group != RelayCapabilityGroup.None && ActiveGroupGrantLocked(group, nowMs);
        }
    }

    /// <summary>
    ///     限时托管成功自动放行一次后原子地记 1 步：锁内再次确认仍处于限时托管、未到期且未超步数才扣步并返回
    ///     <c>true</c>；并发竞争下已耗尽 / 到期则返回 <c>false</c>（并由 <see cref="RelayGate" /> 回退到正常审批）。
    ///     只有真正放行的调用才应调用本方法，纯判定路径不得扣步。
    /// </summary>
    public bool TryConsumeTimedSessionStep(long? nowMs = null)
    {
        var now = nowMs ?? _monotonicNowMs();
        RelayPolicyStatus? changed = null;
        bool consumed;
        lock (_lock)
        {
            if (_mode != RelayPolicyMode.TimedSession)
            {
                consumed = false;
            }
            else if (IsTimedSessionExhaustedLocked(now))
            {
                consumed = false;
                if (ConvergeTimedSessionLocked(now)) changed = StatusLocked(now);
            }
            else
            {
                _usedSteps++;
                consumed = true;
                if (ConvergeTimedSessionLocked(now)) changed = StatusLocked(now);
            }
        }

        if (changed is { } status) RaisePolicyChanged(status);
        return consumed;
    }

    private static bool ActiveGrantLocked(Dictionary<string, long> grants, string key, long nowMs)
    {
        if (!grants.TryGetValue(key, out var expiresAtMs)) return false;
        if (expiresAtMs > nowMs) return true;
        grants.Remove(key);
        return false;
    }

    private bool ActiveGroupGrantLocked(RelayCapabilityGroup group, long nowMs)
    {
        if (!_groupGrants.TryGetValue(group, out var expiresAtMs)) return false;
        if (expiresAtMs > nowMs) return true;
        _groupGrants.Remove(group);
        return false;
    }

    private bool ConvergeTimedSessionLocked(long nowMs)
    {
        if (_mode != RelayPolicyMode.TimedSession) return false;
        if (!IsTimedSessionExhaustedLocked(nowMs)) return false;
        _mode = RelayPolicyMode.SafeAsk;
        _expiresAtMs = null;
        _maxSteps = 0;
        _usedSteps = 0;
        _sessionGrants.Clear();
        _groupGrants.Clear();
        return true;
    }

    private RelayPolicyMode EffectiveModeLocked(long nowMs)
    {
        if (_mode != RelayPolicyMode.TimedSession) return _mode;
        return IsTimedSessionExhaustedLocked(nowMs) ? RelayPolicyMode.SafeAsk : RelayPolicyMode.TimedSession;
    }

    private bool HasActiveGrantsLocked(long nowMs)
    {
        foreach (var key in _sessionGrants.Keys.ToList())
            if (ActiveGrantLocked(_sessionGrants, key, nowMs))
                return true;
        foreach (var group in _groupGrants.Keys.ToList())
            if (ActiveGroupGrantLocked(group, nowMs))
                return true;
        return false;
    }

    private bool IsTimedSessionExhaustedLocked(long nowMs)
    {
        return _expiresAtMs is not { } expiresAtMs || nowMs >= expiresAtMs || _usedSteps >= _maxSteps;
    }

    private void RaisePolicyChanged(RelayPolicyStatus status)
    {
        PolicyChanged?.Invoke(status);
    }

    private RelayPolicyStatus StatusLocked(long nowMs)
    {
        return new RelayPolicyStatus
            (
             _mode, _mode == RelayPolicyMode.TimedSession ? _expiresAtMs : null,
             _mode == RelayPolicyMode.TimedSession ? _usedSteps : 0,
             _mode == RelayPolicyMode.TimedSession ? _maxSteps : 0,
             HasActiveGrantsLocked(nowMs)
            );
    }
}

/// <summary>One call as the gate sees it (the inputs of upstream <c>authorize</c> that decide).</summary>
public sealed record GateCall
(
    string Capability,
    string ArgsIdentity,
    ProbeResult System,
    long BudgetMs,
    bool ConsentScreen = false,
    bool HostBringToFront = false
)
{
    // The web client can change conversations without a trustworthy native boundary event.
    public bool SingleApproval { get; init; }
}

/// <summary>
///     Upstream <c>InterlockGate.authorize</c> with the broker's window rules. Order: host bring-to-front → verdict
///     (system, then tier) → session grant / requiresApproval → approval frequency (merged per capability + args
///     identity within the window) → the prompt, which is shown only when the window is at least
///     <see cref="RelayGatePolicy.MinPromptWindowMs" /> and is supplied by the caller.
/// </summary>
public sealed class RelayGate
{
    private readonly RelayRateLimiter _approvalRate;
    private readonly Dictionary<string, int> _callCounts = new(StringComparer.Ordinal);
    private readonly Func<long> _now;
    private readonly Dictionary<string, LinkedListNode<(string Key, long At)>> _seen = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, long At)> _seenOrder = new();
    private readonly RelayTierStore _tiers;
    private readonly long _windowMs;

    public RelayGate
    (
        RelayTierStore tiers,
        Func<long> monotonicNowMs,
        long approvalWindowMs = RelayGatePolicy.DefaultApprovalWindowMs
    )
    {
        _tiers = tiers;
        _now = monotonicNowMs;
        _windowMs = approvalWindowMs;
        _approvalRate = new RelayRateLimiter(monotonicNowMs, RelayRateLimiter.ExecutionLimit);
    }

    /// <summary>
    ///     The decision when it needs no prompt, or null when the call would be put to the user. Nothing is counted
    ///     toward the approval frequency for a null answer from here: <see cref="AuthorizeAsync" /> does that.
    ///     本方法保持纯只读：不扣限时托管步数，也不清理任何策略状态。
    /// </summary>
    public GateResult? DecideWithoutPrompt(GateCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        var mode = _tiers.EffectivePolicyMode(_now());
        var tier = _tiers.TierOf(call.Capability);
        var system = call.System.State;
        var group = RelayGatePolicy.GroupOf(call.Capability);
        // 关闭模式：连“把宿主切到前台”也拒绝，这是四档里唯一的全拒绝语义。
        if (mode == RelayPolicyMode.Off)
            return new GateResult(false, false, RelayError.GateHostDenied, system, AccessTier.Denied, "tier_denied");
        if (call.HostBringToFront) return new GateResult(true, false, null, system, tier, "host_bring_to_front");
        // 只读：非界面观察组直接拒绝（把宿主切到前台已在上方放行）。
        if (mode == RelayPolicyMode.ReadOnly && group != RelayCapabilityGroup.UiRead)
            return new GateResult(false, false, RelayError.GateHostDenied, system, AccessTier.Denied, "tier_denied");
        var ceiling = RelayGatePolicy.CeilingOf(call.Capability);
        if (RelayGatePolicy.Verdict(system, tier, ceiling) is { } verdict) return verdict;
        if (call.SingleApproval) return null;
        if (mode == RelayPolicyMode.ReadOnly)
        {
            // 界面观察组在非同意界面下免弹窗放行。
            return call.ConsentScreen
                       ? null
                       : new GateResult(true, false, null, system, tier, "auto_readonly");
        }

        // 限时托管：仅界面观察 / 界面交互组，且非 AskOnly、非同意界面、底层档位未拒绝时自动放行。
        if (mode == RelayPolicyMode.TimedSession && group != RelayCapabilityGroup.None &&
            ceiling != TierCeiling.AskOnly && !call.ConsentScreen && tier != AccessTier.Denied)
            return new GateResult(true, false, null, system, tier, "auto_timed_session");
        var sessionGranted = !call.ConsentScreen && _tiers.SessionGranted(call.Capability, _now());
        return RelayGatePolicy.RequiresApproval(tier, ceiling, sessionGranted, call.ConsentScreen)
                   ? null
                   : new GateResult(true, false, null, system, tier, "auto");
    }

    /// <summary>The whole gate. <paramref name="present" /> is called only when a prompt can actually be shown.</summary>
    public async Task<GateResult> AuthorizeAsync
        (GateCall call, Func<GatePrompt, CancellationToken, Task<InterlockChoice>> present, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(present);
        // 决策前先收敛：到期 / 步数用尽的限时托管在这里回落安全审批并清空会话授权。
        _tiers.ConvergePolicy(_now());
        if (DecideWithStepBudget(call) is { } decided) return decided;

        var tier = _tiers.TierOf(call.Capability);
        var system = call.System.State;
        if (CountsTowardApprovalFrequency
                (call.Capability, call.ArgsIdentity) && !_approvalRate.Accepted(call.Capability))
            return new GateResult(false, true, RelayError.RateLimited, system, tier, "rate_limited");
        int index;
        lock (_callCounts)
        {
            index = _callCounts[call.Capability] = _callCounts.GetValueOrDefault(call.Capability) + 1;
        }

        var prompt = new GatePrompt
            (
             call.Capability, call.ArgsIdentity,
             RelayGatePolicy.CeilingOf(call.Capability) != TierCeiling.AskOnly && !call.ConsentScreen &&
             !call.SingleApproval, index
            );
        var outcome = await RequestAsync(prompt, call.BudgetMs, present, ct).ConfigureAwait(false);
        return ApplyOutcome(call, tier, system, outcome, prompt.AllowsSessionGrant);
    }

    /// <summary>
    ///     停放后的连续等待：沿用同一张审批卡片，一直等到用户应答或卡片截止时刻，不再拆成 8 秒轮次，
    ///     也不在最后 5 秒留下无人等待的死区。到点仍无应答时严格返回 <c>E_GATE_APPROVAL_TIMEOUT</c>（fail-closed）。
    ///     等待期间若策略变化到可直接放行 / 拒绝，会先经 <see cref="DecideWithoutPrompt" /> 即时收敛。
    /// </summary>
    public async Task<GateResult> ContinueParkedAsync
    (
        GateCall call,
        ApprovalPrompt parkedPrompt,
        IInterlockPresenter presenter,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(parkedPrompt);
        ArgumentNullException.ThrowIfNull(presenter);
        _tiers.ConvergePolicy(_now());
        if (DecideWithStepBudget(call) is { } decided) return decided;

        var tier = _tiers.TierOf(call.Capability);
        var system = call.System.State;
        var waitBudgetMs = parkedPrompt.DeadlineAtMs - _now();
        if (waitBudgetMs <= 0L) return TimedOutGate(system, tier);
        InterlockChoice choice;
        try
        {
            choice = await presenter.PresentParkedAsync(parkedPrompt, waitBudgetMs, ct)
                               .WaitAsync(TimeSpan.FromMilliseconds(waitBudgetMs), ct)
                               .ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return TimedOutGate(system, tier);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // 等待窗口真实到点：绝不伪造成功。
            return TimedOutGate(system, tier);
        }

        return ApplyOutcome
            (call, tier, system, RelayGatePolicy.OutcomeOf(choice), parkedPrompt.AllowsSessionGrant);
    }

    /// <summary>把审批结果映射为闸门结果；只有允许会话授权的提示才写入会话授权。</summary>
    private GateResult ApplyOutcome
        (GateCall call, AccessTier tier, SystemGrantState system, ApprovalOutcome outcome, bool allowsSessionGrant)
    {
        switch (outcome)
        {
            case ApprovalOutcome.AllowedOnce:
                return new GateResult(true, true, null, system, tier, "approved_once");
            case ApprovalOutcome.AllowedForSession:
                if (call.SingleApproval)
                    return new GateResult(true, true, null, system, tier, "approved_once");
                // 安全红线：AskOnly / 同意界面即便收到 ALLOW_SESSION，也只按“本次允许”处理，不落任何授权。
                if (allowsSessionGrant)
                    _tiers.GrantSessionOrGroup(call.Capability, _now() + RelayGatePolicy.SessionGrantMs);
                return new GateResult(true, true, null, system, tier, "approved_session");
            default:
                var error = RelayGatePolicy.ErrorFor(outcome) ?? RelayError.GateHostDenied;
                return new GateResult(false, true, error, system, tier, RelayGatePolicy.ApprovalLabel(outcome, error));
        }
    }

    /// <summary>
    ///     先走免提示判定；限时托管自动放行时原子扣 1 步。若并发竞争下额度已被耗尽 / 到期，则按收敛后的状态
    ///     重新判定（可能变成需要正常审批，此时返回 null 交给调用方走审批流程）。纯判定路径不扣步。
    /// </summary>
    private GateResult? DecideWithStepBudget(GateCall call)
    {
        var decided = DecideWithoutPrompt(call);
        if (decided is null) return null;
        if (TryConsumeTimedStepIfNeeded(decided)) return decided;
        // 托管额度在竞争下已耗尽：重新判定；仍不可自动放行就交给正常审批。
        return DecideWithoutPrompt(call) is { } retried && TryConsumeTimedStepIfNeeded(retried) ? retried : null;
    }

    /// <summary>
    ///     限时托管的策略自动放行真正发生时扣 1 步（逐次审批不占托管额度）；达到上限或到期立即回落安全审批。
    ///     纯判定路径（<see cref="DecideWithoutPrompt" />）不扣步。
    /// </summary>
    private bool TryConsumeTimedStepIfNeeded(GateResult result)
    {
        if (!result.Allowed || result.DecisionLabel != "auto_timed_session") return true;
        return _tiers.TryConsumeTimedSessionStep(_now());
    }

    private static GateResult TimedOutGate(SystemGrantState system, AccessTier tier)
    {
        return new GateResult
            (
             false, true, RelayError.GateApprovalTimeout, system, tier,
             RelayGatePolicy.ApprovalLabel(ApprovalOutcome.TimedOut, RelayError.GateApprovalTimeout)
            );
    }

    /// <summary>Upstream <c>InterlockBroker.request</c>: too short a window is "still awaiting", never a prompt.</summary>
    private async Task<ApprovalOutcome> RequestAsync
    (
        GatePrompt prompt,
        long budgetMs,
        Func<GatePrompt, CancellationToken, Task<InterlockChoice>> present,
        CancellationToken ct
    )
    {
        var window = Math.Min(_windowMs, budgetMs);
        if (window < RelayGatePolicy.MinPromptWindowMs) return ApprovalOutcome.AwaitingConsent;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(window));
        try
        {
            var choice = await present(prompt, cts.Token).WaitAsync(cts.Token).ConfigureAwait(false);
            return RelayGatePolicy.OutcomeOf(choice);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // Cut short by the call's budget = retry; the full window ran out = nobody answered.
            return window < _windowMs ? ApprovalOutcome.AwaitingConsent : ApprovalOutcome.TimedOut;
        }
    }

    /// <summary>Upstream <c>countsTowardApprovalFrequency</c>: the same question within the window counts once.</summary>
    private bool CountsTowardApprovalFrequency(string wire, string argsIdentity)
    {
        var key = wire + ":" + argsIdentity;
        var windowStart = _now() - RelayRateLimiter.WindowMs;
        lock (_seen)
        {
            if (_seen.TryGetValue(key, out var node))
            {
                if (node.Value.At >= windowStart) return false;
                _seenOrder.Remove(node);
            }

            _seen[key] = _seenOrder.AddLast((key, _now()));
            while (_seen.Count > RelayGatePolicy.ApprovalIdentityCapacity)
            {
                var eldest = _seenOrder.First!;
                _seenOrder.RemoveFirst();
                _seen.Remove(eldest.Value.Key);
            }

            return true;
        }
    }
}
