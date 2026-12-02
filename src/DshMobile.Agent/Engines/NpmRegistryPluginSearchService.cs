#region

using DshMobile.Agent.Domain;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;

#endregion

namespace DshMobile.Agent.Engines;

/// <summary>
///     基于官方 npm Registry HTTPS Search API（<c>https://registry.npmjs.org/-/v1/search</c>）的纯托管远端插件搜索服务：
///     严格固定 HTTPS 主机、白名单过滤非法包名、全链路 STJ Source-Gen 反序列化（Trim/AOT 安全）并对诊断信息脱敏。
/// </summary>
public sealed class NpmRegistryPluginSearchService : IPluginCatalogSearch, IDisposable
{
    /// <summary>当用户未输入关键词时使用的默认推荐发现搜索词。</summary>
    public const string DefaultDiscoveryQuery = "@deepseek-ai/dsh";

    private const string RegistryHost = "registry.npmjs.org";
    private const string SearchEndpointBase = "https://registry.npmjs.org/-/v1/search";
    private const string PackageEndpointBase = "https://registry.npmjs.org";
    private const int MinLimit = 1;
    private const int MaxLimit = 30;
    private const int MaxKeywordsPerEntry = 8;
    private const int MaxDescriptionLength = 240;
    private const int MaxReadmeLength = 64 * 1024;
    private const int MaxAvailableVersions = 15;
    private const int MaxConcurrentVersionLookups = 4;
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(12);
    private readonly bool _disposeClient;

    private readonly HttpClient _httpClient;
    private readonly TimeSpan _requestTimeout;
    private int _disposed;

    /// <summary>使用默认安全 <see cref="HttpClient" /> 配置构造远端插件搜索服务。</summary>
    public NpmRegistryPluginSearchService()
        : this(CreateDefaultHttpClient(), true, DefaultTimeout)
    {
    }

    /// <summary>使用外部注入的 <see cref="HttpClient" /> 构造远端插件搜索服务（便于连接复用或离线测试）。</summary>
    public NpmRegistryPluginSearchService(HttpClient httpClient, bool disposeClient = false)
        : this(httpClient, disposeClient, DefaultTimeout)
    {
    }

    /// <summary>供单元测试注入自定义消息处理器与超时时间。</summary>
    internal NpmRegistryPluginSearchService
    (
        HttpMessageHandler handler,
        TimeSpan? requestTimeout = null,
        bool disposeHandler = true
    )
        : this
            (
             new HttpClient(handler ?? throw new ArgumentNullException(nameof(handler)), disposeHandler)
             {
                 Timeout = Timeout.InfiniteTimeSpan
             },
             true,
             requestTimeout ?? DefaultTimeout
            )
    {
    }

