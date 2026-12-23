#region

using DshMobile.Runtime.Automation.Relay.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Text;

#endregion

namespace DshMobile.Runtime.Automation.Relay.Interlock;

public enum RiskLevel
{
    Low,
    Medium,
    High
}

/// <summary>
///     Upstream <c>ApprovalPrompt</c>. The Android title/summary string resources are resolved by the host UI from
///     <see cref="Capability" />; they carry no decision weight and are not part of the question identity.
/// </summary>
public sealed record ApprovalPrompt
(
    string Capability,
    string ArgsIdentity,
    bool VolatileTarget,
    string? TargetLabel,
    RiskLevel Risk,
    int CallIndexInSession,
    string? ParamDetail,
    bool AllowsSessionGrant,
    long DeadlineAtMs,
    RelayCapabilityGroup Group = RelayCapabilityGroup.None
)
{
    /// <summary>能力组的中文展示标签（卡片用于说明“本次会话允许”的范围）；未归组为 null。</summary>
    public string? GroupLabel => RelayGatePolicy.GroupDisplayLabel(Group);

    /// <summary>
    ///     Upstream <c>terminatesWhenAnswerDropped</c>: a dropped late answer ends the question (no session tier to fall
    ///     back to).
    /// </summary>
    public bool TerminatesWhenAnswerDropped => VolatileTarget && !AllowsSessionGrant;

    /// <summary>Upstream <c>sameQuestionAs</c>: capability, args identity and whether a session grant is on offer.</summary>
    public bool SameQuestionAs(ApprovalPrompt other)
    {
        return other is not null && Capability == other.Capability && ArgsIdentity == other.ArgsIdentity &&
               AllowsSessionGrant == other.AllowsSessionGrant;
    }
}

public static class InterlockChoices
{
    public static bool IsAnswer(this InterlockChoice c)
    {
        return c is InterlockChoice.AllowOnce or InterlockChoice.AllowSession or InterlockChoice.Deny;
    }

    /// <summary>ALLOW_SESSION becomes ALLOW_ONCE where the prompt offers no session grant.</summary>
    public static InterlockChoice DowngradedFor(this InterlockChoice c, ApprovalPrompt prompt)
    {
        return c == InterlockChoice.AllowSession && !prompt.AllowsSessionGrant ? InterlockChoice.AllowOnce : c;
    }

    /// <summary>Upstream enum names (wire / log form).</summary>
    public static string Wire(this InterlockChoice c)
    {
        return c switch
               {
                   InterlockChoice.AllowOnce    => "ALLOW_ONCE",
                   InterlockChoice.AllowSession => "ALLOW_SESSION",
                   InterlockChoice.Deny         => "DENY",
                   InterlockChoice.UnableToShow => "UNABLE_TO_SHOW",
                   InterlockChoice.Expired      => "EXPIRED",
                   InterlockChoice.Awaiting     => "AWAITING",
                   _                            => "WAITING_TURN"
               };
    }
}

