using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using Microsoft.Extensions.Time.Testing;

namespace DshMobile.Agent.Tests.Engines;

/// <summary>插件详情 npm 元数据缓存：成功 15 分钟 TTL、超时短 TTL 负缓存、有界与失效。</summary>
public sealed class PluginCatalogCacheTests
{
    private const string PackageName = "@thirdparty/demo-plugin";

    [Fact]
    public void SuccessDetail_UsesFifteenMinuteTtl_AndExpiresAtBoundary()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache(timeProvider: time);

        cache.Set(PackageName, Detail(PackageName));
        time.Advance(TimeSpan.FromMinutes(15) - TimeSpan.FromSeconds(1));
        Assert.NotNull(cache.TryGet(PackageName));

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(cache.TryGet(PackageName));
    }

    [Fact]
    public void TimeoutFailure_UsesShortTtl_AndAllowsRetryAfterExpiry()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache(timeProvider: time);
        var timeout = new DshFailure(DshFailureCode.Timeout, "plugins.catalog_detail_timeout", Retryable: true);

        cache.SetFailure(PackageName, timeout);

        time.Advance(PluginCatalogCache.DefaultFailureTtl - TimeSpan.FromSeconds(1));
        var cached = cache.TryGetFailure(PackageName);
        Assert.NotNull(cached);
        Assert.Equal(DshFailureCode.Timeout, cached!.Code);
        Assert.Equal("plugins.catalog_detail_timeout", cached.DiagnosticKey);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(cache.TryGetFailure(PackageName));
    }

    [Fact]
    public void FailureReplacesSuccess_AndInvalidateClearsBoth()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache(timeProvider: time);
        var timeout = new DshFailure(DshFailureCode.Timeout, "plugins.catalog_detail_timeout", Retryable: true);

        cache.Set(PackageName, Detail(PackageName));
        cache.SetFailure(PackageName, timeout);
        Assert.Null(cache.TryGet(PackageName));
        Assert.NotNull(cache.TryGetFailure(PackageName));

        cache.Invalidate(PackageName);
        Assert.Null(cache.TryGet(PackageName));
        Assert.Null(cache.TryGetFailure(PackageName));

        // 成功写入同样要清掉同包的旧超时负缓存。
        cache.SetFailure(PackageName, timeout);
        cache.Set(PackageName, Detail(PackageName));
        Assert.NotNull(cache.TryGet(PackageName));
        Assert.Null(cache.TryGetFailure(PackageName));
    }

    [Fact]
    public void FailureCache_IsBounded_AndEvictsOldest()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache(timeProvider: time);
        var timeout = new DshFailure(DshFailureCode.Timeout, "plugins.catalog_detail_timeout", Retryable: true);

        for (var index = 0; index < 65; index++)
        {
            cache.SetFailure($"pkg-{index}", timeout);
        }

        Assert.Null(cache.TryGetFailure("pkg-0"));
        Assert.NotNull(cache.TryGetFailure("pkg-64"));
    }

    private static PluginCatalogDetailView Detail(string packageName) => new(
        PackageName: packageName,
        LatestVersion: "1.0.0",
        Description: "demo",
        ReadmeMarkdown: null,
        Keywords: [],
        License: "MIT",
        Author: null,
        HomepageUrl: null,
        RepositoryUrl: null,
        NpmUrl: null,
        AvailableVersions: ["1.0.0"],
        IsOfficialScope: false,
        HasBundleManifest: true,
        HasCustomWebUi: false,
        RecommendedInstallSpec: $"{packageName}@1.0.0");
}
