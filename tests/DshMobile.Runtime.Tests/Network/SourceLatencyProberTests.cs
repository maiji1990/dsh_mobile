#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Network;

#endregion

namespace DshMobile.Runtime.Tests.Network;

public sealed class SourceLatencyProberTests
{
    private static SourceEndpoint Npm(string baseUrl = "https://registry.example.com")
    {
        return new SourceEndpoint("npm-test", "test", SourceKind.Npm, baseUrl, SourceRouteMode.Direct);
    }

    private static SourceEndpoint GitHub
        (SourceRouteMode mode = SourceRouteMode.Direct, string baseUrl = "https://github.com/")
    {
        return new SourceEndpoint("gh-test", "test", SourceKind.GitHub, baseUrl, mode);
    }

    private static SourceLatencyProber Prober(ScriptedHandler handler)
    {
        return new SourceLatencyProber(handler: handler, time: TimeProvider.System);
    }

    [Fact]
    public async Task Npm_Packument200_IsReachableWithoutFallback()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json());
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.True(result.IsReachable);
        Assert.Equal(ProbeCodes.Ok, result.ErrorCode);
        Assert.Equal(200, result.StatusCode);
        Assert.Single(handler.Requests);
        Assert.Equal("HEAD", handler.Requests[0].Method);
        Assert.EndsWith("/@deepseek-ai%2Fdsh", handler.Requests[0].Url);
    }

    [Fact]
    public async Task Npm_Packument404_FallsBackToPing()
    {
        var handler = new ScriptedHandler
            (request =>
                 request.Url.EndsWith
                     ("/-/ping", StringComparison.Ordinal)
                     ? ScriptedHandler.Json()
                     : ScriptedHandler.Json(404)
            );
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.True(result.IsReachable);
        Assert.Equal(2, handler.Requests.Count);
        Assert.EndsWith("/-/ping", handler.Requests[1].Url);
    }

    [Fact]
    public async Task Npm_PingHead405_FallsBackToRangeGet()
    {
        var handler = new ScriptedHandler
            (request =>
             {
                 if (request.Url.EndsWith
                         ("/-/ping", StringComparison.Ordinal))
                     return request.Method == "GET" ? ScriptedHandler.Json(206) : ScriptedHandler.Json(405);
                 return ScriptedHandler.Json(404);
             }
            );
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.True(result.IsReachable, result.ErrorCode);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal("GET", handler.Requests[2].Method);
        Assert.True(handler.Requests[2].Headers.ContainsKey("Range"));
    }

    [Fact]
    public async Task Npm_HtmlResponse_IsRejected()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json(type: "text/html; charset=utf-8", length: 120));
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.Html, result.ErrorCode);
    }

    [Fact]
    public async Task Npm_EmptyBody_IsRejected()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json(length: 0));
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.EmptyBody, result.ErrorCode);
    }

    [Fact]
    public async Task Probe_NeverSendsCredentials()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json());
        using var prober = Prober(handler);

        _ = await prober.ProbeAsync(Npm(), CancellationToken.None);

        foreach (var request in handler.Requests)
        {
            Assert.False(request.Headers.ContainsKey("Authorization"));
            Assert.False(request.Headers.ContainsKey("Cookie"));
            Assert.Equal("DshMobile/1.0", request.Headers["User-Agent"]);
        }
    }

    [Fact]
    public async Task GitHub_HeadRedirect_FollowsOnceToHttps()
    {
        var handler = new ScriptedHandler
            (request => request.Method == "HEAD"
                            ? ScriptedHandler.Redirect("https://release-assets.example.com/asset")
                            : ScriptedHandler.Json(type: "application/octet-stream", length: 107)
            );
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(GitHub(), CancellationToken.None);

        Assert.True(result.IsReachable, result.ErrorCode);
        Assert.Equal(200, result.StatusCode);
        Assert.Equal("release-assets.example.com", result.FinalHost);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("GET", handler.Requests[1].Method);
    }

    [Fact]
    public async Task GitHub_RedirectToHttp_IsRejected()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Redirect("http://insecure.example.com/asset"));
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(GitHub(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.InsecureRedirect, result.ErrorCode);
    }

    [Fact]
    public async Task GitHub_SecondRedirect_IsRejected()
    {
        var handler = new ScriptedHandler
            (request => request.Method == "HEAD"
                            ? ScriptedHandler.Redirect("https://release-assets.example.com/one")
                            : ScriptedHandler.Redirect("https://release-assets.example.com/two")
            );
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(GitHub(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.TooManyRedirects, result.ErrorCode);
    }

    [Fact]
    public async Task GitHub_Head405_FallsBackToRangeGet()
    {
        var handler = new ScriptedHandler
            (request =>
                 request.Method == "HEAD"
                     ? ScriptedHandler.Json(405)
                     : ScriptedHandler.Json(type: "application/octet-stream", length: 1)
            );
        using var prober = Prober(handler);

        var result = await prober.ProbeAsync(GitHub(), CancellationToken.None);

        Assert.True(result.IsReachable, result.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
        Assert.True(handler.Requests[1].Headers.ContainsKey("Range"));
    }

    [Fact]
    public async Task GitHub_PrefixRoute_ProbesThroughThePrefix()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json(type: "application/octet-stream", length: 107));
        using var prober = Prober(handler);

        _ = await prober.ProbeAsync
                (GitHub(SourceRouteMode.PrefixProxy, "https://gh.example.com/"), CancellationToken.None);

        Assert.StartsWith("https://gh.example.com/https://github.com/", handler.Requests[0].Url);
    }

    [Fact]
    public async Task Transport_DnsFailure_MapsToStableCode()
    {
        using var prober = new SourceLatencyProber(handler: new ThrowingHandler(ThrowingHandler.Dns()));

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.Dns, result.ErrorCode);
    }

    [Fact]
    public async Task LanDenied_ReportsStableCodeWithoutTouchingTheNetwork()
    {
        // ADR-0032: without ACCESS_LOCAL_NETWORK a private-address source must say why, not look like a timeout.
        var endpoint = new SourceEndpoint
            ("lan", "LAN 镜像", SourceKind.GitHub, "https://192.168.1.9/", SourceRouteMode.PrefixProxy);
        string? seenHost = null;
        using var prober = new SourceLatencyProber
            (
             handler: new ThrowingHandler(new InvalidOperationException("the network must not be used")),
             lanDenial: uri =>
             {
                 seenHost = uri.Host;
                 return "LAN_PERMISSION_DENIED";
             }
            );

        var result = await prober.ProbeAsync(endpoint, CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal("LAN_PERMISSION_DENIED", result.ErrorCode);
        Assert.Equal("192.168.1.9", seenHost);
    }

    [Fact]
    public async Task Transport_TlsFailure_MapsToStableCode()
    {
        using var prober = new SourceLatencyProber(handler: new ThrowingHandler(ThrowingHandler.Tls()));

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.Tls, result.ErrorCode);
    }

    [Fact]
    public async Task TimeoutWithoutExternalCancellation_ReturnsTimeoutCode()
    {
        using var prober = new SourceLatencyProber(handler: new ThrowingHandler(new TaskCanceledException("timeout")));

        var result = await prober.ProbeAsync(Npm(), CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.Timeout, result.ErrorCode);
    }

    [Fact]
    public async Task ExternalCancellation_Propagates()
    {
        using var prober = new SourceLatencyProber(handler: new ScriptedHandler(_ => ScriptedHandler.Json()));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => prober.ProbeAsync(Npm(), cts.Token));
    }

    [Fact]
    public async Task UnrepresentableRoute_IsReportedWithoutRequest()
    {
        var handler = new ScriptedHandler(_ => ScriptedHandler.Json());
        using var prober = Prober(handler);
        var endpoint = new SourceEndpoint
            ("x", "x", SourceKind.GitHub, "http://insecure.example.com/", SourceRouteMode.PrefixProxy);

        var result = await prober.ProbeAsync(endpoint, CancellationToken.None);

        Assert.False(result.IsReachable);
        Assert.Equal(ProbeCodes.Unrepresentable, result.ErrorCode);
        Assert.Empty(handler.Requests);
    }
}
