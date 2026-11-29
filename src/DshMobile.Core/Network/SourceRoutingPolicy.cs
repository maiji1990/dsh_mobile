using System.Net;
using System.Net.Sockets;

namespace DshMobile.Core.Network;

/// <summary>Result of validating a user-supplied source (stable code, never a localized message).</summary>
public sealed record SourceValidation(bool Ok, string? Code, string? Message, string? NormalizedUrl = null)
{
    public static SourceValidation Valid { get; } = new(true, null, null);

    public static SourceValidation Invalid(string code, string message) => new(false, code, message);
}

/// <summary>Stable validation codes (ADR-0040 decision 2 / 8).</summary>
public static class SourceValidationCodes
{
    public const string InvalidUrl = "SOURCE_INVALID_URL";
    public const string InsecureScheme = "SOURCE_INSECURE_SCHEME";
    public const string LoopbackForbidden = "SOURCE_LOOPBACK_FORBIDDEN";
    public const string UserInfoForbidden = "SOURCE_USERINFO_FORBIDDEN";
    public const string QueryForbidden = "SOURCE_QUERY_FORBIDDEN";
    public const string UnsafePath = "SOURCE_PATH_UNSAFE";
    public const string Unrepresentable = "SOURCE_ROUTE_UNREPRESENTABLE";
    public const string AuthRouteForbidden = "SOURCE_AUTH_ROUTE_FORBIDDEN";
    public const string InsecureLanDisabled = "SOURCE_INSECURE_LAN_DISABLED";
    public const string NotPrivateAddress = "SOURCE_NOT_PRIVATE_ADDRESS";
}

/// <summary>
/// Pure URL policy for sources (ADR-0040 decision 2). No IO, no HttpClient: the same rules run in unit tests and in
/// production, so a mirror can never be addressed differently from what the tests pin.
/// </summary>
public static class SourceRoutingPolicy
{
    /// <summary>Upper bound for a user-supplied base URL; longer input is rejected instead of truncated.</summary>
    public const int MaxBaseUrlLength = 512;

    /// <summary>
    /// Builds the URL to request for <paramref name="canonical"/> through <paramref name="endpoint"/>.
    /// A route that cannot represent the canonical URL returns false — it never silently degrades to direct.
    /// </summary>
    public static bool TryBuildUrl(SourceEndpoint endpoint, Uri canonical, out Uri? url, out string? errorCode)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(canonical);
        url = null;
        errorCode = null;

        if (!canonical.IsAbsoluteUri || canonical.Scheme != Uri.UriSchemeHttps || canonical.UserInfo.Length > 0)
        {
            errorCode = SourceValidationCodes.InvalidUrl;
            return false;
        }

        if (endpoint.RequiresAuthentication && endpoint.Mode != SourceRouteMode.Direct)
        {
            errorCode = SourceValidationCodes.AuthRouteForbidden;
            return false;
        }

        if (!Uri.TryCreate(endpoint.BaseUrl, UriKind.Absolute, out var baseUri))
        {
            errorCode = SourceValidationCodes.InvalidUrl;
            return false;
        }

