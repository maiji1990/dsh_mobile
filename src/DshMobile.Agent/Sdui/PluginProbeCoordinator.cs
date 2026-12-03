#region

using DshMobile.Agent.Domain;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>一次后台只读试跑的状态（ADR-0042）。</summary>
public enum PluginProbeState
{
    /// <summary>正在探测。</summary>
    Running,

    /// <summary>至少一个数据源可用（或没有可探测源）。</summary>
    Succeeded,

    /// <summary>全部已尝试的数据源都以协议/输入错误失败：面板应显示页级降级。</summary>
    AllFailed
}

/// <summary>探测快照：只含计数、稳定键与已脱敏诊断，不含插件内容。</summary>
public sealed record PluginProbeSnapshot
(
    string PackageName,
    string? Version,
    string DocumentKey,
    PluginProbeState State,
    int SourceCount,
    int FailureCount,
    IReadOnlyList<string> Diagnostics,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt
);

/// <summary>
///     应用级只读试跑协调器（ADR-0042）：派生落盘后异步探测，同包单飞、页面销毁不取消，
///     完成时通过 <see cref="StateChanged" /> 回填；结果只驻内存，不写入缓存。
/// </summary>
public sealed class PluginProbeCoordinator : IDisposable
{
    /// <summary>面板「重试」按钮使用的保留动作 ID（render item 内部使用，不出现在文档里）。</summary>
    public const string RetryActionId = "plugin_sdui.retry_probe";

    /// <summary>探测完成后的复用窗口：窗口内重开面板直接复用结果，不重复压插件。</summary>
    public static readonly TimeSpan DefaultCompletedTtl = TimeSpan.FromMinutes(10);

    private readonly TimeSpan _completedTtl;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private readonly IDshGateway _gateway;
    private readonly int _maxConcurrency;
    private readonly Action<string>? _note;
    private int _disposed;

    public PluginProbeCoordinator
    (
        IDshGateway gateway,
        Action<string>? note = null,
        TimeSpan? completedTtl = null,
        int maxConcurrency = PluginSduiProbe.DefaultMaxConcurrency
    )
    {
        ArgumentNullException.ThrowIfNull(gateway);
        _gateway = gateway;
        _note = note;
        _completedTtl = completedTtl is { } ttl && ttl > TimeSpan.Zero ? ttl : DefaultCompletedTtl;
        _maxConcurrency = maxConcurrency < 1 ? 1 : maxConcurrency;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _disposeCts.Cancel();
        _disposeCts.Dispose();
        Clear();
    }

    /// <summary>探测完成（或开始）时触发；回调在后台线程执行，宿主自行切主线程。</summary>
    public event Action<PluginProbeSnapshot>? StateChanged;