/// <summary>Upstream <c>InterlockPresenter</c>.</summary>
public interface IInterlockPresenter
{
    Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken);

    /// <summary>
    ///     停放交接前的内联等待：超时返回 <see cref="InterlockChoice.Awaiting" /> 时保持 <c>Awaiting</c> 并留下
    ///     交接标记，让停放续体接管同一张卡片之前到达的点击不会被当成迟到答案丢弃。
    ///     默认实现退化为一次普通呈现，便于测试替身逐步迁移。
    /// </summary>
    Task<InterlockChoice> PresentForParkAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        return PresentAsync(prompt, cancellationToken);
    }

    /// <summary>释放 <see cref="PresentForParkAsync" /> 留下的交接态（交接没有发生：停放槽已满 / scope 已取消）。</summary>
    void ReleaseParkHandoff(ApprovalPrompt prompt)
    {
        _ = prompt;
    }

    /// <summary>
    ///     停放后的连续等待：同一张卡片一直等到用户应答或截止时刻，不释放 <c>Awaiting</c>，因此易逝目标在等待
    ///     末尾的点击不会被当成迟到答案丢弃。默认实现退化为一次普通呈现，便于测试替身逐步迁移。
    /// </summary>
    async Task<InterlockChoice> PresentParkedAsync
        (ApprovalPrompt prompt, long waitBudgetMs, CancellationToken cancellationToken)
    {
        _ = waitBudgetMs;
        return await PresentAsync(prompt, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Upstream <c>OverlayApprovalChannel</c>: the floating card route (DSH Mobile does not wire one today).</summary>
public interface IOverlayApprovalChannel
{
    Action<ApprovalPrompt, InterlockChoice>? OnParkedChoice { get; set; }

    Action? OnHidden { get; set; }
    bool CanShow();

    Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken);

    bool IsPresented();

    void Withdraw();
}

/// <summary>Upstream <c>InterlockChannel</c>: the one active presenter.</summary>
public enum InterlockChannel
{
    Page,
    Overlay,
    Notification,
    None
}

/// <summary>Upstream <c>ApprovalDeadEnd</c>.</summary>
public enum ApprovalDeadEnd
{
    NotificationsBlocked,
    BackgroundOverlaySkipped,
    QuestionCardOnScreen
}

/// <summary>Upstream <c>LateVerdict</c>.</summary>
public abstract record LateVerdict
{
    public sealed record Answered(InterlockChoice Choice) : LateVerdict;

    public sealed record Discarded : LateVerdict;
}

/// <summary>Upstream <c>ParkedAnswerMailbox</c>: one slot; take-once; expires on the monotonic clock.</summary>
public sealed class ParkedAnswerMailbox(Func<long> now)
{
    private Entry? _entry;

    public void Put(ApprovalPrompt prompt, InterlockChoice choice, long expiresAtMs)
    {
        Volatile.Write(ref _entry, new Entry(prompt, new LateVerdict.Answered(choice), expiresAtMs));
    }

    public void PutDiscarded(ApprovalPrompt prompt, long expiresAtMs)
    {
        Volatile.Write(ref _entry, new Entry(prompt, new LateVerdict.Discarded(), expiresAtMs));
    }

    public LateVerdict? Take(ApprovalPrompt prompt)
    {
        var current = Volatile.Read(ref _entry);
        if (current is null) return null;
        if (current.ExpiresAtMs - now() <= 0)
        {
            Interlocked.CompareExchange(ref _entry, null, current);
            return null;
        }

        if (!current.Prompt.SameQuestionAs(prompt)) return null;
        return ReferenceEquals
                   (Interlocked.CompareExchange(ref _entry, null, current), current)
                   ? current.Verdict
                   : null;
    }

    public void Clear()
    {
        Volatile.Write(ref _entry, null);
    }

    private sealed record Entry(ApprovalPrompt Prompt, LateVerdict Verdict, long ExpiresAtMs);
}

/// <summary>Upstream <c>InterlockQueue</c>: the approval queue and the single-presenter arbitration.</summary>
[SuppressMessage("Naming", "CA1711", Justification = "Upstream type name, kept for traceability.")]
public sealed class InterlockQueue : IInterlockPresenter
{
    /// <summary>One displayed + two waiting.</summary>
    public const int Capacity = 3;

    public const int AnyRequest = -1;
    public const long InlineApprovalWaitMs = 8_000;
    private const int NoneRequestId = 0;
    private const int SettledMemory = 4;
    private readonly Func<bool> _canNotify;
    private readonly long _inlineWaitMs;

    private readonly Func<bool> _isForegroundCapable;
    private readonly ParkedAnswerMailbox _lateAnswers;
    private readonly Lock _lock = new();
    private readonly Func<long> _now;
    private readonly Action<Request> _onRevokePresenters;
    private readonly Action<Presentation> _onRouting;
    private readonly Func<bool> _otherCardOnScreen;
    private readonly IOverlayApprovalChannel? _overlay;
    private readonly Func<bool> _overlayBlind;
    private readonly LinkedList<ApprovalPrompt> _settled = new();
    private readonly LinkedList<Request> _waiting = new();
    private string? _deadEndReason;
    private int _ids;
    private RoutingKey? _lastRoutingKey;
    /// <summary>
    ///     已经为哪个请求发起/呈现过悬浮窗（按 <see cref="Request.Id" /> 记录，0 = 无）。<see cref="Reroute" />
    ///     用它避免同一张卡重复拉起；它不再阻止 <see cref="PresentCoreAsync" /> / <see cref="PresentParkedAsync" />
    ///     按契约再次调用 <see cref="IOverlayApprovalChannel.PresentAsync" />。
    /// </summary>
    private int _overlayAttemptFor;

    /// <summary>Reroute 拉起的后台悬浮窗呈现是否仍在进行中（按 <see cref="Request.Id" />，0 = 无）。</summary>
    private int _rerouteOverlayInFlightFor;
    private int? _overlayExhaustedFor;
    private Request? _pending;

    public InterlockQueue
    (
        Func<bool> isForegroundCapable,
        Action<Presentation>? onRouting = null,
        IOverlayApprovalChannel? overlay = null,
        Func<bool>? overlayBlind = null,
        Func<bool>? canNotify = null,
        Func<bool>? otherCardOnScreen = null,
        Action<Request>? onRevokePresenters = null,
        Func<long>? now = null,
        long inlineWaitMs = InlineApprovalWaitMs,
        int? idSeed = null
    )
    {
        _isForegroundCapable = isForegroundCapable;
        _onRouting = onRouting ?? (_ => { });
        _overlay = overlay;
        _overlayBlind = overlayBlind ?? (() => false);
        _canNotify = canNotify ?? (() => false);
        _otherCardOnScreen = otherCardOnScreen ?? (() => false);
        _onRevokePresenters = onRevokePresenters ?? (_ => { });
        _now = now ?? RelayClock.MonotonicNow;
        _inlineWaitMs = inlineWaitMs;
        // Positive random base per process: a notification from the previous process must not answer a new question.
        _ids = idSeed ?? Random.Shared.Next(1, int.MaxValue / 4);
        _lateAnswers = new ParkedAnswerMailbox(_now);
        if (_overlay is not null)
        {
            _overlay.OnParkedChoice = RecordLateAnswer;
            _overlay.OnHidden = OnOverlayHidden;
        }
    }

    public Task<InterlockChoice> PresentAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        return PresentCoreAsync(prompt, false, cancellationToken);
    }

    public Task<InterlockChoice> PresentForParkAsync(ApprovalPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        return PresentCoreAsync(prompt, true, cancellationToken);
    }

    private async Task<InterlockChoice> PresentCoreAsync
        (ApprovalPrompt prompt, bool parkHandoff, CancellationToken cancellationToken)
    {
        switch (_lateAnswers.Take(prompt))
        {
            case LateVerdict.Discarded:
                return InterlockChoice.Expired;
            case LateVerdict.Answered answered:
                return answered.Choice;
        }

        if (NoRouteAtAll() is { } deadEnds)
        {
            lock (_lock)
            {
                _deadEndReason = ReasonFor(deadEnds);
            }

            return InterlockChoice.UnableToShow;
        }

        switch (Acquire(prompt))
        {
            case Slot.Answered answered:
                return answered.Choice;
            case Slot.Full:
                return InterlockChoice.WaitingTurn;
            case Slot.Queued queued:
                return await WaitForAnswerAsync(queued.Request, parkHandoff, cancellationToken);
            case Slot.Displayed displayed:
                var request = displayed.Request;
                if (displayed.Via == InterlockChannel.Overlay)
                {
                    var overlayChannel = _overlay;
                    if (overlayChannel is not null && !TryBeginDirectOverlayPresentation(request.Id))
                        // 仅当 Reroute 拉起的后台呈现仍在进行时才避让：否则按契约照常呈现（同一请求也可能再次呈现）。
                        return await WaitForAnswerAsync(request, parkHandoff, cancellationToken);

                    InterlockChoice? choice =
                        overlayChannel is null ? null : await overlayChannel.PresentAsync(prompt, cancellationToken);
                    if (FinishDirectOverlay(request, choice ?? InterlockChoice.UnableToShow, parkHandoff)
                        is { } result) return result;
                }

                if (!_isForegroundCapable() && !_canNotify())
                {
                    lock (_lock)
                    {
                        request.Awaiting = false;
                        request.ParkHandoffWaiting = false;
                        RememberSettledLocked(request.Prompt);
                        _deadEndReason = ReasonFor(DeadEndsLocked());
                    }

                    Close(request);
                    return InterlockChoice.UnableToShow;
                }

                return await WaitForAnswerAsync(request, parkHandoff, cancellationToken);
            default:
                throw new InvalidOperationException("unknown slot");
        }
    }

    /// <summary>
    ///     停放后的连续等待（修复“8 秒轮次 + 500ms 退避 + 最后 5 秒死区”）：占用同一张卡片，等待期间保持
    ///     <c>Awaiting = true</c>，直到用户应答或卡片截止时刻；到点仍未应答则主动撤下卡片并返回
    ///     <see cref="InterlockChoice.Expired" />，由上层严格 fail-closed。
    /// </summary>
    public async Task<InterlockChoice> PresentParkedAsync
        (ApprovalPrompt prompt, long waitBudgetMs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        switch (_lateAnswers.Take(prompt))
        {
            case LateVerdict.Discarded:
                return InterlockChoice.Expired;
            case LateVerdict.Answered answered:
                return answered.Choice;
        }

        if (NoRouteAtAll() is { } deadEnds)
        {
            lock (_lock)
            {
                _deadEndReason = ReasonFor(deadEnds);
            }

            return InterlockChoice.UnableToShow;
        }

        switch (Acquire(prompt))
        {
            case Slot.Answered answered:
                return answered.Choice;
            case Slot.Full:
                return InterlockChoice.WaitingTurn;
            case Slot.Queued queued:
                return await WaitParkedAsync(queued.Request, waitBudgetMs, cancellationToken).ConfigureAwait(false);
            case Slot.Displayed displayed:
                var request = displayed.Request;
                if (displayed.Via == InterlockChannel.Overlay && _overlay is { } overlay)
                {
                    if (!TryBeginDirectOverlayPresentation(request.Id))
                        // 仅当 Reroute 的后台呈现仍在进行时才避让并继续等同一张卡。
                        return await WaitParkedAsync(request, waitBudgetMs, cancellationToken).ConfigureAwait(false);

                    var overlayChoice = await overlay.PresentAsync(prompt, cancellationToken).ConfigureAwait(false);
                    var result = FinishDirectOverlay(request, overlayChoice, null);
                    if (result == InterlockChoice.Awaiting)
                        return await WaitParkedAsync(request, waitBudgetMs, cancellationToken).ConfigureAwait(false);
                    if (result is { } settled) return settled;
                }

                if (!_isForegroundCapable() && !_canNotify())
                {
                    lock (_lock)
                    {
                        request.Awaiting = false;
                        request.ParkHandoffWaiting = false;
                        RememberSettledLocked(request.Prompt);
                        _deadEndReason = ReasonFor(DeadEndsLocked());
                    }

                    Close(request);
                    return InterlockChoice.UnableToShow;
                }

                return await WaitParkedAsync(request, waitBudgetMs, cancellationToken).ConfigureAwait(false);
            default:
                throw new InvalidOperationException("unknown slot");
        }
    }

    /// <summary>
    ///     释放 <see cref="PresentForParkAsync" /> 留下的交接态：停放没有真正发生（停放槽已满 / scope 取消）时，
    ///     卡片不再由停放续体接管，必须把 <c>Awaiting</c> 收回，避免它一直显示为“仍在等待”。
    /// </summary>
    public void ReleaseParkHandoff(ApprovalPrompt prompt)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        lock (_lock)
        {
            Request? target = _pending is { } pending && pending.Matches(prompt)
                                  ? pending
                                  : _waiting.FirstOrDefault(r => r.Matches(prompt));
            if (target is null || !target.ParkHandoffWaiting) return;
            target.ParkHandoffWaiting = false;
            target.Awaiting = false;
        }
    }

    /// <summary>连续等待一张已在队列里的卡片；超时到点会撤下该卡片，绝不让调用方误以为仍在等待。</summary>
    private async Task<InterlockChoice> WaitParkedAsync
        (Request request, long waitBudgetMs, CancellationToken cancellationToken)
    {
        try
        {
            var budgetMs = Math.Max(0L, Math.Min(waitBudgetMs, request.Prompt.DeadlineAtMs - _now()));
            if (budgetMs <= 0L)
            {
                Abandon(request.Id);
                return InterlockChoice.Expired;
            }

            InterlockChoice? choice = null;
            try
            {
                choice = await request.Answer.WaitAsync(TimeSpan.FromMilliseconds(budgetMs), cancellationToken)
                                        .ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // 到点：下面统一按 fail-closed 收尾。
            }

            if (choice is { } answered)
            {
                Close(request);
                return answered;
            }

            if (request.PeekAnswered() is { } late)
            {
                Close(request);
                return late;
            }

            Abandon(request.Id);
            return InterlockChoice.Expired;
        }
        finally
        {
            // 应答、超时、取消或提前返回后都不再遗留“仍有人等待”的标记。
            lock (_lock)
            {
                request.Awaiting = false;
            }
        }
    }

    /// <summary>
    ///     主动放弃一张仍在排队或展示中的卡片（停放等待到点 / 策略直接拒绝时使用）：撤销呈现者并将其从队列移除。
    ///     返回是否真的撤下了一张卡片。
    /// </summary>
    public bool Abandon(int requestId)
    {
        lock (_lock)
        {
            Request? target = _pending is { } pending && pending.Id == requestId
                                  ? pending
                                  : _waiting.FirstOrDefault(r => r.Id == requestId);
            if (target is null) return false;
            target.ParkHandoffWaiting = false;
            RememberSettledLocked(target.Prompt);
            _onRevokePresenters(target);
            if (ReferenceEquals(_pending, target))
            {
                if (target.Awaiting) target.Resolve(InterlockChoice.Expired);
                CloseSlotLocked(target);
            }
            else
            {
                _waiting.Remove(target);
                if (target.Awaiting) target.Resolve(InterlockChoice.Expired);
                EmitRoutingLocked(true);
            }

            return true;
        }
    }

    // Direct presentation can return after a page/notification answer, cancellation or expiry.
    // Settle under the same lock as ResolveCurrent. A null handoff means the parked waiter
    // already owns the card. A null result means the caller must wait on the fallback route.
    private InterlockChoice? FinishDirectOverlay(Request request, InterlockChoice choice, bool? parkHandoff)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(request, _pending))
                return request.PeekAnswered() ?? InterlockChoice.Expired;
            if (_now() >= request.Prompt.DeadlineAtMs) choice = InterlockChoice.Expired;
            if (choice == InterlockChoice.UnableToShow)
            {
                _overlayExhaustedFor = request.Id;
                EmitRoutingLocked(true);
                return null;
            }

            if (choice == InterlockChoice.Awaiting)
            {
                if (parkHandoff is { } handoff)
                {
                    request.Awaiting = handoff;
                    request.ParkHandoffWaiting = handoff;
                }
                return choice;
            }

            var effective = choice.DowngradedFor(request.Prompt);
            request.Resolve(effective);
            Close(request);
            return effective;
        }
    }

    private void OnOverlayHidden()
    {
        lock (_lock)
        {
            if (_pending is not { } request) return;
            _overlayExhaustedFor = request.Id;
            if (_overlay?.IsPresented() == true) _overlay.Withdraw();
            EmitRoutingLocked(false);
        }
    }

    /// <summary>
    ///     Re-arbitrate after a visibility change; idempotent. 路由切到 <see cref="InterlockChannel.Overlay" /> 且这张卡还
    ///     没在悬浮窗出现过时，这里必须主动拉起 <see cref="IOverlayApprovalChannel.PresentAsync" />：只发一次
    ///     <c>OnRouting</c> 事件然后继续原地等待，会让“切后台后转悬浮窗”的请求永远等不到卡片（用户只能等超时）。
    /// </summary>
    public void Reroute()
    {
        Request? present = null;
        lock (_lock)
        {
            EmitRoutingLocked(false);
            if (_overlay is { } overlay && _pending is { } request && CurrentRouteLocked() == InterlockChannel.Overlay
                && _overlayAttemptFor != request.Id && !overlay.IsPresented())
            {
                // 同一 request.Id 只认领一次：并发 Reroute 不会叠出第二张卡；后台呈现期间让直接呈现路径避让。
                _overlayAttemptFor = request.Id;
                _rerouteOverlayInFlightFor = request.Id;
                present = request;
            }
        }

        if (present is not null) _ = Task.Run(() => PresentOnOverlayAsync(present));
    }

    /// <summary>
    ///     重路由之后的悬浮窗呈现：答案按 <see cref="Request.Id" /> 交回队列（期间已被回答 / 取消 / 超时的请求不会被
    ///     迟到结果覆盖）；<see cref="InterlockChoice.Awaiting" /> 表示卡片已停在屏幕上继续等；其余结果（Blocked /
    ///     隐藏 / 失败）把悬浮窗标记为耗尽并立刻重路由，让通知栏降级路径接替。
    /// </summary>
    private async Task PresentOnOverlayAsync(Request request)
    {
        var overlay = _overlay;
        if (overlay is null) return;
        try
        {
            InterlockChoice choice;
            try
            {
                choice = await overlay.PresentAsync(request.Prompt, CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                choice = InterlockChoice.UnableToShow;
            }
#pragma warning disable CA1031 // 悬浮窗任何异常都只能降级到通知栏，不能把审批卡死在半路
            catch (Exception)
#pragma warning restore CA1031
            {
                choice = InterlockChoice.UnableToShow;
            }

            try
            {
                if (choice.IsAnswer())
                {
                    // 只有仍是当前请求才会被结算；否则这张迟到的卡要撤下来。
                    if (!ResolveCurrent(choice, request.Id)) overlay.Withdraw();
                    return;
                }

                if (choice == InterlockChoice.Awaiting)
                {
                    // 卡片已停放等点击；若请求已被别处结算，就不能把它留在屏幕上。
                    bool settled;
                    lock (_lock)
                    {
                        settled = _pending?.Id != request.Id;
                    }

                    if (settled) overlay.Withdraw();
                    return;
                }

                lock (_lock)
                {
                    if (_pending is null || _pending.Id != request.Id) return;
                    if (CurrentRouteLocked() != InterlockChannel.Overlay) return;
                    _overlayExhaustedFor = request.Id;
                    // 立即重路由：CurrentRouteLocked 不再给出 Overlay，通知栏（若可用）接替同一张卡。
                    EmitRoutingLocked(true);
                }
            }
#pragma warning disable CA1031 // 回调期间状态已被别处改变：什么都不覆盖
            catch (Exception)
#pragma warning restore CA1031
            {
                // 状态已变，保持现状。
            }
        }
        finally
        {
            lock (_lock)
            {
                if (_rerouteOverlayInFlightFor == request.Id) _rerouteOverlayInFlightFor = NoneRequestId;
            }
        }
    }

    /// <summary>
    ///     直接呈现路径（<see cref="PresentCoreAsync" /> / <see cref="PresentParkedAsync" />）开始一次悬浮窗呈现。
    ///     仅当同一请求的 Reroute 后台呈现仍在进行中时返回 false 并避让；否则在锁内记录
    ///     <see cref="_overlayAttemptFor" /> 后照常调用 <see cref="IOverlayApprovalChannel.PresentAsync" />。
    /// </summary>
    private bool TryBeginDirectOverlayPresentation(int requestId)
    {
        lock (_lock)
        {
            if (_rerouteOverlayInFlightFor == requestId) return false;
            _overlayAttemptFor = requestId;
            return true;
        }
    }

    /// <summary>The notification route's own timeout: close the request and revoke every presenter.</summary>
    public bool ExpireIfCurrent(int requestId)
    {
        lock (_lock)
        {
            if (_pending is not { } request || request.Id != requestId) return false;
            request.ParkHandoffWaiting = false;
            RememberSettledLocked(request.Prompt);
            _onRevokePresenters(request);
            if (request.Awaiting) request.Resolve(InterlockChoice.Expired);
            CloseSlotLocked(request);
            return true;
        }
    }

    public string? LastDeadEndReason()
    {
        lock (_lock)
        {
            return _deadEndReason;
        }
    }

    /// <summary>A click nobody was waiting for (parked overlay, late page tap): stored for the next identical retry.</summary>
    private void RecordLateAnswer(ApprovalPrompt prompt, InterlockChoice choice)
    {
        lock (_lock)
        {
            if (!choice.IsAnswer()) return;
            if (_pending is { } live && live.Matches(prompt))
            {
                if (_now() >= live.Prompt.DeadlineAtMs)
                {
                    ExpireIfCurrent(live.Id);
                    return;
                }
                if (live.Prompt.DeadlineAtMs != prompt.DeadlineAtMs) return;
                if (live.ParkHandoffWaiting)
                {
                    // 卡片仍在屏幕上、只是正在向停放续体交接：按活卡片应答记入邮箱，易逝目标也不丢。
                    live.ParkHandoffWaiting = false;
                    _lateAnswers.Put(live.Prompt, choice.DowngradedFor(live.Prompt), live.Prompt.DeadlineAtMs);
                    RememberSettledLocked(live.Prompt);
                    _onRevokePresenters(live);
                    CloseSlotLocked(live);
                }
                else if (live.Awaiting)
                {
                    live.Resolve(choice.DowngradedFor(live.Prompt));
                    RememberSettledLocked(live.Prompt);
                    _onRevokePresenters(live);
                    CloseSlotLocked(live);
                }
                else
                {
                    RecordLate(live.Prompt, choice);
                }

                return;
            }

            RecordLate(prompt, choice);
        }
    }

    private Slot Acquire(ApprovalPrompt prompt)
    {
        lock (_lock)
        {
            var displayedBefore = _pending;
            PruneExpiredLocked();

            // 与“复用还是新建卡片”在同一把锁内消费迟到答案：否则 PresentParkedAsync 顶部的
            // Take 可能落空，用户恰在交接空窗点击后这里会新建一张无人回答的卡片并一直等到超时。
            switch (_lateAnswers.Take(prompt))
            {
                case LateVerdict.Discarded:
                    return new Slot.Answered(InterlockChoice.Expired);
                case LateVerdict.Answered answered:
                    return new Slot.Answered(answered.Choice);
            }

            void EmitIfDisplayMoved()
            {
                if (!ReferenceEquals(_pending, displayedBefore)) EmitRoutingLocked(true);
            }

            if (_pending is { } current && current.Matches(prompt))
            {
                // 停放续体接管同一张卡片：交接完成，卡片恢复常规等待。
                current.ParkHandoffWaiting = false;
                current.Awaiting = true;
                return new Slot.Displayed(current, CurrentRouteLocked());
            }

            if (_waiting.FirstOrDefault(r => r.Matches(prompt)) is { } queued)
            {
                queued.ParkHandoffWaiting = false;
                queued.Awaiting = true;
                EmitIfDisplayMoved();
                return new Slot.Queued(queued);
            }

            var created = new Request(Interlocked.Increment(ref _ids), prompt) { Awaiting = true };
            Slot slot;
            if (_pending is null)
            {
                _pending = created;
                _overlayExhaustedFor = null;
                slot = new Slot.Displayed(created, CurrentRouteLocked());
            }
            else if (_waiting.Count < Capacity - 1)
            {
                _waiting.AddLast(created);
                slot = new Slot.Queued(created);
            }
            else
            {
                EmitIfDisplayMoved();
                return new Slot.Full();
            }

            EmitIfDisplayMoved();
            return slot;
        }
    }

    /// <summary>Upstream <c>currentRouteLocked</c>: page, then overlay, then notification, else none.</summary>
    private InterlockChannel CurrentRouteLocked()
    {
        if (_pending is not { } request) return InterlockChannel.None;
        if (_isForegroundCapable()) return InterlockChannel.Page;
        var blind = _overlayBlind();
        var up = !blind && _overlay is not null && _overlay.IsPresented();
        var usable = !blind && _overlay is not null && _overlay.CanShow() && _overlayExhaustedFor != request.Id &&
                     !_otherCardOnScreen();
        if (up || usable) return InterlockChannel.Overlay;
        return _canNotify() ? InterlockChannel.Notification : InterlockChannel.None;
    }

    private HashSet<ApprovalDeadEnd> DeadEndsLocked()
    {
        var set = new HashSet<ApprovalDeadEnd>();
        if (!_canNotify()) set.Add(ApprovalDeadEnd.NotificationsBlocked);
        if (_overlayBlind()) set.Add(ApprovalDeadEnd.BackgroundOverlaySkipped);
        if (_otherCardOnScreen() && CurrentRouteLocked() == InterlockChannel.None)
            set.Add(ApprovalDeadEnd.QuestionCardOnScreen);
        return set;
    }

    private void EmitRoutingLocked(bool force)
    {
        var request = _pending;
        var via = CurrentRouteLocked();
        var key = new RoutingKey(request?.Id ?? NoneRequestId, via, _waiting.Count);
        if (!force && key == _lastRoutingKey) return;
        var wasOverlay = _lastRoutingKey?.Via == InterlockChannel.Overlay;
        _lastRoutingKey = key;
        _deadEndReason = request is not null && via == InterlockChannel.None ? ReasonFor(DeadEndsLocked()) : null;
        if (wasOverlay && via != InterlockChannel.Overlay) _overlay?.Withdraw();
        _onRouting
            (
             new Presentation
                 (
                  request, via, _waiting.Count,
                  via == InterlockChannel.None ? DeadEndsLocked() : new HashSet<ApprovalDeadEnd>()
                 )
            );
    }

    private void PruneExpiredLocked()
    {
        if (_pending is { } p && p.Prompt.DeadlineAtMs - _now() <= 0)
        {
            p.ParkHandoffWaiting = false;
            RememberSettledLocked(p.Prompt);
            _onRevokePresenters(p);
            if (p.Awaiting) p.Resolve(InterlockChoice.Expired);
            _pending = null;
        }

        if (_waiting.Count > 0)
        {
            var expired = _waiting.Where(r => r.Prompt.DeadlineAtMs - _now() <= 0).ToList();
            foreach (var r in expired)
            {
                r.ParkHandoffWaiting = false;
                _waiting.Remove(r);
            }

            foreach (var r in expired.Where(r => r.Awaiting)) r.Resolve(InterlockChoice.Expired);
        }

        _pending ??= TakeNextWaitingLocked();
    }

    private Request? TakeNextWaitingLocked()
    {
        while (_waiting.First is { } node)
        {
            _waiting.RemoveFirst();
            var next = node.Value;
            if (next.Prompt.DeadlineAtMs - _now() > 0) return next;
            if (next.Awaiting) next.Resolve(InterlockChoice.Expired);
        }

        return null;
    }

    private void RememberSettledLocked(ApprovalPrompt prompt)
    {
        _settled.AddLast(prompt);
        while (_settled.Count > SettledMemory) _settled.RemoveFirst();
    }

    private bool WasSettledLocked(ApprovalPrompt prompt)
    {
        return _settled.Any(p => p.SameQuestionAs(prompt));
    }

    private void Close(Request request)
    {
        lock (_lock)
        {
            if (!ReferenceEquals(_pending, request)) return;
            RememberSettledLocked(request.Prompt);
            _onRevokePresenters(request);
            CloseSlotLocked(request);
        }
    }

    private void CloseSlotLocked(Request request)
    {
        if (!ReferenceEquals(_pending, request)) return;
        _pending = TakeNextWaitingLocked();
        EmitRoutingLocked(true);
    }

    private HashSet<ApprovalDeadEnd>? NoRouteAtAll()
    {
        var notify = _canNotify();
        var overlayOk = !_overlayBlind() && _overlay?.CanShow() == true && !_otherCardOnScreen();
        if (_isForegroundCapable() || overlayOk || notify) return null;
        var set = new HashSet<ApprovalDeadEnd>();
        if (!notify) set.Add(ApprovalDeadEnd.NotificationsBlocked);
        if (_overlayBlind()) set.Add(ApprovalDeadEnd.BackgroundOverlaySkipped);
        if (_otherCardOnScreen()) set.Add(ApprovalDeadEnd.QuestionCardOnScreen);
        return set;
    }

    /// <summary>Wait at most the inline window (narrowed to the remaining deadline); no answer → AWAITING, the request stays.</summary>
    private async Task<InterlockChoice> WaitForAnswerAsync
        (Request request, bool parkHandoff, CancellationToken cancellationToken)
    {
        var budget = Math.Max(0L, Math.Min(_inlineWaitMs, request.Prompt.DeadlineAtMs - _now()));
        InterlockChoice? choice;
        var timedOut = false;
        try
        {
            choice = await request.Answer.WaitAsync(TimeSpan.FromMilliseconds(budget), cancellationToken);
        }
        catch (TimeoutException)
        {
            choice = null;
            timedOut = true;
        }
        finally
        {
            lock (_lock)
            {
                if (timedOut && parkHandoff && request.PeekAnswered() is null)
                {
                    // 内联等待超时但即将交接给停放续体：同一把锁内保持 Awaiting 并留下交接标记，
                    // 绝不留下 Awaiting=false 的空窗期。
                    request.ParkHandoffWaiting = true;
                    request.Awaiting = true;
                }
                else
                {
                    request.ParkHandoffWaiting = false;
                    request.Awaiting = false;
                }
            }
        }

        if (choice is null)
        {
            if (request.PeekAnswered() is { } answered)
            {
                Close(request);
                return answered;
            }

            return InterlockChoice.Awaiting;
        }

        Close(request);
        return choice.Value;
    }

    /// <summary>
    ///     Answer the displayed request (only that one; <paramref name="requestId" /> pins which). Returns whether it
    ///     answered one.
    /// </summary>
    public bool ResolveCurrent(InterlockChoice choice, int requestId = AnyRequest)
    {
        lock (_lock)
        {
            if (_pending is not { } request || (requestId != AnyRequest && request.Id != requestId)) return false;
            if (_now() >= request.Prompt.DeadlineAtMs)
            {
                ExpireIfCurrent(request.Id);
                return false;
            }
            var effective = choice.DowngradedFor(request.Prompt);
            if (request.ParkHandoffWaiting)
            {
                // 用户点击的是正在向停放续体交接的同一张活卡片：即使是易逝目标也不能丢，
                // 直接写入邮箱交给停放续体；交接标记在同一把锁内清掉。
                request.ParkHandoffWaiting = false;
                _lateAnswers.Put(request.Prompt, effective, request.Prompt.DeadlineAtMs);
                RememberSettledLocked(request.Prompt);
                _onRevokePresenters(request);
                CloseSlotLocked(request);
                return true;
            }

            // 锁定向量 tests/TestVectors/relay-approval.json 依赖“先结算、再判断迟到答案”的顺序：
            // 已结算问题在 Awaiting=false 时的迟到点击必须被丢弃，不得进入邮箱。交接窗口由
            // ParkHandoffWaiting 单独处理，不再依赖这里的顺序。
            RememberSettledLocked(request.Prompt);
            if (request.Awaiting)
                request.Resolve(effective);
            else
                RecordLate(request.Prompt, effective);
            _onRevokePresenters(request);
            CloseSlotLocked(request);
            return true;
        }
    }

    private void RecordLate(ApprovalPrompt prompt, InterlockChoice choice)
    {
        if (!choice.IsAnswer() || WasSettledLocked(prompt)) return;
        if (prompt.VolatileTarget)
        {
            if (prompt.TerminatesWhenAnswerDropped) _lateAnswers.PutDiscarded(prompt, prompt.DeadlineAtMs);
            return;
        }

        _lateAnswers.Put(prompt, choice.DowngradedFor(prompt), prompt.DeadlineAtMs);
    }

    public PendingSnapshot Snapshot()
    {
        lock (_lock)
        {
            PruneExpiredLocked();
            EmitRoutingLocked(false);
            return new PendingSnapshot(_pending, _waiting.Count);
        }
    }

    /// <summary>Clear everything (UI destroyed / user left): waiters get DENY, never an approval.</summary>
    public void CancelAll()
    {
        Request? current;
        List<Request> queued;
        lock (_lock)
        {
            _lateAnswers.Clear();
            current = _pending;
            _pending = null;
            queued = [.. _waiting];
            _waiting.Clear();
            if (current is not null) current.ParkHandoffWaiting = false;
            foreach (var r in queued) r.ParkHandoffWaiting = false;
            if (current is not null || queued.Count > 0)
            {
                foreach (var r in current is null ? queued : [.. queued, current]) RememberSettledLocked(r.Prompt);
                foreach (var r in queued) _onRevokePresenters(r);
                if (current is not null) _onRevokePresenters(current);
                EmitRoutingLocked(true);
            }
        }

        current?.Resolve(InterlockChoice.Deny);
        foreach (var r in queued.Where(r => r.Awaiting)) r.Resolve(InterlockChoice.Deny);
    }

    /// <summary>Upstream <c>reasonFor</c>: name the step the user can take.</summary>
    public static string ReasonFor(IReadOnlySet<ApprovalDeadEnd> deadEnds)
    {
        ArgumentNullException.ThrowIfNull(deadEnds);
        var sb = new StringBuilder("no_surface");
        if (deadEnds.Contains
                (ApprovalDeadEnd.NotificationsBlocked))
            sb.Append("; turn on notifications for this app in system settings");
        if (deadEnds.Contains
                (ApprovalDeadEnd.BackgroundOverlaySkipped))
            sb.Append("; end background mode or open the assistant page to answer");
        if (deadEnds.Contains
                (ApprovalDeadEnd.QuestionCardOnScreen))
            sb.Append("; a question card is on screen - answer it first and this can be asked again");
        if (deadEnds.Count == 0) sb.Append("; no presenter is available right now");
        return sb.ToString();
    }

    /// <summary>One pending question; every route presents the same instance and it settles once.</summary>
    public sealed class Request
    {
        private readonly TaskCompletionSource<InterlockChoice> _deferred = new
            (TaskCreationOptions.RunContinuationsAsynchronously);

        private volatile bool _awaiting;

        internal Request(int id, ApprovalPrompt prompt)
        {
            Id = id;
            Prompt = prompt;
        }

        public int Id { get; }

        public ApprovalPrompt Prompt { get; }

        public bool Awaiting
        {
            get => _awaiting;
            internal set => _awaiting = value;
        }

        /// <summary>
        ///     卡片正在由 <see cref="PresentForParkAsync" /> 交给停放续体（<see cref="PresentParkedAsync" />）接管：
        ///     期间 <see cref="Awaiting" /> 保持 true，点击按活卡片应答记入邮箱而不是被当作迟到答案丢弃。
        /// </summary>
        public bool ParkHandoffWaiting { get; set; }

        internal Task<InterlockChoice> Answer => _deferred.Task;

        internal void Resolve(InterlockChoice choice)
        {
            _deferred.TrySetResult(choice);
        }

        internal InterlockChoice? PeekAnswered()
        {
            return _deferred.Task.IsCompletedSuccessfully ? _deferred.Task.Result : null;
        }

        public bool Matches(ApprovalPrompt other)
        {
            return Prompt.SameQuestionAs(other);
        }
    }

    public sealed record PendingSnapshot(Request? Displayed, int WaitingCount);

    public sealed record Presentation
        (Request? Request, InterlockChannel Via, int WaitingCount, IReadOnlySet<ApprovalDeadEnd> DeadEnds);

    private readonly record struct RoutingKey(int RequestId, InterlockChannel Via, int Waiting);

    private abstract record Slot
    {
        public sealed record Displayed(Request Request, InterlockChannel Via) : Slot;

        public sealed record Queued(Request Request) : Slot;

        public sealed record Full : Slot;

        public sealed record Answered(InterlockChoice Choice) : Slot;
    }
}