        switch (endpoint.Mode)
        {
            case SourceRouteMode.Direct:
                url = canonical;
                return true;

            case SourceRouteMode.PrefixProxy:
            {
                if (!TryBase(baseUri, out errorCode))
                {
                    return false;
                }
                var text = baseUri.AbsoluteUri.TrimEnd('/') + "/" + canonical.AbsoluteUri;
                if (!Uri.TryCreate(text, UriKind.Absolute, out var proxy) || proxy.Scheme != Uri.UriSchemeHttps)
                {
                    errorCode = SourceValidationCodes.Unrepresentable;
                    return false;
                }
                url = proxy;
                return true;
            }

            case SourceRouteMode.MirrorBase:
            {
                if (!TryBase(baseUri, out errorCode))
                {
                    return false;
                }
                if (canonical.Host.Length == 0)
                {
                    errorCode = SourceValidationCodes.Unrepresentable;
                    return false;
                }
                var text = baseUri.AbsoluteUri.TrimEnd('/') + "/" + canonical.Host + canonical.PathAndQuery;
                if (!Uri.TryCreate(text, UriKind.Absolute, out var mirror) || mirror.Scheme != Uri.UriSchemeHttps)
                {
                    errorCode = SourceValidationCodes.Unrepresentable;
                    return false;
                }
                url = mirror;
                return true;
            }

            default:
                errorCode = SourceValidationCodes.Unrepresentable;
                return false;
        }
    }

    /// <summary>Authenticated requests may only go direct (ADR-0040 decision 2, rule 5).</summary>
    public static bool AllowsForAuthenticatedRequest(SourceEndpoint endpoint) =>
        endpoint.Mode == SourceRouteMode.Direct;

    /// <summary>
    /// Validates and normalizes a user-supplied base URL: https only; http only for a literal RFC1918 address and only
    /// when <paramref name="allowInsecureLan"/> is on (off until the on-device D3 check); no credentials, no query, no
    /// fragment, no path traversal. Returns the normalized URL (single trailing slash) on success.
    /// </summary>
    public static SourceValidation ValidateCustomEndpoint(
        string? baseUrl,
        bool allowInsecureLan = false,
        bool allowHttpForPrivateLan = true)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return SourceValidation.Invalid(SourceValidationCodes.InvalidUrl, "the source URL is empty");
        }
        var text = baseUrl.Trim();
        if (text.Length > MaxBaseUrlLength)
        {
            return SourceValidation.Invalid(SourceValidationCodes.InvalidUrl, "the source URL is too long");
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            return SourceValidation.Invalid(SourceValidationCodes.InvalidUrl, "the source URL is not an absolute URL");
        }
        if (uri.UserInfo.Length > 0)
        {
            return SourceValidation.Invalid(SourceValidationCodes.UserInfoForbidden, "credentials in the URL are not allowed");
        }
        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            return SourceValidation.Invalid(SourceValidationCodes.QueryForbidden, "query strings and fragments are not allowed");
        }

        var isHttps = uri.Scheme == Uri.UriSchemeHttps;
        var isHttp = uri.Scheme == Uri.UriSchemeHttp;
        if (!isHttps && !isHttp)
        {
            return SourceValidation.Invalid(SourceValidationCodes.InsecureScheme, "only https (or http on a private LAN) is allowed");
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (!IPAddress.TryParse(uri.Host, out var address))
            {
                return SourceValidation.Invalid(SourceValidationCodes.InvalidUrl, "the host is not a valid address");
            }
            if (IsLoopbackOrSpecial(address))
            {
                return SourceValidation.Invalid(SourceValidationCodes.LoopbackForbidden, "loopback and special addresses are not allowed");
            }
            if (isHttp)
            {
                if (!allowHttpForPrivateLan)
                {
                    return SourceValidation.Invalid(SourceValidationCodes.InsecureScheme, "http is disabled");
                }
                if (!allowInsecureLan)
                {
                    return SourceValidation.Invalid(SourceValidationCodes.InsecureLanDisabled, "unencrypted LAN sources are disabled");
                }
                if (!IsPrivateAddress(address))
                {
                    return SourceValidation.Invalid(SourceValidationCodes.NotPrivateAddress, "http is only allowed for RFC1918 addresses");
                }
            }
        }
        else
        {
            if (uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase))
            {
                return SourceValidation.Invalid(SourceValidationCodes.LoopbackForbidden, "loopback names are not allowed");
            }
            // A DNS name may resolve anywhere; cleartext to it is never allowed.
            if (isHttp)
            {
                return SourceValidation.Invalid(SourceValidationCodes.InsecureScheme, "http is only allowed for a literal private address");
            }
            if (uri.Host.Length == 0)
            {
                return SourceValidation.Invalid(SourceValidationCodes.InvalidUrl, "the host is missing");
            }
        }

        // Check the raw input as well: Uri normalizes a literal ".." away before AbsolutePath is readable.
        var path = uri.AbsolutePath;
        if (text.Contains("..", StringComparison.Ordinal)
            || text.Contains("%2e%2e", StringComparison.OrdinalIgnoreCase)
            || text.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || text.Contains("%5c", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%2f", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%5c", StringComparison.OrdinalIgnoreCase))
        {
            return SourceValidation.Invalid(SourceValidationCodes.UnsafePath, "the path contains traversal or encoded separators");
        }

        var normalized = uri.GetLeftPart(UriPartial.Path).TrimEnd('/') + "/";
        return SourceValidation.Valid with { NormalizedUrl = normalized };
    }

    /// <summary>True for 10/8, 172.16/12 and 192.168/16 (IPv4 only; IPv6 ULA is not a LAN mirror in this app).</summary>
    public static bool IsPrivateAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }
        var b = address.GetAddressBytes();
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }

    /// <summary>Loopback, link-local, multicast, unspecified and broadcast are never a mirror.</summary>
    public static bool IsLoopbackOrSpecial(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (IPAddress.IsLoopback(address))
        {
            return true;
        }
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            return address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6None);
        }
        var b = address.GetAddressBytes();
        return b[0] == 0
            || (b[0] == 169 && b[1] == 254)
            || b[0] >= 224;
    }

    private static bool TryBase(Uri baseUri, out string? errorCode)
    {
        errorCode = null;
        if (!baseUri.IsAbsoluteUri || baseUri.Scheme != Uri.UriSchemeHttps || baseUri.UserInfo.Length > 0)
        {
            errorCode = SourceValidationCodes.InvalidUrl;
            return false;
        }
        if (baseUri.Query.Length > 0 || baseUri.Fragment.Length > 0)
        {
            errorCode = SourceValidationCodes.QueryForbidden;
            return false;
        }
        return true;
    }
}
