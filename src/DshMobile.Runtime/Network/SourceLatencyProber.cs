#region

using DshMobile.Core.Network;
using System.Diagnostics;
using System.Net.Sockets;
using System.Security.Authentication;

#endregion

namespace DshMobile.Runtime.Network;

/// <summary>One source prober (ADR-0040 decision 3); tests inject a fake.</summary>
public interface ISourceProber
{
    Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct);
}

/// <summary>
///     Application-layer TTFB probe: a real connection + TLS + response headers, measured with a monotonic clock. It never
///     sends credentials, never reads a body and never trusts a 200 alone: HTML, empty bodies and non-2xx are failures.
///     A fresh handler is used per attempt so a warm pool cannot make a dead route look fast.
/// </summary>
public sealed class SourceLatencyProber : ISourceProber, IDisposable
{
    /// <summary>Pinned immutable release asset used as the GitHub probe target (ADR-0040 revision, measured 2026-11-29).</summary>
    private const string GitHubProbeAsset =
        "https://github.com/maiji1990/dsh_mobile/releases/download/runtime-0.2.1/SHA256SUMS";

    /// <summary>Packument of a real package: the same read <c>npm install</c> performs (a ping endpoint can be faked).</summary>
    private const string NpmPackumentPath = "@deepseek-ai%2Fdsh";

    private const string NpmPingPath = "-/ping";

    private const string UserAgent = "DshMobile/1.0";

    /// <summary>npm budget (ADR-0040 decision 3).</summary>
    public static readonly TimeSpan NpmBudget = TimeSpan.FromSeconds(3);

    /// <summary>GitHub budget (one redirect hop included).</summary>
    public static readonly TimeSpan GitHubBudget = TimeSpan.FromMilliseconds(3500);

    private readonly HttpClient? _client;
    private readonly HttpMessageHandler? _handler;
    private readonly Func<Uri, string?>? _lanDenial;

    private readonly Func<NetworkProxyConfig?> _proxyProvider;
    private readonly TimeProvider _time;

