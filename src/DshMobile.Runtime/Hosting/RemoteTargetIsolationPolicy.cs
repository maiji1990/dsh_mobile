namespace DshMobile.Runtime.Hosting;

/// <summary>
/// 远程目标隔离判定的稳定错误码常量。
/// </summary>
public static class RemoteIsolationCodes
{
    /// <summary>所有必需隔离维度均已证明，允许放行。</summary>
    public const string Verified = "REMOTE_ISOLATION_VERIFIED";

    /// <summary>仅凭不同的回环端口不足以证明隔离。</summary>
    public const string PortOnlyInsufficient = "REMOTE_ISOLATION_PORT_ONLY_INSUFFICIENT";

    /// <summary>隔离证明不完整，缺少必要维度。</summary>
    public const string ProofIncomplete = "REMOTE_ISOLATION_PROOF_INCOMPLETE";

    /// <summary>目标与本机共享持久化存储域，禁止放行。</summary>
    public const string SharedPersistenceDomain = "REMOTE_SHARED_PERSISTENCE_DOMAIN";

    /// <summary>远程内嵌页面默认关闭，且缺少真机证据时保持关闭。</summary>
    public const string EmbeddedDisabled = "REMOTE_EMBEDDED_DISABLED";

    /// <summary>远程目标禁止使用本机中继。</summary>
    public const string RelayForbidden = "REMOTE_RELAY_FORBIDDEN";

    /// <summary>延迟文件回调指向过期目标或过期代次。</summary>
    public const string CallbackStaleTarget = "REMOTE_CALLBACK_STALE_TARGET";

    /// <summary>通知入口指向过期目标或过期代次。</summary>
    public const string NotificationStaleTarget = "REMOTE_NOTIFICATION_STALE_TARGET";

    /// <summary>操作成功。</summary>
    public const string Ok = "OK";
}

/// <summary>
/// 远程隔离能力声明，描述各隔离维度是否已得到证明。
/// </summary>
public sealed record RemoteIsolationCapabilities(
    bool DifferentLoopbackPortOnly,
    bool CookieIsolated,
    bool DomStorageIsolated,
    bool CacheIsolated,
    bool ServiceWorkerIsolated,
    bool WebSocketIsolated,
    bool DownloadCallbackIsolated,
    bool HasSharedPersistenceDomain,
    bool MutuallyExclusiveCleared)
{
    /// <summary>默认未验证能力：所有隔离域均未证明，仅能区别回环端口。</summary>
    public static RemoteIsolationCapabilities DefaultUnverified { get; } = new(
        DifferentLoopbackPortOnly: true,
        CookieIsolated: false,
        DomStorageIsolated: false,
        CacheIsolated: false,
        ServiceWorkerIsolated: false,
        WebSocketIsolated: false,
        DownloadCallbackIsolated: false,
        HasSharedPersistenceDomain: false,
        MutuallyExclusiveCleared: false);

    /// <summary>仅不同回环端口：明确表征不得据此认定任何隔离域已隔离。</summary>
    public static RemoteIsolationCapabilities LoopbackPortOnly { get; } = DefaultUnverified;
}

/// <summary>
/// 隔离判定结果。
/// </summary>
public sealed record RemoteIsolationAssessment(
    bool IsAllowed,
    string ReasonCode,
    IReadOnlyList<string> MissingDimensions,
    string Message);

/// <summary>
/// 纯静态的远程目标隔离判定策略。
/// </summary>
public static class RemoteTargetIsolationPolicy
{
    private static readonly string[] IsolationDimensionNames =
    [
        "Cookie",
        "DomStorage",
        "Cache",
        "ServiceWorker",
        "WebSocket",
        "DownloadCallback",
    ];

    /// <summary>
    /// 判定浏览器侧隔离是否足以放行远程目标。
    /// </summary>
    public static RemoteIsolationAssessment EvaluateBrowserIsolation(RemoteIsolationCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);

        var missing = CollectMissingDimensions(capabilities);