    private NpmRegistryPluginSearchService(HttpClient httpClient, bool disposeClient, TimeSpan requestTimeout)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _disposeClient = disposeClient;
        _requestTimeout = requestTimeout > TimeSpan.Zero ? requestTimeout : DefaultTimeout;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_disposeClient) _httpClient.Dispose();
    }

    /// <inheritdoc />
    public async Task<Outcome<PluginCatalogSearchResult>> SearchAsync
    (
        string query,
        int limit = 25,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var effectiveQuery = string.IsNullOrWhiteSpace(query)
                                 ? DefaultDiscoveryQuery
                                 : query.Trim();
        var clampedLimit = Math.Clamp(limit, MinLimit, MaxLimit);

        var requestUri = new Uri
            (
             $"{SearchEndpointBase}?text={Uri.EscapeDataString(effectiveQuery)}&size={clampedLimit}",
             UriKind.Absolute
            );

        // 防御性主机与协议锁定：杜绝任何非官方 HTTPS 主机请求。
        // ADR-0040 决策 8.5：插件搜索/详情/版本检查不走镜像；三处校验收敛到同一个断言，避免出现「第二套可信集合」。
        if (!IsTrustedRegistryUri(requestUri))
            return Outcome<PluginCatalogSearchResult>.Fail
                (
                 DshFailureCode.InvalidState,
                 "plugins.catalog_invalid_endpoint",
                 false
                );

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("DshMobile/1.0");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_requestTimeout);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                            .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            return Outcome<PluginCatalogSearchResult>.Fail
                (
                 DshFailureCode.Timeout,
                 "plugins.catalog_timeout",
                 true
                );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return Outcome<PluginCatalogSearchResult>.Fail
                (
                 DshFailureCode.TransportLost,
                 "plugins.catalog_http_error",
                 true
                );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var diagnostic = SecretRedactor.RedactAndTruncate($"plugins.catalog_transport:{ex.GetType().Name}", 160);
            return Outcome<PluginCatalogSearchResult>.Fail
                (
                 DshFailureCode.TransportLost,
                 diagnostic,
                 true
                );
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                var retryable = statusCode == 429 || statusCode >= 500;
                return Outcome<PluginCatalogSearchResult>.Fail
                    (
                     DshFailureCode.TransportLost,
                     $"plugins.catalog_http_{statusCode}",
                     retryable
                    );
            }

            NpmSearchResponseDto? payload;
            try
            {
                await using var responseStream = await response.Content
                                                               .ReadAsStreamAsync(timeoutCts.Token)
                                                               .ConfigureAwait(false);
                payload = await JsonSerializer
                               .DeserializeAsync
                                    (
                                     responseStream, NpmRegistrySearchJsonContext.Default.NpmSearchResponseDto,
                                     timeoutCts.Token
                                    )
                               .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                return Outcome<PluginCatalogSearchResult>.Fail
                    (
                     DshFailureCode.Timeout,
                     "plugins.catalog_timeout",
                     true
                    );
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (JsonException)
            {
                return Outcome<PluginCatalogSearchResult>.Fail
                    (
                     DshFailureCode.ProtocolMismatch,
                     "plugins.catalog_invalid_json",
                     false
                    );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var diagnostic = SecretRedactor.RedactAndTruncate
                    ($"plugins.catalog_read_failed:{ex.GetType().Name}", 160);
                return Outcome<PluginCatalogSearchResult>.Fail
                    (
                     DshFailureCode.TransportLost,
                     diagnostic,
                     true
                    );
            }

            if (payload is null || payload.Objects is null)
                return Outcome<PluginCatalogSearchResult>.Fail
                    (
                     DshFailureCode.ProtocolMismatch,
                     "plugins.catalog_invalid_payload",
                     false
                    );

            var entries = MapValidEntries(payload.Objects);
            var totalCount = Math.Max(entries.Count, payload.Total);
            return Outcome<PluginCatalogSearchResult>.Ok
                (
                 new PluginCatalogSearchResult
                     (
                      entries,
                      totalCount
                     )
                );
        }
    }

    /// <inheritdoc />
    public async Task<Outcome<PluginCatalogDetailView>> GetPackageDetailAsync
    (
        string packageName,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();

        var trimmedName = packageName?.Trim();
        if (!PluginPackageValidator.IsValidPackageName(trimmedName))
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.InvalidState,
                 "plugins.invalid_package_name",
                 false
                );

        var escapedName = Uri.EscapeDataString(trimmedName!);
        var requestUri = new Uri($"{PackageEndpointBase}/{escapedName}", UriKind.Absolute);
        if (!IsTrustedRegistryUri(requestUri))
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.InvalidState,
                 "plugins.catalog_invalid_endpoint",
                 false
                );

        using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd("DshMobile/1.0");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_requestTimeout);

        HttpResponseMessage response;
        try
        {
            response = await _httpClient
                            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                            .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.Timeout,
                 "plugins.catalog_detail_timeout",
                 true
                );
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (HttpRequestException)
        {
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.TransportLost,
                 "plugins.catalog_detail_http_error",
                 true
                );
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var diagnostic = SecretRedactor.RedactAndTruncate
                ($"plugins.catalog_detail_transport:{ex.GetType().Name}", 160);
            return Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.TransportLost,
                 diagnostic,
                 true
                );
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var statusCode = (int)response.StatusCode;
                var retryable = statusCode == 429 || statusCode >= 500;
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.TransportLost,
                     $"plugins.catalog_detail_http_{statusCode}",
                     retryable
                    );
            }

            NpmPackageDetailDto? payload;
            try
            {
                await using var responseStream = await response.Content
                                                               .ReadAsStreamAsync(timeoutCts.Token)
                                                               .ConfigureAwait(false);
                payload = await JsonSerializer
                               .DeserializeAsync
                                    (
                                     responseStream, NpmRegistrySearchJsonContext.Default.NpmPackageDetailDto,
                                     timeoutCts.Token
                                    )
                               .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.Timeout,
                     "plugins.catalog_detail_timeout",
                     true
                    );
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (JsonException)
            {
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.ProtocolMismatch,
                     "plugins.catalog_detail_invalid_json",
                     false
                    );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var diagnostic = SecretRedactor.RedactAndTruncate
                    ($"plugins.catalog_detail_read_failed:{ex.GetType().Name}", 160);
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.TransportLost,
                     diagnostic,
                     true
                    );
            }

            if (payload is null)
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.ProtocolMismatch,
                     "plugins.catalog_detail_invalid_payload",
                     false
                    );

            var resolvedName = string.IsNullOrWhiteSpace(payload.Name) ? trimmedName! : payload.Name.Trim();
            if (!PluginPackageValidator.IsValidPackageName(resolvedName))
                return Outcome<PluginCatalogDetailView>.Fail
                    (
                     DshFailureCode.ProtocolMismatch,
                     "plugins.catalog_detail_invalid_name",
                     false
                    );

            return Outcome<PluginCatalogDetailView>.Ok(MapPackageDetail(resolvedName, payload));
        }
    }

    /// <summary>
    ///     批量查询多个 npm 包的最新版本：先去重并校验包名，再以受控并发（最多 4 个）请求
    ///     <c>https://registry.npmjs.org/&lt;包名&gt;</c> 的轻量缩写元数据，只读取 <c>dist-tags.latest</c>。
    ///     单个包的 404、超时、网络或 JSON 失败不会拖垮整批，而是以 <see cref="PluginLatestVersionView.DiagnosticCode" />
    ///     如实记录；调用方的取消则原样抛出，绝不被吞掉。
    /// </summary>
    public async Task<Outcome<IReadOnlyList<PluginLatestVersionView>>> GetLatestVersionsAsync
    (
        IReadOnlyList<string> packageNames,
        CancellationToken ct = default
    )
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(packageNames);
        ct.ThrowIfCancellationRequested();

        var distinctPackageNames = new List<string>(packageNames.Count);
        var seenPackageNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawPackageName in packageNames)
        {
            var packageName = rawPackageName?.Trim();
            if (!PluginPackageValidator.IsValidPackageName(packageName)) continue;
            if (seenPackageNames.Add(packageName!)) distinctPackageNames.Add(packageName!);
        }

        if (distinctPackageNames.Count == 0) return Outcome<IReadOnlyList<PluginLatestVersionView>>.Ok([]);

        using var concurrencyGate = new SemaphoreSlim(MaxConcurrentVersionLookups, MaxConcurrentVersionLookups);
        var lookupTasks = new Task<PluginLatestVersionView>[distinctPackageNames.Count];
        for (var index = 0; index < distinctPackageNames.Count; index++)
            lookupTasks[index] = FetchLatestVersionAsync(distinctPackageNames[index], concurrencyGate, ct);

        var results = await Task.WhenAll(lookupTasks).ConfigureAwait(false);
        return Outcome<IReadOnlyList<PluginLatestVersionView>>.Ok(results);
    }

    /// <summary>
    ///     查询单个包的最新版本。任何失败都返回带稳定诊断码的结果（不抛给整批），但调用方取消必须原样抛出。
    /// </summary>
    private async Task<PluginLatestVersionView> FetchLatestVersionAsync
    (
        string packageName,
        SemaphoreSlim concurrencyGate,
        CancellationToken ct
    )
    {
        await concurrencyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var escapedPackageName = Uri.EscapeDataString(packageName);
            var requestUri = new Uri($"{PackageEndpointBase}/{escapedPackageName}", UriKind.Absolute);
            if (!IsTrustedRegistryUri(requestUri))
                return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_invalid_endpoint");

            using var request = new HttpRequestMessage(HttpMethod.Get, requestUri);
            // npm 的轻量缩写元数据：只含 dist-tags/versions 的安装所需字段，避免下载 README 等大字段。
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.npm.install-v1+json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json", 0.8));
            request.Headers.UserAgent.ParseAdd("DshMobile/1.0");

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(_requestTimeout);

            HttpResponseMessage response;
            try
            {
                response = await _httpClient
                                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                                .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts.IsCancellationRequested)
            {
                return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_timeout");
            }
            catch (OperationCanceledException)
            {
                // 调用方主动取消：必须原样抛出，绝不降级为单包失败。
                throw;
            }
            catch (HttpRequestException)
            {
                return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_http_error");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var diagnostic = SecretRedactor.RedactAndTruncate
                    (
                     $"plugins.update_check_transport:{ex.GetType().Name}", 160
                    );
                return new PluginLatestVersionView(packageName, null, null, diagnostic);
            }

            using (response)
            {
                if (response.StatusCode == HttpStatusCode.NotFound)
                    return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_not_found");
                if (!response.IsSuccessStatusCode)
                    return new PluginLatestVersionView
                        (
                         packageName, null, null, $"plugins.update_check_http_{(int)response.StatusCode}"
                        );

                NpmPackageVersionMetadataDto? metadata;
                try
                {
                    await using var responseStream = await response.Content
                                                                   .ReadAsStreamAsync(timeoutCts.Token)
                                                                   .ConfigureAwait(false);
                    metadata = await JsonSerializer
                                    .DeserializeAsync
                                         (
                                          responseStream,
                                          NpmRegistrySearchJsonContext.Default.NpmPackageVersionMetadataDto,
                                          timeoutCts.Token
                                         )
                                    .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested &&
                                                         timeoutCts.IsCancellationRequested)
                {
                    return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_timeout");
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (JsonException)
                {
                    return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_invalid_json");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var diagnostic = SecretRedactor.RedactAndTruncate
                        (
                         $"plugins.update_check_read_failed:{ex.GetType().Name}", 160
                        );
                    return new PluginLatestVersionView(packageName, null, null, diagnostic);
                }

                var latestVersion = metadata?.DistTags is { } distTags &&
                                    distTags.TryGetValue("latest", out var taggedLatest)
                                        ? taggedLatest?.Trim()
                                        : null;
                if (string.IsNullOrEmpty
                        (latestVersion))
                    return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_no_latest");
                if (!PluginVersionComparer.IsValidVersion(latestVersion))
                    return new PluginLatestVersionView(packageName, null, null, "plugins.update_check_invalid_version");
                return new PluginLatestVersionView(packageName, latestVersion);
            }
        }
        finally
        {
            concurrencyGate.Release();
        }
    }

    /// <summary>固定只允许 HTTPS 的 <c>registry.npmjs.org</c> 主机，杜绝任何非官方端点。</summary>
    private static bool IsTrustedRegistryUri(Uri requestUri)
    {
        return string.Equals(requestUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(requestUri.Host, RegistryHost, StringComparison.OrdinalIgnoreCase);
    }

    private static List<PluginCatalogEntryView> MapValidEntries(List<NpmSearchObjectDto> objects)
    {
        var seenPackages = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<PluginCatalogEntryView>(objects.Count);

        foreach (var item in objects)
        {
            var pkg = item?.Package;
            var packageName = pkg?.Name?.Trim();
            if (string.IsNullOrEmpty(packageName) || !PluginPackageValidator.IsValidPackageName(packageName)) continue;
            if (!seenPackages.Add(packageName)) continue;

            var version = pkg!.Version?.Trim() ?? string.Empty;
            var recommendedSpec = PluginPackageValidator.BuildRecommendedInstallSpec(packageName, version);
            if (string.IsNullOrEmpty(recommendedSpec)) continue;

            var description = string.IsNullOrWhiteSpace(pkg.Description)
                                  ? string.Empty
                                  : SecretRedactor.RedactAndTruncate(pkg.Description.Trim(), MaxDescriptionLength);

            var keywords = NormalizeKeywords(pkg.Keywords);
            var publisher = string.IsNullOrWhiteSpace(pkg.Publisher?.Username)
                                ? null
                                : pkg.Publisher!.Username!.Trim();
            var publishedAtUnixMs = ParsePublishedAtUnixMs(pkg.Date);
            var npmUrl = SanitizeHttpsUrl(pkg.Links?.Npm);
            var isOfficialScope = packageName.StartsWith("@deepseek-ai/", StringComparison.Ordinal);

            entries.Add
                (
                 new PluginCatalogEntryView
                     (
                      packageName,
                      version,
                      description,
                      keywords,
                      publisher,
                      publishedAtUnixMs,
                      npmUrl,
                      isOfficialScope,
                      false,
                      null,
                      recommendedSpec
                     )
                );
        }

        return entries;
    }

    private static List<string> NormalizeKeywords(List<string>? rawKeywords)
    {
        if (rawKeywords is null || rawKeywords.Count == 0) return [];

        var result = new List<string>(Math.Min(rawKeywords.Count, MaxKeywordsPerEntry));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var keyword in rawKeywords)
        {
            var trimmed = keyword?.Trim();
            if (string.IsNullOrEmpty(trimmed) || !seen.Add(trimmed)) continue;
            result.Add(trimmed);
            if (result.Count >= MaxKeywordsPerEntry) break;
        }

        return result;
    }

    private static long? ParsePublishedAtUnixMs(string? isoDate)
    {
        if (string.IsNullOrWhiteSpace(isoDate)) return null;
        return DateTimeOffset.TryParse
                   (
                    isoDate.Trim(),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsed
                   )
                   ? parsed.ToUnixTimeMilliseconds()
                   : null;
    }

    private static PluginCatalogDetailView MapPackageDetail(string packageName, NpmPackageDetailDto payload)
    {
        var availableVersions = ExtractAvailableVersions(packageName, payload.Versions, payload.Time);
        string? latestVersion = null;
        if (payload.DistTags is not null &&
            payload.DistTags.TryGetValue("latest", out var taggedLatest) &&
            !string.IsNullOrWhiteSpace(taggedLatest))
            latestVersion = taggedLatest.Trim();
        latestVersion ??= availableVersions.Count > 0 ? availableVersions[0] : string.Empty;

        NpmPackageVersionManifestDto? latestManifest = null;
        if (payload.Versions is not null && !string.IsNullOrEmpty(latestVersion))
            payload.Versions.TryGetValue(latestVersion, out latestManifest);

        var rawDescription = !string.IsNullOrWhiteSpace(latestManifest?.Description)
                                 ? latestManifest!.Description
                                 : payload.Description;
        var description = string.IsNullOrWhiteSpace(rawDescription)
                              ? string.Empty
                              : SecretRedactor.RedactAndTruncate(rawDescription.Trim(), MaxDescriptionLength);

        var readme = NormalizeReadme(payload.Readme);
        var keywords = NormalizeKeywords(latestManifest?.Keywords ?? payload.Keywords);
        var license = ExtractSimpleString(latestManifest?.License) ?? ExtractSimpleString(payload.License);
        var author = ExtractAuthor(latestManifest?.Author) ?? ExtractAuthor(payload.Author);
        var homepageUrl = SanitizeHttpsUrl(latestManifest?.Homepage) ?? SanitizeHttpsUrl(payload.Homepage);
        var repositoryUrl = ExtractRepositoryHttpsUrl(latestManifest?.Repository) ?? ExtractRepositoryHttpsUrl
                                (payload.Repository);
        var npmUrl = $"https://www.npmjs.com/package/{packageName}";

        var hasBundleManifest = IsTruthyManifestDeclaration(latestManifest?.Dsh?.Bundle);
        var manifestDeclaresClient = IsTruthyManifestDeclaration(latestManifest?.Dsh?.Client);
        var hasCustomWebUi = PluginPackageValidator.IsCustomWebUiPlugin
            (packageName, packageName, manifestDeclaresClient);
        var isOfficialScope = packageName.StartsWith("@deepseek-ai/", StringComparison.Ordinal);
        var recommendedSpec = PluginPackageValidator.BuildRecommendedInstallSpec
                                  (packageName, latestVersion) ?? packageName;

        return new PluginCatalogDetailView
            (
             packageName,
             latestVersion,
             description,
             readme,
             keywords,
             license,
             author,
             homepageUrl,
             repositoryUrl,
             npmUrl,
             availableVersions,
             isOfficialScope,
             hasBundleManifest,
             hasCustomWebUi,
             recommendedSpec
            );
    }

    private static List<string> ExtractAvailableVersions
    (
        string packageName,
        Dictionary<string, NpmPackageVersionManifestDto>? versions,
        Dictionary<string, string>? publishTimes
    )
    {
        if (versions is null || versions.Count == 0) return [];

        var valid = new List<(string Version, long? PublishedAt, int Index)>(versions.Count);
        var index = 0;
        foreach (var key in versions.Keys)
        {
            var ver = key?.Trim();
            if (string.IsNullOrEmpty(ver) ||
                !PluginPackageValidator.IsValidInstallSpec($"{packageName}@{ver}"))
            {
                index++;
                continue;
            }

            long? publishedAt = null;
            if (publishTimes is not null && publishTimes.TryGetValue(key!, out var iso))
                publishedAt = ParsePublishedAtUnixMs(iso);
            valid.Add((ver, publishedAt, index++));
        }

        valid.Sort
            (static (left, right) =>
             {
                 if (left.PublishedAt.HasValue && right.PublishedAt.HasValue)
                 {
                     var cmp = right.PublishedAt.Value.CompareTo(left.PublishedAt.Value);
                     if (cmp != 0) return cmp;
                 }
                 else if (left.PublishedAt.HasValue != right.PublishedAt.HasValue)
                 {
                     return left.PublishedAt.HasValue ? -1 : 1;
                 }

                 return right.Index.CompareTo(left.Index);
             }
            );

        var takeCount = Math.Min(valid.Count, MaxAvailableVersions);
        var result = new List<string>(takeCount);
        for (var i = 0; i < takeCount; i++) result.Add(valid[i].Version);
        return result;
    }

    private static string? NormalizeReadme(string? rawReadme)
    {
        if (string.IsNullOrWhiteSpace(rawReadme)) return null;
        var trimmed = rawReadme.TrimStart('\uFEFF').Trim();
        if (trimmed.Length == 0 ||
            string.Equals(trimmed, "ERROR: No README data found!", StringComparison.OrdinalIgnoreCase))
            return null;
        if (trimmed.Length > MaxReadmeLength) trimmed = trimmed[..MaxReadmeLength];
        return trimmed;
    }

    private static string? ExtractSimpleString(JsonElement? element)
    {
        if (element is not { } el) return null;
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        if (el.ValueKind == JsonValueKind.Object &&
            el.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String)
        {
            var s = typeEl.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }

        return null;
    }

    private static string? ExtractAuthor(JsonElement? element)
    {
        if (element is not { } el) return null;
        if (el.ValueKind == JsonValueKind.String)
        {
            var s = el.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : SecretRedactor.RedactAndTruncate(s, 120);
        }

        if (el.ValueKind == JsonValueKind.Object &&
            el.TryGetProperty("name", out var nameEl) &&
            nameEl.ValueKind == JsonValueKind.String)
        {
            var s = nameEl.GetString()?.Trim();
            return string.IsNullOrEmpty(s) ? null : SecretRedactor.RedactAndTruncate(s, 120);
        }

        return null;
    }

    private static string? ExtractRepositoryHttpsUrl(JsonElement? element)
    {
        if (element is not { } el) return null;
        string? raw = null;
        if (el.ValueKind == JsonValueKind.String)
            raw = el.GetString();
        else if (el.ValueKind == JsonValueKind.Object &&
                 el.TryGetProperty("url", out var urlEl) &&
                 urlEl.ValueKind == JsonValueKind.String)
            raw = urlEl.GetString();

        if (string.IsNullOrWhiteSpace(raw)) return null;

        var normalized = raw.Trim();
        if (normalized.StartsWith
                ("git+https://", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["git+".Length..];
        if (normalized.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) normalized = normalized[..^4];
        return SanitizeHttpsUrl(normalized);
    }

    private static bool IsTruthyManifestDeclaration(JsonElement? element)
    {
        if (element is not { } el) return false;
        return el.ValueKind switch
               {
                   JsonValueKind.True   => true,
                   JsonValueKind.String => !string.IsNullOrWhiteSpace(el.GetString()),
                   JsonValueKind.Object => true,
                   JsonValueKind.Array  => el.GetArrayLength() > 0,
                   _                    => false
               };
    }

    private static string? SanitizeHttpsUrl(string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return null;
        var trimmed = rawUrl.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                   ? uri.AbsoluteUri
                   : null;
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        return new HttpClient(handler, true)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
    }
}

internal sealed record NpmSearchResponseDto
(
    [property: JsonPropertyName("objects")]
    List<NpmSearchObjectDto>? Objects,
    [property: JsonPropertyName("total")] int Total
);

internal sealed record NpmSearchObjectDto
(
    [property: JsonPropertyName("package")]
    NpmSearchPackageDto? Package
);

internal sealed record NpmSearchPackageDto
(
    [property: JsonPropertyName("name")] string? Name,
    [property: JsonPropertyName("version")]
    string? Version,
    [property: JsonPropertyName("description")]
    string? Description,
    [property: JsonPropertyName("keywords")]
    List<string>? Keywords,
    [property: JsonPropertyName("date")] string? Date,
    [property: JsonPropertyName("links")] NpmSearchLinksDto? Links,
    [property: JsonPropertyName("publisher")]
    NpmSearchPublisherDto? Publisher
);

internal sealed record NpmSearchLinksDto
(
    [property: JsonPropertyName("npm")] string? Npm
);

internal sealed record NpmSearchPublisherDto
(
    [property: JsonPropertyName("username")]
    string? Username
);

internal sealed record NpmPackageDshManifestDto
(
    [property: JsonPropertyName("bundle")] JsonElement? Bundle = null,
    [property: JsonPropertyName("client")] JsonElement? Client = null
);

internal sealed record NpmPackageVersionManifestDto
(
    [property: JsonPropertyName("version")]
    string? Version = null,
    [property: JsonPropertyName("description")]
    string? Description = null,
    [property: JsonPropertyName("keywords")]
    List<string>? Keywords = null,
    [property: JsonPropertyName("license")]
    JsonElement? License = null,
    [property: JsonPropertyName("author")] JsonElement? Author = null,
    [property: JsonPropertyName("homepage")]
    string? Homepage = null,
    [property: JsonPropertyName("repository")]
    JsonElement? Repository = null,
    [property: JsonPropertyName("dsh")] NpmPackageDshManifestDto? Dsh = null
);

internal sealed record NpmPackageDetailDto
(
    [property: JsonPropertyName("name")] string? Name = null,
    [property: JsonPropertyName("description")]
    string? Description = null,
    [property: JsonPropertyName("readme")] string? Readme = null,
    [property: JsonPropertyName("keywords")]
    List<string>? Keywords = null,
    [property: JsonPropertyName("license")]
    JsonElement? License = null,
    [property: JsonPropertyName("author")] JsonElement? Author = null,
    [property: JsonPropertyName("homepage")]
    string? Homepage = null,
    [property: JsonPropertyName("repository")]
    JsonElement? Repository = null,
    [property: JsonPropertyName("dist-tags")]
    Dictionary<string, string>? DistTags = null,
    [property: JsonPropertyName("versions")]
    Dictionary<string, NpmPackageVersionManifestDto>? Versions = null,
    [property: JsonPropertyName("time")] Dictionary<string, string>? Time = null
);

/// <summary>轻量缩写元数据：只解析 <c>dist-tags</c>，供批量检查最新版本使用。</summary>
internal sealed record NpmPackageVersionMetadataDto
(
    [property: JsonPropertyName("dist-tags")]
    Dictionary<string, string>? DistTags = null
);

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(NpmSearchResponseDto))]
[JsonSerializable(typeof(NpmPackageDetailDto))]
[JsonSerializable(typeof(NpmPackageVersionMetadataDto))]
internal sealed partial class NpmRegistrySearchJsonContext : JsonSerializerContext;
