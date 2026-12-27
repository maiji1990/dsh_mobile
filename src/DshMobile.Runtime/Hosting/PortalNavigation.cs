namespace DshMobile.Runtime.Hosting;

public enum PortalRequestKind
{
    Launch, Navigate, Redirect, Resource, Form, Socket, Worker, NewWindow, ExternalLink, Download
}

public enum PortalDecision { Deny, Allow, ConfirmExternally }

/// <summary>
/// This pure policy cannot issue tickets, launch intents, perform I/O
/// or approve downloads. The caller must supply the current local proxy and its actual generation.
/// </summary>
public static class PortalNavigation
{
    private const int MaxExternalUrlLength = 2048;

    private static readonly HashSet<string> SensitiveQueryKeys = new(StringComparer.Ordinal)
    {
        "token",
        "nonce",
        "access_token",
        "refresh_token",
        "id_token",
        "session",
        "session_id",
        "cookie",
        "auth_token",
        "api_key"
    };

    private static readonly string[] DangerousRedirectSchemes =
    [
        "javascript:",
        "data:",
        "file:",
        "content:",
        "intent:",
        "blob:"
    ];

    // The exact module comes from an authenticated root document. The proxy also verifies
    // the installed module bytes before using this policy. Inline data varies by profile.
    internal static string BootScripts(byte[] html, out string? module)
    {
        var text = System.Text.Encoding.UTF8.GetString(html).ReplaceLineEndings("\n");
        module = null;
        var policy = new System.Text.StringBuilder(" 'unsafe-eval'");
        var offset = 0;
        var boot = false;
        var loader = false;
        // Accept only the script forms emitted by the supported entry pages. A module name
        // inside a comment, an inline script or a second module tag must not unlock eval.
        while (offset < text.Length)
        {
            var start = text.IndexOf("<script", offset, StringComparison.OrdinalIgnoreCase);
            if (start < 0) break;
            if (text.AsSpan(offset, start - offset).Contains("<!--", StringComparison.Ordinal)) return "";
            var end = text.IndexOf("</script>", start, StringComparison.Ordinal);
            if (end < 0) return "";
            offset = end + "</script>".Length;
            var tag = text.AsSpan(start, offset - start);
            if (!tag.StartsWith("<script>", StringComparison.Ordinal))
            {
                if (!loader && PortalBootAsset.IsModuleLoader(tag))
                {
                    loader = true;
                    continue;
                }
                if (module != null || (module = PortalBootAsset.EntryModule(tag)) == null) return "";
                continue;
            }

            var script = text[(start + "<script>".Length)..end];
            if (script.Contains("<script", StringComparison.OrdinalIgnoreCase)) return "";
            if (script.StartsWith("globalThis[\"__DSH_BOOT__\"] = ", StringComparison.Ordinal)) boot = true;
            var bytes = System.Text.Encoding.UTF8.GetBytes(script);
            policy.Append(" 'sha256-").Append(Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(bytes)))
                .Append('\'');
            if (policy.Length > 8192) return "";
        }
        return boot && module != null ? policy.ToString() : "";
    }

    public static PortalDecision Decide(string raw, PortalRequestKind kind, int port, WebGeneration bound,
        WebGeneration current, string? pendingLaunch, bool userGesture)
    {
        if (bound != current || bound.Process <= 0 || bound.Credential <= 0 || port is < 1 or > 65535 ||
            string.IsNullOrEmpty(raw) || raw.Contains('\\') || raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return PortalDecision.Deny;

        if (kind == PortalRequestKind.ExternalLink)
        {
            // This result only permits showing a confirmation. Never feed this URL to the local renderer.
            return userGesture && raw.Length <= MaxExternalUrlLength &&
                   raw.StartsWith("https://", StringComparison.Ordinal) &&
                   !raw.Contains('@') && !raw.Contains('#') &&
                   Uri.TryCreate(raw, UriKind.Absolute, out var link) && link.HostNameType == UriHostNameType.Dns &&
                   !link.IsLoopback && link.IsDefaultPort && link.UserInfo == "" &&
                   link.Fragment == "" && link.Host.Contains('.') &&
                   !link.Host.EndsWith('.') && !link.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase) &&
                   !link.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) &&
                   IsSafeExternalUrl(raw)
                ? PortalDecision.ConfirmExternally : PortalDecision.Deny;
        }

        // Check the unparsed authority first. Uri canonicalization accepts alternate IPv4 spellings.
        var scheme = kind == PortalRequestKind.Socket ? "ws" : "http";
        var origin = FormattableString.Invariant($"{scheme}://127.0.0.1:{port}");
        if (!raw.StartsWith(origin + "/", StringComparison.Ordinal)) return PortalDecision.Deny;
        var target = raw[origin.Length..];
        if (kind == PortalRequestKind.Launch)
        {
            const string prefix = LoopbackPortalProxy.LaunchPath + "?nonce=";
            return raw == pendingLaunch && target.StartsWith(prefix, StringComparison.Ordinal) &&
                target.Length == prefix.Length + 32 && target[prefix.Length..].All(char.IsAsciiHexDigit)
                ? PortalDecision.Allow : PortalDecision.Deny;
        }

        var path = LoopbackPortalProxy.PathOf(target);
        if (path.Contains("//", StringComparison.Ordinal) || path.Contains('%') ||
            path.Split('/').Any(s => s is "." or "..") || path == LoopbackPortalProxy.LaunchPath ||
            LoopbackPortalProxy.QueryValue(target, "token") != null ||
            LoopbackPortalProxy.QueryValue(target, "nonce") != null) return PortalDecision.Deny;

        var fragment = target.IndexOf('#');
        if (fragment >= 0 && (kind != PortalRequestKind.Navigate ||
            !target[fragment..].StartsWith("#/", StringComparison.Ordinal) ||
            target[fragment..].Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '#' or '/' or '-' or '_'))))
            return PortalDecision.Deny;

        var allowed = kind switch
        {
            PortalRequestKind.Navigate or PortalRequestKind.Redirect => path == "/",
            PortalRequestKind.Socket => target == "/api/remote.mux",
            PortalRequestKind.Form => path.StartsWith("/api/", StringComparison.Ordinal) ||
                PortalHostBridgeRouter.IsAllowedPostPath(path),
            PortalRequestKind.Resource => path is "/manifest.webmanifest" or "/favicon.svg" or "/favicon-dark.svg" or
                "/apple-touch-icon.png" || path.StartsWith("/plugins/", StringComparison.Ordinal) ||
                path.StartsWith("/assets/", StringComparison.Ordinal) ||
                path.StartsWith("/api/", StringComparison.Ordinal) ||
                PortalHostBridgeRouter.IsAllowedGetPath(path),
            _ => false
        };
        return allowed ? PortalDecision.Allow : PortalDecision.Deny;
    }

    // 校验外部 HTTPS 链接原始路径与查询串的结构安全：只接受可打印 ASCII、合法百分号转义，
    // 拒绝空字节、控制字符、路径穿越与敏感凭据参数，避免开放重定向或凭据外泄。
    private static bool IsSafeExternalUrl(string raw)
    {
        const int schemeLength = 8; // "https://".Length
        var authorityEnd = raw.Length;
        for (var index = schemeLength; index < raw.Length; index++)
        {
            if (raw[index] is '/' or '?' or '#')
            {
                authorityEnd = index;
                break;
            }
        }

        if (authorityEnd == schemeLength) return false;
        if (raw.IndexOf('#', authorityEnd) >= 0) return false;

        var queryIndex = raw.IndexOf('?', authorityEnd);
        var pathEnd = queryIndex >= 0 ? queryIndex : raw.Length;
        var rawPath = raw[authorityEnd..pathEnd];
        if (!IsValidPercentEncoded(rawPath)) return false;

        if (rawPath.Length > 0)
        {
            if (rawPath[0] != '/') return false;
            foreach (var segment in rawPath.Split('/'))
            {
                if (segment.Length == 0) continue;
                if (!IsSafeExternalPathSegment(segment)) return false;
            }
        }

        if (queryIndex < 0) return true;
        return IsSafeExternalQuery(raw[(queryIndex + 1)..]);
    }

    private static bool IsSafeExternalPathSegment(string segment)
    {
        if (segment is "." or "..") return false;
        if (!IsValidPercentEncoded(segment)) return false;

        var current = segment;
        for (var round = 0; round < 2; round++)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(current);
            }
            catch (UriFormatException)
            {
                return false;
            }

            if (decoded is "." or "..") return false;
            if (decoded.Contains("..", StringComparison.Ordinal)) return false;
            foreach (var c in decoded)
                if (c == '\0' || c == '\\' || c == '/' || char.IsControl(c) || c > 0x7F)
                    return false;

            if (decoded == current) break;
            current = decoded;
        }

        return true;
    }

    private static bool IsSafeExternalQuery(string rawQuery)
    {
        if (rawQuery.Length == 0) return true;
        if (!IsValidPercentEncoded(rawQuery)) return false;

        foreach (var pair in rawQuery.Split('&'))
        {
            if (pair.Length == 0) continue;
            var separator = pair.IndexOf('=');
            var rawKey = separator >= 0 ? pair[..separator] : pair;
            var rawValue = separator >= 0 ? pair[(separator + 1)..] : "";

            var key = NormalizeQueryKey(rawKey);
            if (key is null) return false;
            if (SensitiveQueryKeys.Contains(key)) return false;
            if (key == "redirect_uri" && !IsSafeRedirectUri(rawValue)) return false;
        }

        return true;
    }

    // 对查询键做最多两轮解码（防 %25 二次编码绕过），去除空白并转小写后比对敏感凭据键。
    private static string? NormalizeQueryKey(string rawKey)
    {
        var decoded = DecodeUpToTwice(rawKey);
        if (decoded is null) return null;

        var builder = new System.Text.StringBuilder(decoded.Length);
        foreach (var c in decoded)
        {
            if (char.IsControl(c)) return null;
            if (char.IsWhiteSpace(c)) continue;
            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }

    private static bool IsSafeRedirectUri(string rawValue)
    {
        var decoded = DecodeUpToTwice(rawValue);
        if (decoded is null) return false;
        if (decoded.Any(char.IsControl)) return false;
        if (decoded.Contains("/__dshmobile/", StringComparison.OrdinalIgnoreCase)) return false;
        if (decoded.Contains("token=", StringComparison.OrdinalIgnoreCase) ||
            decoded.Contains("nonce=", StringComparison.OrdinalIgnoreCase)) return false;

        var trimmed = decoded.TrimStart();
        foreach (var scheme in DangerousRedirectSchemes)
            if (trimmed.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
                return false;

        return true;
    }

    private static string? DecodeUpToTwice(string value)
    {
        var current = value;
        for (var round = 0; round < 2; round++)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(current);
            }
            catch (UriFormatException)
            {
                return null;
            }

            if (decoded == current) break;
            current = decoded;
        }

        return current;
    }

    private static bool IsValidPercentEncoded(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var c = value[index];
            if (c < 0x20 || c > 0x7E || char.IsControl(c)) return false;
            if (c != '%') continue;
            if (index + 2 >= value.Length) return false;

            var high = HexValue(value[index + 1]);
            var low = HexValue(value[index + 2]);
            if (high < 0 || low < 0) return false;

            var decoded = (high << 4) | low;
            if (decoded == 0 || decoded < 0x20 || decoded == 0x7F) return false;
            index += 2;
        }

        return true;
    }

    private static int HexValue(char c)
    {
        if (c is >= '0' and <= '9') return c - '0';
        if (c is >= 'a' and <= 'f') return c - 'a' + 10;
        if (c is >= 'A' and <= 'F') return c - 'A' + 10;
        return -1;
    }
}
