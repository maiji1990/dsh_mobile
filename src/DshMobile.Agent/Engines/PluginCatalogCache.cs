#region

using DshMobile.Agent.Domain;

#endregion

namespace DshMobile.Agent.Engines;

/// <summary>
///     远端 npm 包详情的有界缓存（A4）：详情页首屏不再被 registry 往返阻塞，
///     命中时直接复用，未命中或过期才联网；其它失败不写成功缓存，避免把一次网络故障固化。
///     仅超时另走短 TTL 负缓存：短时间内不重复打 registry，过期后允许复查。
/// </summary>
public interface IPluginCatalogCache
{
    /// <summary>读取未过期的缓存详情；没有或已过期返回 <see langword="null" />。</summary>
    PluginCatalogDetailView? TryGet(string packageName);

    /// <summary>写入缓存；包名非法时忽略。</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1716:Identifiers should not match keywords",
        Justification = "Set is the established cache verb in this C#-only codebase and mirrors the in-memory cache API.")]
    void Set(string packageName, PluginCatalogDetailView detail);

    /// <summary>读取未过期的超时负缓存；没有或已过期返回 <see langword="null" />。</summary>
    DshFailure? TryGetFailure(string packageName)
    {
        return null;
    }

    /// <summary>写入超时负缓存；调用方必须只在确认是超时（非用户/调用方取消）时调用。</summary>
    void SetFailure(string packageName, DshFailure failure)
    {
    }

    /// <summary>丢弃某个包的成功与失败缓存。</summary>
    void Invalidate(string packageName);
}

/// <summary>进程内实现：成功 15 分钟 TTL、超时短 TTL，两个字典均有容量上限，超过时丢弃最早写入的条目。</summary>
public sealed class PluginCatalogCache : IPluginCatalogCache
{
    private const int MaxEntries = 64;

    /// <summary>成功详情默认复用窗口：15 分钟足以覆盖一次浏览，又不会让「有更新」长期失真。</summary>
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(15);

    /// <summary>超时负缓存默认窗口：足够避免同一详情页反复等待，又能在网络恢复后尽快复查。</summary>
    public static readonly TimeSpan DefaultFailureTtl = TimeSpan.FromSeconds(30);

    private readonly Dictionary<string, (PluginCatalogDetailView Detail, DateTimeOffset At)> _entries =
        new(StringComparer.Ordinal);

    private readonly TimeSpan _failureTtl;

    private readonly Dictionary<string, (DshFailure Failure, DateTimeOffset At)> _failures =
        new(StringComparer.Ordinal);

    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _ttl;

    public PluginCatalogCache
    (
        TimeSpan? ttl = null,
        TimeSpan? failureTtl = null,
        TimeProvider? timeProvider = null
    )
    {
        _ttl = ttl ?? DefaultTtl;
        _failureTtl = failureTtl ?? DefaultFailureTtl;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public PluginCatalogDetailView? TryGet(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return null;
        lock (_gate)
        {
            if (!_entries.TryGetValue(packageName, out var entry)) return null;
            if (_timeProvider.GetUtcNow() - entry.At >= _ttl)
            {
                _entries.Remove(packageName);
                return null;
            }

            return entry.Detail;
        }
    }

    public DshFailure? TryGetFailure(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return null;
        lock (_gate)
        {
            if (!_failures.TryGetValue(packageName, out var entry)) return null;
            if (_timeProvider.GetUtcNow() - entry.At >= _failureTtl)
            {
                _failures.Remove(packageName);
                return null;
            }

            return entry.Failure;
        }
    }

    public void Set(string packageName, PluginCatalogDetailView? detail)
    {
        if (string.IsNullOrWhiteSpace(packageName) || detail is null) return;
        lock (_gate)
        {
            _failures.Remove(packageName);
            if (_entries.Count >= MaxEntries && !_entries.ContainsKey(packageName)) EvictOldest(_entries);
            _entries[packageName] = (detail, _timeProvider.GetUtcNow());
        }
    }

    public void SetFailure(string packageName, DshFailure? failure)
    {
        if (string.IsNullOrWhiteSpace(packageName) || failure is null) return;
        lock (_gate)
        {
            // 失败代表当前状态不可用：不让之前的成功详情继续掩盖它。
            _entries.Remove(packageName);
            if (_failures.Count >= MaxEntries && !_failures.ContainsKey(packageName)) EvictOldest(_failures);
            _failures[packageName] = (failure, _timeProvider.GetUtcNow());
        }
    }

    public void Invalidate(string packageName)
    {
        if (string.IsNullOrWhiteSpace(packageName)) return;
        lock (_gate)
        {
            _entries.Remove(packageName);
            _failures.Remove(packageName);
        }
    }

    private static void EvictOldest<TValue>(Dictionary<string, (TValue Value, DateTimeOffset At)> entries)
    {
        var oldest = entries.MinBy(static pair => pair.Value.At).Key;
        if (oldest is not null) entries.Remove(oldest);
    }
}

/// <summary>无缓存实现（测试与不支持缓存的组合根使用）。</summary>
public sealed class NullPluginCatalogCache : IPluginCatalogCache
{
    public static readonly NullPluginCatalogCache Instance = new();

    public PluginCatalogDetailView? TryGet(string packageName)
    {
        return null;
    }

    public void Set(string packageName, PluginCatalogDetailView detail)
    {
    }

    public DshFailure? TryGetFailure(string packageName)
    {
        return null;
    }

    public void SetFailure(string packageName, DshFailure failure)
    {
    }

    public void Invalidate(string packageName)
    {
    }
}
