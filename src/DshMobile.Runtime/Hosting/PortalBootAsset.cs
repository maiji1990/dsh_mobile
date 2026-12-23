using System.Security.Cryptography;

namespace DshMobile.Runtime.Hosting;

/// <summary>Only the two reviewed public rc.3 files. No upstream response or profile data is retained.</summary>
internal sealed record PortalBootAsset(string Mime, string ETag, byte[] Bytes)
{
    private static (int Length, string Mime, string Digest)? Pin(string target) => target switch
    {
        "/assets/index-DhwETCdw.js" => (459556, "text/javascript",
            "fa5e7c3de1ce21db37cc95ab88214e12127ddd3f1a25dec898c1fa81a58df504"),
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