    /// <summary>读取某包/版本的最近快照；没有则返回空。</summary>
    public PluginProbeSnapshot? TryGet(string packageName, string? version)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(EntryKey(packageName, version), out var entry)
                       ? entry.Snapshot
                       : null;
        }
    }

    /// <summary>
    ///     为一份刚落盘的文档启动探测；同键在跑时直接返回进行中的快照，已完成且在 TTL 内也直接复用。
    ///     <paramref name="force" /> 用于「重试」：忽略已完成结果，但仍在跑时不重复启动。
    /// </summary>
    public PluginProbeSnapshot Start
    (
        string packageName,
        string? version,
        PluginSduiDocument document,
        bool force = false
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packageName);
        ArgumentNullException.ThrowIfNull(document);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        var documentKey = DocumentKey(document);
        var entryKey = EntryKey(packageName, version);
        PluginProbeSnapshot snapshot;
        lock (_gate)
        {
            if (_entries.TryGetValue(entryKey, out var existing))
            {
                if (existing.Snapshot.State == PluginProbeState.Running &&
                    string.Equals(existing.Snapshot.DocumentKey, documentKey, StringComparison.Ordinal))
                    return existing.Snapshot;

                var completedAt = existing.Snapshot.CompletedAt ?? existing.Snapshot.StartedAt;
                if (!force &&
                    string.Equals(existing.Snapshot.DocumentKey, documentKey, StringComparison.Ordinal) &&
                    existing.Snapshot.State != PluginProbeState.Running &&
                    DateTimeOffset.UtcNow - completedAt < _completedTtl)
                    return existing.Snapshot;
            }

            snapshot = new PluginProbeSnapshot
                (
                 packageName,
                 version,
                 documentKey,
                 PluginProbeState.Running,
                 0,
                 0,
                 [],
                 DateTimeOffset.UtcNow,
                 null
                );
            _entries[entryKey] = new Entry(snapshot);
        }

        _ = RunAsync(entryKey, packageName, version, documentKey, document);

        // 探测可能在 RunAsync 的首个 await 处同步完成（本地网关/假实现）：返回最新快照，
        // 避免调用方用刚构造的 Running 覆盖已完成的终态。
        lock (_gate)
        {
            return _entries.TryGetValue(entryKey, out var latest) ? latest.Snapshot : snapshot;
        }
    }

    /// <summary>丢弃某个包的全部探测状态（卸载、禁用或版本变化时调用）。</summary>
    public void Invalidate(string packageName)
    {
        lock (_gate)
        {
            foreach (var key in _entries
                               .Where
                                    (pair => string.Equals
                                         (pair.Value.Snapshot.PackageName, packageName, StringComparison.Ordinal)
                                    )
                               .Select(pair => pair.Key)
                               .ToArray())
                _entries.Remove(key);
        }
    }

    /// <summary>丢弃全部探测状态（DSH 重启、作用域释放）。</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    private async Task RunAsync
    (
        string entryKey,
        string packageName,
        string? version,
        string documentKey,
        PluginSduiDocument document
    )
    {
        var clock = Stopwatch.GetTimestamp();
        PluginProbeSnapshot snapshot;
        try
        {
            var result = await PluginSduiProbe.ProbeAsync
                                               (
                                                document,
                                                _gateway,
                                                null,
                                                null,
                                                _maxConcurrency,
                                                _disposeCts.Token
                                               )
                                              .ConfigureAwait(false);
            var state = result.AllFailed ? PluginProbeState.AllFailed : PluginProbeState.Succeeded;
            snapshot = new PluginProbeSnapshot
                (
                 packageName,
                 version,
                 documentKey,
                 state,
                 result.RpcSourceCount,
                 result.FailureCount,
                 result.Diagnostics,
                 DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(clock),
                 DateTimeOffset.UtcNow
                );
        }
        catch (OperationCanceledException)
        {
            // 作用域释放：不再回填，也不留半截状态。
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _ = ex;
            snapshot = new PluginProbeSnapshot
                (
                 packageName,
                 version,
                 documentKey,
                 PluginProbeState.AllFailed,
                 0,
                 0,
                 ["只读试跑异常（内部错误）。"],
                 DateTimeOffset.UtcNow - Stopwatch.GetElapsedTime(clock),
                 DateTimeOffset.UtcNow
                );
        }

        lock (_gate)
        {
            if (!_entries.TryGetValue(entryKey, out var current) ||
                !string.Equals(current.Snapshot.DocumentKey, documentKey, StringComparison.Ordinal))
                // 探测期间文档已变化（重新派生/版本切换）：迟到结果直接丢弃。
                return;

            _entries[entryKey] = new Entry(snapshot);
        }

        _note?.Invoke
            (
             $"plugin_sdui.probe pkg={packageName} version={version ?? "-"} state={snapshot.State} " +
             $"total={snapshot.SourceCount} failed={snapshot.FailureCount} " +
             $"ms={Stopwatch.GetElapsedTime(clock).TotalMilliseconds:F0}"
            );

        try
        {
            StateChanged?.Invoke(snapshot);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 订阅方异常不得影响探测协调器。
            _ = ex;
        }
    }

    private static string EntryKey(string packageName, string? version)
    {
        return string.Concat(packageName, "@", version ?? "-");
    }

    /// <summary>
    ///     文档结构键：用于丢弃迟到的探测结果。只含包名、版本、契约指纹、数据源与页签结构，
    ///     不含数据内容。
    /// </summary>
    public static string DocumentKey(PluginSduiDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var sources = string.Join
            (
             ",",
             (document.Sources ?? []).Select
                 (source =>
                      string.Concat(source.Id, ":", source.Endpoint ?? source.Namespace ?? "-", ":", source.AutoLoad)
                 )
            );
        var tabs = string.Join
            (
             ",",
             (document.Tabs ?? []).Select(tab => string.Concat(tab.Id, ":", tab.Blocks?.Count ?? 0))
            );
        var payload = string.Join
            (
             "|",
             document.PluginPackage ?? string.Empty,
             document.PluginVersion ?? string.Empty,
             document.ContractHash ?? "-",
             sources,
             tabs
            );
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)))[..16];
    }

    private sealed record Entry(PluginProbeSnapshot Snapshot);
}
