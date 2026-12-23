namespace DshMobile.Runtime.Hosting;

/// <summary>受限页面导航与下载请求的归类。</summary>
public enum PortalNavigationOrDownloadCategory
{
    TrustedExport,
    ExternalHttpConfirm,
    RejectedBlobOrData,
    RejectedNewWindow,
    RejectedUntrustedOrNoGesture
}

/// <summary>一次导航或下载请求的分类决策。</summary>
public sealed record PortalExportDecision(
    PortalNavigationOrDownloadCategory Category,
    string ReasonCode,
    string? ExportMime = null,
    string? RejectionHint = null);

/// <summary>
/// 受限页面外链打开与下载的纯托管策略：默认拒绝无法认定来源、无用户手势或陈旧代次的请求，
/// 仅放行本机官方导出路径，或在用户手势下确认外部 HTTPS 链接。
/// </summary>
public static class PortalExportPolicy
{
    public static PortalExportDecision ClassifyNavigationOrDownload(
        string? rawUrl,
        int port,
        WebGeneration boundKey,
        WebGeneration currentKey,
        bool hasUserGesture,
        bool isNewWindow)
    {
        if (isNewWindow)
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedNewWindow,
                "PORTAL_POPUP_REJECTED",
                RejectionHint: "当前页面不支持直接打开新窗口，如需登录或浏览外部页面请在系统浏览器中打开。");

        if (string.IsNullOrWhiteSpace(rawUrl) || rawUrl.Contains('\\') ||
            rawUrl.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)))
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture,
                "PORTAL_NAVIGATION_REJECTED");

        if (rawUrl.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedBlobOrData,
                "PORTAL_EXPORT_BLOB_UNSUPPORTED",
                RejectionHint: "暂不支持 blob 链接导出或打开，请使用官方导出入口。");

        var scheme = SchemeOf(rawUrl);
        if (scheme != null &&
            !scheme.Equals("http", StringComparison.OrdinalIgnoreCase) &&
            !scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedBlobOrData,
                "PORTAL_SCHEME_REJECTED",
                RejectionHint: "不支持该协议链接，请留在当前页面。");

        if (!hasUserGesture)
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture,
                "PORTAL_USER_GESTURE_REQUIRED");

        if (boundKey != currentKey || boundKey.Process <= 0 || boundKey.Credential <= 0)
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture,
                "PORTAL_GENERATION_MISMATCH");

        if (PortalTransfer.Export(rawUrl, port) is { } mime)
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.TrustedExport,
                "PORTAL_EXPORT_TRUSTED",
                ExportMime: mime);

        // 凭据参数（access_token=、token=、nonce= 等）以及结构化的编码变体由
        // PortalNavigation.Decide 的 ExternalLink 校验最终拒绝；此处保留显式兜底检查。
        if (!rawUrl.Contains("token=", StringComparison.Ordinal) &&
            !rawUrl.Contains("nonce=", StringComparison.Ordinal) &&
            !rawUrl.Contains('@') &&
            PortalNavigation.Decide(rawUrl, PortalRequestKind.ExternalLink, port, boundKey, currentKey, null,
                hasUserGesture) == PortalDecision.ConfirmExternally)
            return new PortalExportDecision(
                PortalNavigationOrDownloadCategory.ExternalHttpConfirm,
                "PORTAL_EXTERNAL_CONFIRM");

        return new PortalExportDecision(
            PortalNavigationOrDownloadCategory.RejectedUntrustedOrNoGesture,
            "PORTAL_UNTRUSTED_OR_DISALLOWED");
    }

    private static string? SchemeOf(string raw)
    {
        var colon = raw.IndexOf(':');
        if (colon <= 0) return null;
        var prefix = raw.AsSpan(0, colon);
        if (prefix.Contains('/')) return null;
        foreach (var c in prefix)
            if (!(char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.')) return null;
        return raw[..colon];
    }
}