        if (capabilities.HasSharedPersistenceDomain)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: false,
                ReasonCode: RemoteIsolationCodes.SharedPersistenceDomain,
                MissingDimensions: missing,
                Message: "远程目标与本机共享持久化存储域，禁止放行。");
        }

        if (missing.Count == 0)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: true,
                ReasonCode: RemoteIsolationCodes.Verified,
                MissingDimensions: missing,
                Message: "全部隔离维度均已证明，允许放行远程目标。");
        }

        var allowedByMutualExclusion = capabilities.MutuallyExclusiveCleared
            && !capabilities.HasSharedPersistenceDomain
            && capabilities.WebSocketIsolated
            && capabilities.DownloadCallbackIsolated;

        if (allowedByMutualExclusion)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: true,
                ReasonCode: RemoteIsolationCodes.Verified,
                MissingDimensions: missing,
                Message: "浏览器按目标严格互斥并在切换时清空站点状态，且长连接与下载回调已隔离，允许放行远程目标。");
        }

        // 仅不同回环端口绝不能视为 Cookie、DOM 存储、缓存或 Service Worker 已隔离。
        if (capabilities.DifferentLoopbackPortOnly)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: false,
                ReasonCode: RemoteIsolationCodes.PortOnlyInsufficient,
                MissingDimensions: missing,
                Message: "仅凭不同的回环端口不足以证明隔离，禁止放行远程目标。");
        }

        return new RemoteIsolationAssessment(
            IsAllowed: false,
            ReasonCode: RemoteIsolationCodes.ProofIncomplete,
            MissingDimensions: missing,
            Message: "隔离证明不完整，缺少必要隔离维度，禁止放行远程目标。");
    }

    /// <summary>
    /// 判定远程内嵌页面的隔离是否允许放行，默认关闭且需要真机证据。
    /// </summary>
    public static RemoteIsolationAssessment EvaluateEmbeddedIsolation(
        RemoteIsolationCapabilities capabilities,
        bool hasPhysicalDeviceEvidence)
    {
        ArgumentNullException.ThrowIfNull(capabilities);

        var missing = CollectMissingDimensions(capabilities);

        if (!hasPhysicalDeviceEvidence)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: false,
                ReasonCode: RemoteIsolationCodes.EmbeddedDisabled,
                MissingDimensions: missing,
                Message: "远程内嵌页面默认关闭，缺少真机证据时保持关闭。");
        }

        if (capabilities.HasSharedPersistenceDomain)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: false,
                ReasonCode: RemoteIsolationCodes.SharedPersistenceDomain,
                MissingDimensions: missing,
                Message: "远程目标与本机共享持久化存储域，禁止放行远程内嵌页面。");
        }

        // 远程内嵌场景不接受仅靠互斥清空单独放行，必须六项隔离全部证明。
        if (missing.Count == 0)
        {
            return new RemoteIsolationAssessment(
                IsAllowed: true,
                ReasonCode: RemoteIsolationCodes.Verified,
                MissingDimensions: missing,
                Message: "全部隔离维度与真机证据均已具备，允许放行远程内嵌页面。");
        }

        return new RemoteIsolationAssessment(
            IsAllowed: false,
            ReasonCode: RemoteIsolationCodes.ProofIncomplete,
            MissingDimensions: missing,
            Message: "远程内嵌页面隔离证明不完整，缺少必要隔离维度，保持关闭。");
    }

    /// <summary>
    /// 判定是否可为指定目标授予本机中继权限。
    /// </summary>
    public static bool CanGrantLocalRelay(bool isRemoteTarget) => !isRemoteTarget;

    /// <summary>
    /// 授权本机中继，远程目标恒被拒绝。
    /// </summary>
    public static (bool Allowed, string ReasonCode) AuthorizeLocalRelay(bool isRemoteTarget) =>
        isRemoteTarget
            ? (false, RemoteIsolationCodes.RelayForbidden)
            : (true, RemoteIsolationCodes.Ok);

    private static List<string> CollectMissingDimensions(RemoteIsolationCapabilities capabilities)
    {
        var flags = new[]
        {
            capabilities.CookieIsolated,
            capabilities.DomStorageIsolated,
            capabilities.CacheIsolated,
            capabilities.ServiceWorkerIsolated,
            capabilities.WebSocketIsolated,
            capabilities.DownloadCallbackIsolated,
        };

        var missing = new List<string>(IsolationDimensionNames.Length);
        for (var index = 0; index < flags.Length; index++)
        {
            if (!flags[index])
            {
                missing.Add(IsolationDimensionNames[index]);
            }
        }

        return missing;
    }
}

