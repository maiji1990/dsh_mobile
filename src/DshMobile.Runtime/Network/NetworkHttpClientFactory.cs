#region

using DshMobile.Core.Network;
using System.Net;
using System.Text.RegularExpressions;

#endregion

namespace DshMobile.Runtime.Network;

/// <summary>Stable codes of the proxy configuration (shown as-is; never mapped to success).</summary>
public static class NetworkProxyCodes
{
    public const string Invalid = ProbeCodes.InvalidProxy;
    public const string Unsupported = ProbeCodes.UnsupportedProxy;
}

/// <summary>
///     The one place that builds HTTP handlers for the network layer (ADR-0040 decision 7): timeouts, redirects and the
///     proxy live here, so a probe and a download cannot drift apart. Callers own and dispose what they create.
/// </summary>
public static class NetworkHttpClientFactory
{
    /// <summary>Connect budget for probes: fast enough to fail a black-holed route.</summary>
    public static readonly TimeSpan ProbeConnectTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Connect budget for downloads: same 6 s budget the GitHub resolver already uses (ADR-0022).</summary>
    public static readonly TimeSpan DownloadConnectTimeout = TimeSpan.FromSeconds(6);

    /// <summary>Overall budget for small files (release manifest / signature).</summary>
    public static readonly TimeSpan SmallTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Loopback is never proxied (DSH WebUI, launch token, relay control channel).</summary>
    public static IReadOnlyList<string> LoopbackBypass { get; } = ["127.0.0.1", "localhost", "::1", "[::1]"];

    /// <summary>
    ///     Parses the configured proxy. Only http/https proxies are supported: .NET's <see cref="WebProxy" /> has no SOCKS
    ///     implementation, so socks5 is reported as unsupported instead of being silently ignored.
    /// </summary>
    public static bool TryCreateProxy(NetworkProxyConfig? config, out IWebProxy? proxy, out string? errorCode)
    {
        proxy = null;
        errorCode = null;
        if (config is null || !config.IsActive) return true;
        if (!Uri.TryCreate(config.Url!.Trim(), UriKind.Absolute, out var uri) || uri.Host.Length == 0)
        {
            errorCode = NetworkProxyCodes.Invalid;
            return false;
        }

        if (string.Equals(uri.Scheme, "socks5", StringComparison.OrdinalIgnoreCase))
        {
            errorCode = NetworkProxyCodes.Unsupported;
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        {
            errorCode = NetworkProxyCodes.Invalid;
            return false;
        }

        if (uri.UserInfo.Length > 0)
        {
            errorCode = NetworkProxyCodes.Invalid;
            return false;
        }

        var web = new WebProxy(uri)
        {
            BypassProxyOnLocal = true,
            BypassList = [.. LoopbackBypass.Select(static host => "^" + Regex.Escape(host) + "$")]
        };
        proxy = web;
        return true;
    }

    /// <summary>
    ///     A probe handler: no redirects (the prober follows at most one itself, https only), no cookies, no connection
    ///     reuse across probes (the prober creates a fresh handler per attempt).
    /// </summary>
    public static SocketsHttpHandler CreateProbeHandler(NetworkProxyConfig? config = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = ProbeConnectTimeout,
            PooledConnectionLifetime = TimeSpan.Zero,
            AutomaticDecompression = DecompressionMethods.None
        };
        if (TryCreateProxy(config, out var proxy, out _) && proxy is not null)
        {
            handler.Proxy = proxy;
            handler.UseProxy = true;
        }

        return handler;
    }

    /// <summary>A download handler: https redirects only (checked by the caller), 6 s connect budget, no cookies.</summary>
    public static SocketsHttpHandler CreateDownloadHandler(NetworkProxyConfig? config = null)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 5,
            UseCookies = false,
            ConnectTimeout = DownloadConnectTimeout,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };
        if (TryCreateProxy(config, out var proxy, out _) && proxy is not null)
        {
            handler.Proxy = proxy;
            handler.UseProxy = true;
        }

        return handler;
    }

    /// <summary>An HttpClient over <paramref name="handler" /> with no overall timeout (per-request budgets are the caller's).</summary>
    public static HttpClient CreateClient(HttpMessageHandler handler, TimeSpan? timeout = null)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new HttpClient(handler, true)
        {
            Timeout = timeout ?? Timeout.InfiniteTimeSpan
        };
    }

    /// <summary>A small-file client (manifest / signature): 30 s overall, no automatic redirects.</summary>
    public static HttpClient CreateSmallClient(NetworkProxyConfig? config = null, HttpMessageHandler? handler = null)
    {
        var h = handler ?? new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = ProbeConnectTimeout
        };
        if (handler is null && TryCreateProxy
                (config, out var proxy, out _) && proxy is not null && h is SocketsHttpHandler sockets)
        {
            sockets.Proxy = proxy;
            sockets.UseProxy = true;
        }

        return CreateClient(h, SmallTimeout);
    }
}
