namespace DshMobile.Runtime.Hosting;

/// <summary>
/// 返回导航决策：交回原生出口，或在受限门户页内返回上一页。
/// </summary>
public enum PortalBackDecision { ExitToNative, GoBack }

/// <summary>
/// 受限门户页的失败类型。
/// </summary>
public enum PortalFailureKind { EngineMissing, AuthFailed, RendererGone, BlankTimeout, LoadError }

/// <summary>
/// 失败后的恢复动作：自动重试，或锁定并退回原生界面。
/// </summary>
public enum PortalRecoveryAction { AutoRetry, LockedNativeFallback }

/// <summary>
/// 一次失败记录的恢复结果。
/// </summary>
public sealed record PortalRecoveryOutcome(
    PortalRecoveryAction Action,
    int FailureCount,
    bool LockGeneration,
    string FailureReason);

/// <summary>
/// 受限门户页的返回策略：仅当历史地址在当前代理与当前代次下被放行时才允许在页内返回，
/// 其余情况一律交回原生出口且不停止 DSH。
/// </summary>
public static class PortalRecoveryPolicy
{
    /// <summary>
    /// 判断返回动作：空历史、含 nonce 的启动票据页、跨源地址或代次不一致时交回原生出口。
    /// </summary>
    public static PortalBackDecision DecideBack(bool isCurrent, string? previousUrl, int port,
        WebGeneration bound, WebGeneration current)
    {
        // 非当前页、无历史地址直接交回原生出口。
        if (!isCurrent || string.IsNullOrEmpty(previousUrl)) return PortalBackDecision.ExitToNative;

        // 复用导航策略：启动票据页（含 nonce）、跨源地址、代次不一致等都会被拒绝。
        return PortalNavigation.Decide(previousUrl, PortalRequestKind.Navigate, port, bound, current, null, false)
            == PortalDecision.Allow
            ? PortalBackDecision.GoBack
            : PortalBackDecision.ExitToNative;
    }
}

/// <summary>
/// 跟踪受限门户页在各代次下的失败次数与锁定状态，并记录回收草稿提示。
/// </summary>
public sealed class PortalRecoveryTracker
{
    /// <summary>
    /// 默认允许的自动恢复次数上限。
    /// </summary>
    public const int DefaultMaxAutoRecoveries = 2;

    private readonly int _maxAutoRecoveries;

    /// <summary>
    /// 创建恢复跟踪器；自动恢复次数上限必须为非负数。
    /// </summary>
    public PortalRecoveryTracker(int maxAutoRecoveries = DefaultMaxAutoRecoveries)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxAutoRecoveries);
        _maxAutoRecoveries = maxAutoRecoveries;
    }

    /// <summary>
    /// 当前绑定的代次。
    /// </summary>
    public WebGeneration Generation { get; private set; }

    /// <summary>
    /// 当前代次累计的失败次数。
    /// </summary>
    public int FailureCount { get; private set; }

    /// <summary>
    /// 当前代次是否已锁定为原生降级。
    /// </summary>
    public bool IsLocked { get; private set; }

    /// <summary>
    /// 是否有待展示的回收草稿提示。
    /// </summary>
    public bool RecycledDraftNoticePending { get; private set; }

    /// <summary>
    /// 开始一次导航：代次变化时切换代次并清零失败计数与锁定状态；
    /// 回收草稿提示保留到首次提交或显式消费。
    /// </summary>
    public void BeginNavigation(WebGeneration generation)
    {
        if (generation == Generation) return;

        Generation = generation;
        FailureCount = 0;
        IsLocked = false;
    }

    /// <summary>
    /// 首帧已提交，清除回收草稿提示。
    /// </summary>
    public void MarkCommitted()
    {
        RecycledDraftNoticePending = false;
    }

    /// <summary>
    /// 标记渲染器已被回收，待展示回收草稿提示。
    /// </summary>
    public void MarkRecycled()
    {
        RecycledDraftNoticePending = true;
    }

    /// <summary>
    /// 消费回收草稿提示：有待展示提示时清除并返回 true，否则返回 false。
    /// </summary>
    public bool ConsumeRecycledNotice()
    {
        if (!RecycledDraftNoticePending) return false;

        RecycledDraftNoticePending = false;
        return true;
    }

    /// <summary>
    /// 记录一次失败：代次变化时先切换代次并重置计数与锁定；
    /// 引擎缺失或认证失败立即锁定，失败次数超过上限时也锁定。
    /// </summary>
    public PortalRecoveryOutcome RecordFailure(WebGeneration generation, PortalFailureKind kind)
    {
        if (generation != Generation)
        {
            Generation = generation;
            FailureCount = 0;
            IsLocked = false;
        }

        FailureCount++;
        var reason = kind.ToString();
        if (kind is PortalFailureKind.EngineMissing or PortalFailureKind.AuthFailed ||
            FailureCount > _maxAutoRecoveries)
        {
            IsLocked = true;
            return new PortalRecoveryOutcome(PortalRecoveryAction.LockedNativeFallback, FailureCount, true, reason);
        }

        return new PortalRecoveryOutcome(PortalRecoveryAction.AutoRetry, FailureCount, false, reason);
    }

    /// <summary>
    /// 用户显式重载或换代次时重置失败计数与锁定状态；传入代次时同时更新当前代次。
    /// </summary>
    public void Reset(WebGeneration? generation = null)
    {
        FailureCount = 0;
        IsLocked = false;
        if (generation is { } next) Generation = next;
    }
}