/// <summary>
/// 远程目标租约，描述切换后生效的目标、代次与权限约束。
/// </summary>
public sealed record RemoteTargetLease(
    string TargetId,
    long Generation,
    bool RelayAllowed,
    bool StopsLocalTasks);

/// <summary>
/// 三目标切换与回调代次隔离协调器，全部状态由锁保护。
/// </summary>
public sealed class RemoteTargetIsolationCoordinator
{
    /// <summary>本机目标键。</summary>
    public const string LocalTargetId = "local";

    private readonly Lock _gate = new();
    private string _activeTargetId = LocalTargetId;
    private long _generation;

    /// <summary>当前活跃目标标识，无远程目标时为 <see cref="LocalTargetId"/>。</summary>
    public string ActiveTargetId
    {
        get
        {
            lock (_gate)
            {
                return _activeTargetId;
            }
        }
    }

    /// <summary>当前活跃远程目标标识，无远程目标时为 null。</summary>
    public string? ActiveRemoteTargetId
    {
        get
        {
            lock (_gate)
            {
                return _activeTargetId == LocalTargetId ? null : _activeTargetId;
            }
        }
    }

    /// <summary>当前代次，每次切换、中断或断连均单调递增。</summary>
    public long CurrentGeneration
    {
        get
        {
            lock (_gate)
            {
                return _generation;
            }
        }
    }

    /// <summary>远程切换是否停止本机任务，恒为 false。</summary>
    public bool LocalTaskStoppedByRemoteSwitch => false;

    /// <summary>
    /// 切换到指定远程目标并递增代次，旧目标在锁外撤销。
    /// </summary>
    public RemoteTargetLease SwitchRemoteTarget(string targetId, Action? revokePrevious = null)
    {
        if (string.IsNullOrWhiteSpace(targetId))
        {
            throw new ArgumentException("远程目标标识不能为空。", nameof(targetId));
        }

        if (string.Equals(targetId, LocalTargetId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("远程目标标识不能与本机目标相同。", nameof(targetId));
        }

        long generation;
        lock (_gate)
        {
            _generation++;
            generation = _generation;
            _activeTargetId = targetId;
        }

        revokePrevious?.Invoke();

        return new RemoteTargetLease(
            TargetId: targetId,
            Generation: generation,
            RelayAllowed: false,
            StopsLocalTasks: false);
    }

    /// <summary>
    /// 中断或断连远程目标；仅当未指定目标或指定目标为当前活跃远程目标时生效。
    /// </summary>
    public long InterruptOrDisconnectRemote(string? targetId = null, Action? revokeCurrent = null)
    {
        long generation;
        var applied = false;
        lock (_gate)
        {
            if (targetId is not null
                && (_activeTargetId == LocalTargetId
                    || !string.Equals(targetId, _activeTargetId, StringComparison.Ordinal)))
            {
                return _generation;
            }

            _generation++;
            generation = _generation;
            _activeTargetId = LocalTargetId;
            applied = true;
        }

        if (applied)
        {
            revokeCurrent?.Invoke();
        }

        return generation;
    }

    /// <summary>
    /// 校验延迟文件回调是否仍属于当前目标与当前代次。
    /// </summary>
    public (bool Allowed, string ReasonCode) ValidateDelayedFileCallback(string targetId, long generation)
    {
        lock (_gate)
        {
            return IsMatchingTargetLocked(targetId, generation)
                ? (true, RemoteIsolationCodes.Ok)
                : (false, RemoteIsolationCodes.CallbackStaleTarget);
        }
    }

    /// <summary>
    /// 解析通知入口，过期或跨目标的旧通知绝不误导流到新目标。
    /// </summary>
    public (bool Allowed, string ReasonCode, string? TargetId) ResolveNotificationEntry(string targetId, long generation)
    {
        lock (_gate)
        {
            return IsMatchingTargetLocked(targetId, generation)
                ? (true, RemoteIsolationCodes.Ok, targetId)
                : (false, RemoteIsolationCodes.NotificationStaleTarget, null);
        }
    }

    /// <summary>在已持有锁的前提下判定目标与代次是否均与当前状态一致。</summary>
    private bool IsMatchingTargetLocked(string targetId, long generation) =>
        !string.IsNullOrEmpty(targetId)
        && string.Equals(targetId, _activeTargetId, StringComparison.Ordinal)
        && generation == _generation;
}
