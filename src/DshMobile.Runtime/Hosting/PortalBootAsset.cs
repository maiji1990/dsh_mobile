using System.Security.Cryptography;

namespace DshMobile.Runtime.Hosting;

/// <summary>Only reviewed public bootstrap files. No upstream response or profile data is retained.</summary>
internal sealed record PortalBootAsset(string Mime, string ETag, byte[] Bytes)
{
    private const string Entry03 = "/assets/index-DhwETCdw.js";
    private const string Entry04 = "/assets/index-BhM5BQUM.js";
    private const string Entry041Alpha2 = "/assets/index-BXElyIaA.js";
    private static readonly System.Buffers.SearchValues<char> LowerHex = System.Buffers.SearchValues.Create("0123456789abcdef");

    internal static string? EntryModule(ReadOnlySpan<char> tag) => tag switch
    {
        "<script type=\"module\" crossorigin src=\"." + Entry03 + "\"></script>" or
        "<script type=\"module\" src=\"." + Entry03 + "\"></script>" => Entry03,
        "<script type=\"module\" crossorigin src=\"." + Entry04 + "\"></script>" or
        "<script type=\"module\" src=\"." + Entry04 + "\"></script>" => Entry04,
        "<script type=\"module\" crossorigin src=\"." + Entry041Alpha2 + "\"></script>" or
        "<script type=\"module\" src=\"." + Entry041Alpha2 + "\"></script>" => Entry041Alpha2,
        _ => null
    };

    // Both dsh-client-modules versions inject this one parser-blocking script.
    // The server HTML-escapes the separator and generates a 12-hex cache revision.
    internal static bool IsModuleLoader(ReadOnlySpan<char> tag)
    {
        const string prefix = "<script src=\"plugins/??@deepseek-ai/dsh-client-modules/client.js&amp;rev=";
        const string suffix = "\"></script>";
        return tag.Length == prefix.Length + 12 + suffix.Length &&
               tag.StartsWith(prefix, StringComparison.Ordinal) && tag.EndsWith(suffix, StringComparison.Ordinal) &&
               !tag.Slice(prefix.Length, 12).ContainsAnyExcept(LowerHex);
    }

    internal static async Task<string> ScriptPolicyAsync(RuntimeLayout? layout, byte[] html, CancellationToken ct)
    {
        if (layout == null) return "";
        var policy = PortalNavigation.BootScripts(html, out var module);
        if (module == null || policy.Length == 0) return "";
        var verified = await ReadAsync(layout, module, ct).ConfigureAwait(false);
        return verified == null ? "" : policy;
    }

    private static (int Length, string Mime, string Digest)? Pin(string target) => target switch
    {
        Entry041Alpha2 => (464161, "text/javascript",
            "996f321f0e04a9cf8976afa71036822d9508e2b88eafe5de847f9f67adacb506"),
        Entry04 => (460942, "text/javascript",
            "2855205142c538b2ec5ba7c41ae7c828717f49bb4f2fc0c34949d2d42736bb54"),
        Entry03 => (459556, "text/javascript",
            "fa5e7c3de1ce21db37cc95ab88214e12127ddd3f1a25dec898c1fa81a58df504"),
        "/assets/index-am_p8ytg.css" => (4365, "text/css",
            "74c5978eaf1e04e234f55e82ba4776b74ab892005ca3b4a4cd29816042a6917d"),
        "/assets/index-B-Ft6Qw2.css" => (4242, "text/css",
            "bdf73ffc09c29ee67b8d09fd5b9fd683d082e2d0de55962ec0c237eaa39ec746"),
        _ => null
    };

    public static async Task<PortalBootAsset?> ReadAsync(RuntimeLayout layout, string target, CancellationToken ct)
    {
        if (Pin(target) is not { } pin) return null;
        var file = new FileInfo(Path.Combine(layout.LayerDir("dsh"), "node_modules", "@deepseek-ai",
            "dsh-web-frontend", "dist", "assets", Path.GetFileName(target)));
        try
        {
            if (!file.Exists || file.LinkTarget != null || file.Length != pin.Length) return null;
            await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
                4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var bytes = new byte[pin.Length];
            await stream.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
            if (stream.Length != pin.Length || !CryptographicOperations.FixedTimeEquals(
                SHA256.HashData(bytes), Convert.FromHexString(pin.Digest))) return null;
            return new(pin.Mime, "\"" + pin.Digest + "\"", bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal async Task SendAsync(Stream output, string? validator, CancellationToken ct)
    {
        var unchanged = ETag == validator;
        var head = unchanged ? "HTTP/1.1 304 Not Modified\r\n" :
            FormattableString.Invariant($"HTTP/1.1 200 OK\r\nContent-Length: {Bytes.Length}\r\n");
        head += $"Content-Type: {Mime}\r\nETag: {ETag}\r\nCache-Control: private, no-cache, must-revalidate\r\n" +
            "Content-Security-Policy: default-src 'none'\r\nX-Content-Type-Options: nosniff\r\n" +
            "Referrer-Policy: no-referrer\r\nConnection: close\r\n\r\n";
        await output.WriteAsync(System.Text.Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        if (!unchanged) await output.WriteAsync(Bytes, ct).ConfigureAwait(false);
    }
}
