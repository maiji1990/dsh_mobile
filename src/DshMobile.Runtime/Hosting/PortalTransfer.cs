namespace DshMobile.Runtime.Hosting;

/// <summary>Only the pinned official export routes. Never derive a provider path from a response filename.</summary>
public static class PortalTransfer
{
    public const int ImageLimit = 8 * 1024 * 1024;
    public const int ExportLimit = 64 * 1024 * 1024;

    public static string? Export(string raw, int port)
    {
        var origin = FormattableString.Invariant($"http://127.0.0.1:{port}");
        if (port is < 1 or > 65535 || !raw.StartsWith(origin, StringComparison.Ordinal)) return null;
        var target = raw[origin.Length..];
        const string markdown = "/api/session.markdown?sessionId=";
        const string zip = "/api/session.export?sessionId=";
        const string tail = "&includeDescendants=true";
        if (target.StartsWith(markdown, StringComparison.Ordinal) && ValidId(target[markdown.Length..]))
            return "text/markdown";
        if (target.StartsWith(zip, StringComparison.Ordinal) && target.EndsWith(tail, StringComparison.Ordinal)
            && ValidId(target[zip.Length..^tail.Length])) return "application/zip";
        return null;

        static bool ValidId(string value) => value.Length is > 0 and <= 128 &&
            value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>
    /// 将显示名称规范化为安全的附件基名：先取路径最后一段，再去除扩展名，仅保留字母数字、中文、
    /// 连字符与下划线，截断至 56 个字符，结果为空时回退为 "image"。
    /// </summary>
    public static string SanitizeAttachmentName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName)) return "image";

        // 取路径最后一个路径分隔符之后的部分。
        var slash = displayName.LastIndexOfAny(['/', '\\']);
        var segment = slash >= 0 ? displayName[(slash + 1)..] : displayName;

        // 去除扩展名；若本身是 ".png" 等隐藏文件名则结果为空，随后回退。
        var stem = Path.GetFileNameWithoutExtension(segment);

        var filtered = new System.Text.StringBuilder();
        foreach (var c in stem)
        {
            if (filtered.Length >= 56) break;
            if (char.IsLetterOrDigit(c) || c is '-' or '_') filtered.Append(c);
        }

        // 去除前导点号（过滤后理论上不会出现，仍按约束再清理一次）。
        var result = filtered.ToString().TrimStart('.');
        if (result.Length > 56) result = result[..56];

        // 结果为空时安全回退。
        return result.Length == 0 ? "image" : result;
    }

    /// <summary>
    /// 将导出文件名规范化为安全的基础文件名：取路径最后一段并剥离扩展名，仅保留字母、数字、
    /// 连字符与下划线，截断至 56 个字符并剔除前导点号；基名为空时回退为 "DSH-session"。
    /// 扩展名按 MIME 固定，未传 MIME 时仅保留原扩展名 .zip/.md，否则使用 .md。
    /// </summary>
    public static string SanitizeExportFilename(string? fileName, string? mime = null)
    {
        var segment = "";
        var originalExtension = "";
        if (!string.IsNullOrWhiteSpace(fileName))
        {
            var slash = fileName.LastIndexOfAny(['/', '\\']);
            segment = slash >= 0 ? fileName[(slash + 1)..] : fileName;
            originalExtension = Path.GetExtension(segment).ToLowerInvariant();
        }

        var stem = Path.GetFileNameWithoutExtension(segment);
        var filtered = new System.Text.StringBuilder();
        foreach (var c in stem)
        {
            if (filtered.Length >= 56) break;
            if (char.IsLetterOrDigit(c) || c is '-' or '_') filtered.Append(c);
        }

        var result = filtered.ToString().TrimStart('.');
        if (result.Length > 56) result = result[..56];
        if (result.Length == 0) result = "DSH-session";

        var extension = !string.IsNullOrEmpty(mime)
            ? string.Equals(mime, "application/zip", StringComparison.OrdinalIgnoreCase) ? ".zip" : ".md"
            : originalExtension is ".zip" or ".md" ? originalExtension : ".md";
        return result + extension;
    }

    /// <summary>
    /// 在 <see cref="SanitizeExportFilename"/> 结果基础上避免同名冲突：若与既有文件名（忽略大小写）重名，
    /// 依次生成 "基名 (序号).扩展名" 直到不冲突，绝不静默覆盖同名文件。
    /// </summary>
    public static string ResolveUniqueExportFilename(
        string? fileName, IReadOnlyCollection<string>? existingNames, string? mime = null)
    {
        var sanitized = SanitizeExportFilename(fileName, mime);
        if (existingNames == null || existingNames.Count == 0) return sanitized;

        var existing = new HashSet<string>(
            existingNames.Where(n => !string.IsNullOrEmpty(n)), StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(sanitized)) return sanitized;

        var extension = Path.GetExtension(sanitized);
        var stem = sanitized[..^extension.Length];
        for (var index = 1; ; index++)
        {
            var candidate = FormattableString.Invariant($"{stem} ({index}){extension}");
            if (!existing.Contains(candidate)) return candidate;
        }
    }

    public static async Task CopyAsync(Stream input, Stream output, string mime, int limit, CancellationToken ct)
    {
        var buffer = new byte[65536];
        var total = 0;
        while (true)
        {
            var count = await input.ReadAtLeastAsync(buffer, 12, false, ct).ConfigureAwait(false);
            if (count == 0) break;
            if (count > limit - total || total == 0 && !Matches(buffer.AsSpan(0, count), mime))
                throw new InvalidDataException("PORTAL_FILE_REJECTED");
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            total += count;
        }
        if (total == 0) throw new InvalidDataException("PORTAL_FILE_EMPTY");
    }

    private static bool Matches(ReadOnlySpan<byte> head, string mime) => mime switch
    {
        "image/jpeg" => head is [0xff, 0xd8, 0xff, ..],
        "image/png" => head is [137, 80, 78, 71, 13, 10, 26, 10, ..],
        "application/zip" => head.StartsWith("PK\u0003\u0004"u8),
        "text/markdown" => !head.Contains((byte)0),
        _ => false
    };
}
