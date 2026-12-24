namespace DshMobile.Runtime.Updates;

/// <summary>
///     Where the signed release manifests live (ADR-0022 amendment, 2026-11-16): the source repository is public, so its
///     GitHub Releases are the anonymous distribution point. Each channel is a fixed release tag that only ever holds
///     <c>release-manifest.json</c> + <c>release-manifest.json.sig</c> (replaced by <c>release-publish.yml</c>); the
///     artifacts the manifest points at live in versioned releases. URLs are fixed here, never taken from a manifest, a
///     plugin or the agent.
/// </summary>
public static class ReleaseEndpoints
{
    public const string Repository = "maiji1990/dsh_mobile";
    private const string ManifestName = "release-manifest.json";

    public static IReadOnlyList<string> Channels { get; } = [ReleaseChannels.Stable, ReleaseChannels.Preview];

    public static bool IsChannel(string? channel)
    {
        return channel is ReleaseChannels.Stable or ReleaseChannels.Preview;
    }

    /// <summary>
    ///     按应用显示版本推导默认更新通道：版本号包含 <c>-preview.</c> 或 <c>-rc.</c>（忽略大小写）时返回
    ///     <c>preview</c>，其余情况（含空白、null）返回 <c>stable</c>。
    /// </summary>
    public static string ResolveDefaultChannel(string? appDisplayVersion)
    {
        if (!string.IsNullOrWhiteSpace(appDisplayVersion)
            && (appDisplayVersion.Contains("-preview.", StringComparison.OrdinalIgnoreCase)
                || appDisplayVersion.Contains("-rc.", StringComparison.OrdinalIgnoreCase)))
            return ReleaseChannels.Preview;
        return ReleaseChannels.Stable;
    }

    /// <summary>
    ///     解析最终生效的更新通道：用户显式保存的 <c>preview</c> / <c>stable</c>（忽略首尾空白）优先；
    ///     缺失、空白或未知取值时回退到 <see cref="ResolveDefaultChannel" /> 按应用显示版本自动推导。
    /// </summary>
    public static string ResolveEffectiveChannel(string? storedChannel, string? appDisplayVersion)
    {
        var trimmed = storedChannel?.Trim();
        if (string.Equals(trimmed, ReleaseChannels.Preview, StringComparison.Ordinal))
            return ReleaseChannels.Preview;
        if (string.Equals(trimmed, ReleaseChannels.Stable, StringComparison.Ordinal))
            return ReleaseChannels.Stable;
        return ResolveDefaultChannel(appDisplayVersion);
    }

    /// <summary>The release tag that carries a channel's manifest: <c>channel-stable</c> / <c>channel-preview</c>.</summary>
    private static string ChannelTag(string channel)
    {
        return IsChannel
                   (channel)
                   ? "channel-" + channel
                   : throw new ArgumentException($"unknown release channel '{channel}'", nameof(channel));
    }

    /// <summary>
    ///     <c>https://github.com/maiji1990/dsh_mobile/releases/download/channel-&lt;channel&gt;/release-manifest.json</c>
    ///     .
    /// </summary>
    public static Uri ManifestUrl(string channel)
    {
        return new Uri($"https://github.com/{Repository}/releases/download/{ChannelTag(channel)}/{ManifestName}");
    }
}