    /// <param name="time">时间源；默认系统时钟。</param>
    /// <param name="proxyProvider">动态代理提供器；优先于静态 proxy。</param>
    /// <param name="proxy">Optional user proxy; probes measure the route the user actually has.</param>
    /// <param name="handler">Test seam; production passes null so every probe gets a fresh handler.</param>
    /// <param name="lanDenial">
    ///     Optional LAN gate (ADR-0032): returns a stable code when this process may not open a socket to the URL's private
    ///     address (Android 17 <c>ACCESS_LOCAL_NETWORK</c> denied), so the UI reports the real cause instead of a timeout.
    /// </param>
    public SourceLatencyProber
    (
        NetworkProxyConfig? proxy = null,
        HttpMessageHandler? handler = null,
        TimeProvider? time = null,
        Func<NetworkProxyConfig?>? proxyProvider = null,
        Func<Uri, string?>? lanDenial = null
    )
    {
        _proxyProvider = proxyProvider ?? (() => proxy);
        _lanDenial = lanDenial;
        _handler = handler;
        _time = time ?? TimeProvider.System;
        if (handler is not null) _client = new HttpClient(handler, false) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public void Dispose()
    {
        _client?.Dispose();
    }

    public async Task<ProbeResult> ProbeAsync(SourceEndpoint endpoint, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ct.ThrowIfCancellationRequested();
        var started = Stopwatch.GetTimestamp();
        var probedAt = _time.GetUtcNow();

        if (!TryResolveUrl(endpoint, out var url, out var routeError))
            return ProbeResult.Unreachable(endpoint, routeError!, probedAt);

        if (_lanDenial is { } lanGate && Uri.TryCreate(url, UriKind.Absolute, out var probeUri)
                                      && lanGate(probeUri) is { } lanDenied)
            return ProbeResult.Unreachable(endpoint, lanDenied, probedAt);

        var budget = endpoint.Kind == SourceKind.Npm ? NpmBudget : GitHubBudget;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(budget);
        using var client = _client is null
                               ? NetworkHttpClientFactory.CreateClient
                                   (NetworkHttpClientFactory.CreateProbeHandler(_proxyProvider()))
                               : null;
        var http = _client ?? client!;

        try
        {
            var response = endpoint.Kind == SourceKind.Npm
                               ? await SendNpmAsync(http, endpoint, url!, timeout.Token).ConfigureAwait(false)
                               : await SendGitHubAsync(http, url!, timeout.Token).ConfigureAwait(false);
            {
                var latency = (int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
                if (response is null)
                    return ProbeResult.Unreachable(endpoint, ProbeCodes.Connect, probedAt) with { LatencyMs = latency };
                if (response.Error is { } redirectError)
                    return ProbeResult.Unreachable(endpoint, redirectError, probedAt) with { LatencyMs = latency };
                var (ok, code) = Classify
                    (
                     endpoint.Kind, response.Status, response.ContentType, response.ContentLength, response.AllowPartial
                    );
                return new ProbeResult(endpoint, ok, latency, response.Status, ok ? ProbeCodes.Ok : code, probedAt)
                {
                    FinalHost = response.FinalHost
                };
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Unreachable(endpoint, ProbeCodes.Timeout, probedAt)
                with
                {
                    LatencyMs = (int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds)
                };
        }
        catch (HttpRequestException e)
        {
            return ProbeResult.Unreachable(endpoint, MapTransportError(e), probedAt)
                with
                {
                    LatencyMs = (int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds)
                };
        }
        catch (Exception e) when (e is IOException or AuthenticationException)
        {
            return ProbeResult.Unreachable
                    (endpoint, e is AuthenticationException ? ProbeCodes.Tls : ProbeCodes.Connect, probedAt)
                with
                {
                    LatencyMs = (int)Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds)
                };
        }
    }

    private static bool TryResolveUrl(SourceEndpoint endpoint, out string? url, out string? errorCode)
    {
        url = null;
        errorCode = null;
        if (endpoint.Kind == SourceKind.Npm)
        {
            if (!Uri.TryCreate
                    (endpoint.BaseUrl.TrimEnd('/') + "/" + NpmPackumentPath, UriKind.Absolute, out var packument))
            {
                errorCode = ProbeCodes.Unrepresentable;
                return false;
            }

            url = packument.AbsoluteUri;
            return true;
        }

        if (!SourceRoutingPolicy.TryBuildUrl(endpoint, new Uri(GitHubProbeAsset), out var built, out _) ||
            built is null)
        {
            // A route that cannot represent the canonical asset is a routing failure, not an HTTP one.
            errorCode = ProbeCodes.Unrepresentable;
            return false;
        }

        url = built.AbsoluteUri;
        return true;
    }

    private static async Task<ProbeResponse?> SendNpmAsync
        (HttpClient http, SourceEndpoint endpoint, string packumentUrl, CancellationToken ct)
    {
        var baseUrl = endpoint.BaseUrl.TrimEnd('/');
        var response = await SendAsync(http, packumentUrl, HttpMethod.Head, false, ct).ConfigureAwait(false);
        if (response.Status is not (0 or 404 or 405 or 501)) return response;
        var ping = baseUrl + "/" + NpmPingPath;
        response = await SendAsync(http, ping, HttpMethod.Head, false, ct).ConfigureAwait(false);
        if (!NeedsFallback(response.Status)) return response;
        return await SendAsync(http, ping, HttpMethod.Get, true, ct).ConfigureAwait(false);
    }

    private static async Task<ProbeResponse?> SendGitHubAsync(HttpClient http, string url, CancellationToken ct)
    {
        var response = await SendAsync(http, url, HttpMethod.Head, false, ct).ConfigureAwait(false);
        if (NeedsFallback
                (response.Status))
            response = await SendAsync(http, url, HttpMethod.Get, true, ct).ConfigureAwait(false);
        return response;
    }

    private static bool NeedsFallback(int status)
    {
        return status is 0 or 405 or 501;
    }

    private static async Task<ProbeResponse> SendAsync
        (HttpClient http, string url, HttpMethod method, bool allowPartial, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (allowPartial) request.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait
                                 (false);
        var hop = Read(response, allowPartial);
        if (hop.Status is not (301 or 302 or 303 or 307 or 308)) return hop;

        var location = response.Headers.Location;
        if (location is null || !location.IsAbsoluteUri || location.Scheme != Uri.UriSchemeHttps)
            return hop with { Status = 0, Error = ProbeCodes.InsecureRedirect };

        using var follow = new HttpRequestMessage(HttpMethod.Get, location);
        follow.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        follow.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        follow.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
        using var second = await http.SendAsync(follow, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait
                               (false);
        var final = Read(second, true);
        return final.Status is 301 or 302 or 303 or 307 or 308
                   ? final with { Status = 0, Error = ProbeCodes.TooManyRedirects }
                   : final;
    }

    private static ProbeResponse Read(HttpResponseMessage response, bool allowPartial)
    {
        var type = response.Content.Headers.ContentType?.MediaType;
        if (type is null && response.Content.Headers.TryGetValues("Content-Type", out var values))
            type = values.FirstOrDefault();
        return new ProbeResponse
        {
            Status = (int)response.StatusCode,
            ContentType = type,
            ContentLength = response.Content.Headers.ContentLength,
            FinalHost = SafeHost(response.RequestMessage?.RequestUri),
            AllowPartial = allowPartial
        };
    }

    private static (bool Ok, string Code) Classify
        (SourceKind kind, int status, string? contentType, long? contentLength, bool allowPartial)
    {
        if (status == 0) return (false, ProbeCodes.Connect);
        var acceptable = kind == SourceKind.GitHub
                             ? status is 200 or 206
                             : status == 200 || (allowPartial && status == 206);
        if (!acceptable) return (false, ProbeCodes.Http(status));
        var type = (contentType ?? "").ToLowerInvariant();
        if (type.Contains("text/html") || type.Contains("xhtml")) return (false, ProbeCodes.Html);
        if (contentLength is 0) return (false, ProbeCodes.EmptyBody);
        return (true, ProbeCodes.Ok);
    }

    private static string MapTransportError(HttpRequestException e)
    {
        var inner = e.InnerException;
        if (inner is AuthenticationException) return ProbeCodes.Tls;
        if (inner is SocketException socket)
            return socket.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain
                       ? ProbeCodes.Dns
                       : ProbeCodes.Connect;
        return ProbeCodes.Connect;
    }

    private static string? SafeHost(Uri? uri)
    {
        return uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps ? uri.Host : null;
    }

    private sealed record ProbeResponse
    {
        public int Status { get; init; }
        public string? ContentType { get; init; }
        public long? ContentLength { get; init; }
        public string? FinalHost { get; init; }
        public bool AllowPartial { get; init; }
        public string? Error { get; init; }
    }
}
