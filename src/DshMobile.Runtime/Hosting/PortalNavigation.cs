namespace DshMobile.Runtime.Hosting;

internal enum PortalRequestKind
{
    Launch, Navigate, Redirect, Resource, Form, Socket, Worker, NewWindow, ExternalLink, Download
}

internal enum PortalDecision { Deny, Allow, ConfirmExternally }

/// <summary>
/// W07-01 preflight only. This pure policy cannot issue tickets, launch intents, perform I/O
/// or approve downloads. The caller must supply the current local proxy and its actual generation.
/// </summary>
internal static class PortalNavigation
{
    internal static PortalDecision Decide(string raw, PortalRequestKind kind, int port, WebGeneration bound,
        WebGeneration current, string? pendingLaunch, bool userGesture)
    {
        if (bound != current || bound.Process <= 0 || bound.Credential <= 0 || port is < 1 or > 65535 ||
            string.IsNullOrEmpty(raw) || raw.Contains('\\') || raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return PortalDecision.Deny;

        if (kind == PortalRequestKind.ExternalLink)
        {
            // This result only permits showing a confirmation. Never feed this URL to the local renderer.
            return userGesture && raw.StartsWith("https://", StringComparison.Ordinal) &&
                   Uri.TryCreate(raw, UriKind.Absolute, out var link) && link.HostNameType == UriHostNameType.Dns &&
                   !link.IsLoopback && link.IsDefaultPort && link.UserInfo == "" && link.Query == "" &&
                   link.Fragment == "" && link.Host.Contains('.') && !link.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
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
            PortalRequestKind.Form => path.StartsWith("/api/", StringComparison.Ordinal),
            PortalRequestKind.Resource => path.StartsWith("/plugins/", StringComparison.Ordinal) ||
                path.StartsWith("/assets/", StringComparison.Ordinal) ||
                path.StartsWith("/api/", StringComparison.Ordinal),
            _ => false
        };
        return allowed ? PortalDecision.Allow : PortalDecision.Deny;
    }
}
