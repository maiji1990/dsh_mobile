#region

using DshMobile.Agent.Domain;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

#endregion

namespace DshMobile.Agent.Presentation;

/// <summary>工具调用卡片的结构化展示摘要（折叠态人类可读摘要 + 展开态美化 JSON）。</summary>
public sealed record ToolCallDisplaySummary
(
    string HeaderLabel,
    string? SummaryLine,
    string? DetailJson
);

/// <summary>
///     过程聚合卡使用的工具分类计数。Android 投影层把内部的 <c>ToolCategory</c> 映射到这里，
///     让纯托管格式化逻辑不必依赖平台程序集。
/// </summary>
public sealed record ProcessToolCounts
(
    int Read = 0,
    int Search = 0,
    int Edit = 0,
    int Command = 0,
    int Other = 0
)
{
    /// <summary>空计数，所有类别均为 0。</summary>
    public static ProcessToolCounts Empty { get; } = new();

    /// <summary>所有类别的工具总数。</summary>
    public int Total => Read + Search + Edit + Command + Other;
}

/// <summary>
///     聊天与会话列表展示格式化工具（纯托管逻辑，供 Android UI 复用并接受单元测试）。
/// </summary>
public static class ChatDisplayFormatter
{
    private static readonly JsonWriterOptions IndentedJsonOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly string[] DescriptionKeys = ["description", "desc", "summary", "title"];
    private static readonly string[] CommandKeys = ["command", "cmd", "script"];

    private static readonly string[] PathKeys =
    [
        "file_path",
        "filePath",
        "target_file",
        "targetFile",
        "path",
        "file",
        "filename",
        "relative_path",
        "relativePath"
    ];

    private static readonly string[] PatternKeys = ["pattern", "query", "glob", "regex", "url"];

    /// <summary>将空标题、裸 UUID 或 <c>session-&lt;uuid&gt;</c> 格式化为友好的短标题（如 <c>未命名会话 · #bcce5e</c>）。</summary>
    public static string FormatShortSessionTitle
    (
        string sessionId,
        string? title,
        string untitledPrefix = "未命名会话"
    )
    {
        var trimmed = title?.Trim();
        if (!string.IsNullOrEmpty(trimmed) && !IsUuidLike(trimmed)) return trimmed;

        var source = StripSessionPrefix(!string.IsNullOrEmpty(trimmed) ? trimmed : sessionId.Trim());
        var sb = new StringBuilder(6);
        foreach (var ch in source)
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                if (sb.Length == 6) break;
            }

        var tag = sb.Length > 0 ? sb.ToString() : "session";
        return $"{untitledPrefix} · #{tag}";
    }

    /// <summary>
    ///     会话列表紧凑相对时间：今天内 5 分钟内为「刚刚」，否则 <c>HH:mm</c>；昨天为「昨天」；更早为 <c>MM-dd</c>。
    ///     无有效时间戳（<paramref name="updatedAtUnixMs" /> ≤ 0）返回空串，由 UI 自行隐藏时间槽。
    /// </summary>
    public static string FormatRelativeSessionTime(long updatedAtUnixMs, DateTimeOffset now)
    {
        if (updatedAtUnixMs <= 0) return string.Empty;

        var updated = DateTimeOffset.FromUnixTimeMilliseconds(updatedAtUnixMs).ToLocalTime();
        var reference = now.ToLocalTime();
        var updatedDate = updated.Date;
        var today = reference.Date;
        if (updatedDate == today)
        {
            var age = reference - updated;
            return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(5)
                       ? "刚刚"
                       : updated.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        return updatedDate == today.AddDays(-1)
                   ? "昨天"
                   : updated.ToString("MM-dd", CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     提取思考文本的清晰首句预览：去掉 Markdown 标记符号、折叠空白与换行，只保留一句可读摘要。
    ///     无有效文本时返回空串，供界面隐藏预览行。
    /// </summary>
    /// <param name="text">原始思考文本。</param>
    /// <param name="maxChars">预览最大字符数（含省略号）；必须为非负数。</param>
    public static string ExtractReasoningPreview(string? text, int maxChars = 72)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
        if (maxChars == 0 || string.IsNullOrWhiteSpace(text)) return string.Empty;

        var cleaned = StripMarkdownForPreview(text);
        if (cleaned.Length == 0) return string.Empty;

        return TruncateWithEllipsis(ExtractFirstSentence(cleaned), maxChars);
    }

    /// <summary>
    ///     紧凑真实耗时：不足 10 秒保留一位小数秒（<c>0.1s</c> / <c>6.2s</c>），
    ///     10–59 秒显示整秒（<c>27s</c>），分钟级显示 <c>Xm Ys</c>，小时级显示 <c>Xh Ym</c>。
    ///     调用方只应传入真实测得的毫秒数，禁止为缺失耗时合成估算值。
    /// </summary>
    public static string FormatCompactDuration(long elapsedMs)
    {
        if (elapsedMs < 0) elapsedMs = 0;

        if (elapsedMs < 10_000)
            // 十分位向下取整，避免 9.95s 被格式化成 10.0s 后越过更粗的整秒档位。
            return (elapsedMs / 100 / 10.0).ToString("0.0", CultureInfo.InvariantCulture) + "s";

        if (elapsedMs < 60_000)
            return (elapsedMs / 1000).ToString(CultureInfo.InvariantCulture) + "s";

        if (elapsedMs < 3_600_000)
        {
            var minutes = elapsedMs / 60_000;
            var seconds = elapsedMs % 60_000 / 1000;
            return string.Create
                (CultureInfo.InvariantCulture, $"{minutes}m {seconds}s");
        }

        var hours = elapsedMs / 3_600_000;
        var minutesInHour = elapsedMs % 3_600_000 / 60_000;
        return string.Create(CultureInfo.InvariantCulture, $"{hours}h {minutesInHour}m");
    }

    /// <summary>
    ///     生成过程聚合卡的头部汇总。运行中优先展示活跃步骤（如 <c>正在运行 bash</c>），
    ///     完成后按「已思考 N 次 · 运行 N 条命令 · 执行 N 个工具」的顺序拼接；零计数不展示。
    /// </summary>
    public static string FormatProcessSummary
    (
        int reasoningCount,
        ProcessToolCounts toolCounts,
        int errorCount = 0,
        bool isActive = false,
        string? activeStepSummary = null
    )
    {
        ArgumentNullException.ThrowIfNull(toolCounts);

        if (isActive && !string.IsNullOrWhiteSpace(activeStepSummary))
        {
            var active = activeStepSummary.Trim();
            var summary = active.StartsWith("正在", StringComparison.Ordinal) ? active : "正在" + active;
            return errorCount > 0 ? $"{summary} · {errorCount} 步失败" : summary;
        }

        var parts = new List<string>(6);
        if (reasoningCount > 0) parts.Add($"已思考 {reasoningCount} 次");
        if (toolCounts.Read > 0) parts.Add($"读取 {toolCounts.Read} 个文件");
        if (toolCounts.Search > 0) parts.Add($"搜索 {toolCounts.Search} 次");
        if (toolCounts.Edit > 0) parts.Add($"编辑 {toolCounts.Edit} 个文件");
        if (toolCounts.Command > 0) parts.Add($"运行 {toolCounts.Command} 条命令");
        if (toolCounts.Other > 0) parts.Add($"执行 {toolCounts.Other} 个工具");
        if (errorCount > 0) parts.Add($"{errorCount} 步失败");

        return parts.Count > 0 ? string.Join(" · ", parts) : "执行过程";
    }

    /// <summary>
    ///     生成折叠态预览：关键思考首句 + 代表性命令 / 工具动作，
    ///     例如 <c>💭 分析唤醒锁与后台耗电 · &gt;_ dumpsys batterystats</c>。
    ///     命令前缀 <c>$ </c> 会转换为终端提示符 <c>&gt;_ </c>，与过程步骤的视觉语言保持一致。
    /// </summary>
    public static string FormatProcessPreview(string? reasoningPreview, string? actionPreview, int maxChars = 96)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxChars);
        if (maxChars == 0) return string.Empty;

        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(reasoningPreview)) parts.Add("💭 " + reasoningPreview.Trim());
        if (!string.IsNullOrWhiteSpace(actionPreview))
        {
            var action = actionPreview.Trim();
            if (action.StartsWith("$ ", StringComparison.Ordinal))
                action = ">_ " + action[2..].TrimStart();
            parts.Add(action);
        }

        if (parts.Count == 0) return string.Empty;
        return TruncateWithEllipsis(string.Join(" · ", parts), maxChars);
    }

    /// <summary>提取工作区路径的末级目录名（兼容 <c>/</c> 与 <c>\</c>），用于替代副标题里重复的整串路径。</summary>
    public static string? ExtractLastPathSegment(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        var normalized = path.Replace('\\', '/').Trim().TrimEnd('/');
        if (normalized.Length == 0) return null;

        var separator = normalized.LastIndexOf('/');
        return separator >= 0 && separator + 1 < normalized.Length
                   ? normalized[(separator + 1)..]
                   : normalized;
    }

    /// <summary>生成底部输入区使用的紧凑模型/档位胶囊文本（去掉冗余 Provider 前缀）。</summary>
    public static string FormatCompactModelBadge
    (
        string? modelLabel,
        ModelSelectionSpec? currentModel,
        string fallbackLabel
    )
    {
        var modelName = currentModel?.Model;
        var effort = currentModel?.ReasoningEffort;

        if (string.IsNullOrWhiteSpace(modelName) && !string.IsNullOrWhiteSpace(modelLabel))
        {
            var raw = modelLabel.Trim();
            var slash = raw.LastIndexOf('/');
            modelName = slash >= 0 && slash + 1 < raw.Length ? raw[(slash + 1)..] : raw;
        }

        if (string.IsNullOrWhiteSpace(modelName)) return fallbackLabel;

        modelName = modelName.Trim();
        if (string.IsNullOrWhiteSpace(effort)) return modelName;

        var effortTrimmed = effort.Trim();
        return modelName.Contains(effortTrimmed, StringComparison.OrdinalIgnoreCase)
                   ? modelName
                   : $"{modelName} · {effortTrimmed}";
    }

    /// <summary>解析工具调用参数 JSON，生成紧凑单行可读摘要与展开态美化 JSON。</summary>
    public static ToolCallDisplaySummary FormatToolCallSummary
    (
        string toolName,
        string? argumentsJson,
        string fallbackPrefix = "执行工具"
    )
    {
        var shortTool = string.IsNullOrWhiteSpace(toolName) ? "tool" : toolName.Trim();
        if (string.IsNullOrWhiteSpace
                (argumentsJson))
            return new ToolCallDisplaySummary($"{fallbackPrefix} · {shortTool}", null, null);

        try
        {
            using var doc = JsonDocument.Parse(argumentsJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return new ToolCallDisplaySummary
                    (
                     $"{fallbackPrefix} · {shortTool}",
                     ToSingleLine(argumentsJson, 140),
                     PrettyJson(doc.RootElement)
                    );

            var root = doc.RootElement;
            return BuildStructuredSummary
                (
                 shortTool,
                 fallbackPrefix,
                 FindFirstString(root, DescriptionKeys),
                 FindFirstString(root, CommandKeys),
                 FindFirstString(root, PathKeys),
                 FindFirstString(root, PatternKeys),
                 argumentsJson,
                 PrettyJson(root)
                );
        }
        catch (JsonException)
        {
            var looseDesc = FindFirstLooseString(argumentsJson, DescriptionKeys);
            var looseCmd = FindFirstLooseString(argumentsJson, CommandKeys);
            var loosePath = FindFirstLooseString(argumentsJson, PathKeys);
            var loosePattern = FindFirstLooseString(argumentsJson, PatternKeys);

            if (looseDesc is not null || looseCmd is not null || loosePath is not null || loosePattern is not null)
                return BuildStructuredSummary
                    (
                     shortTool,
                     fallbackPrefix,
                     looseDesc,
                     looseCmd,
                     loosePath,
                     loosePattern,
                     argumentsJson,
                     argumentsJson
                    );

            return new ToolCallDisplaySummary
                (
                 $"{fallbackPrefix} · {shortTool}",
                 ToSingleLine(argumentsJson, 140),
                 argumentsJson
                );
        }
    }

    private static ToolCallDisplaySummary BuildStructuredSummary
    (
        string shortTool,
        string fallbackPrefix,
        string? description,
        string? command,
        string? path,
        string? pattern,
        string rawArguments,
        string detailJson
    )
    {
        string headerLabel;
        if (!string.IsNullOrWhiteSpace(description))
            headerLabel = $"{shortTool} · {ToSingleLine(description, 48)}";
        else if (!string.IsNullOrWhiteSpace(path))
            headerLabel = $"{shortTool} · {ExtractFileNameOrTail(path)}";
        else if (!string.IsNullOrWhiteSpace(pattern))
            headerLabel = $"{shortTool} · {ToSingleLine(pattern, 40)}";
        else
            headerLabel = $"{fallbackPrefix} · {shortTool}";

        string? summaryLine;
        if (!string.IsNullOrWhiteSpace(command))
            summaryLine = $"$ {ToSingleLine(command, 140)}";
        else if (!string.IsNullOrWhiteSpace(path))
            summaryLine = !string.IsNullOrWhiteSpace(pattern)
                              ? $"{ToSingleLine(pattern, 60)} @ {ToSingleLine(path, 80)}"
                              : ToSingleLine(path, 140);
        else if (!string.IsNullOrWhiteSpace(pattern))
            summaryLine = ToSingleLine(pattern, 140);
        else if (!string.IsNullOrWhiteSpace(description))
            summaryLine = null;
        else
            summaryLine = ToSingleLine(rawArguments, 140);

        return new ToolCallDisplaySummary(headerLabel, summaryLine, detailJson);
    }

    private static string StripSessionPrefix(string value)
    {
        if (value.StartsWith("session-", StringComparison.OrdinalIgnoreCase)) return value[8..];
        if (value.StartsWith("sess-", StringComparison.OrdinalIgnoreCase)
         || value.StartsWith("sess_", StringComparison.OrdinalIgnoreCase))
            return value[5..];
        return value;
    }

    private static bool IsUuidLike(string value)
    {
        var stripped = StripSessionPrefix(value);
        if (Guid.TryParse(stripped, out _)) return true;
        return stripped.Length >= 16
            && stripped.Contains('-', StringComparison.Ordinal)
            && stripped.All(c => char.IsAsciiHexDigit(c) || c == '-' || c == '…');
    }

    private static string? FindFirstLooseString(string json, string[] keys)
    {
        foreach (var key in keys)
        {
            var m = Regex.Match
                (
                 json,
                 $"\"{Regex.Escape(key)}\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)(?:\"|$)",
                 RegexOptions.CultureInvariant
                );
            if (m.Success)
            {
                var raw = m.Groups[1].Value;
                if (!string.IsNullOrWhiteSpace(raw))
                    return raw
                          .Replace("\\\"", "\"", StringComparison.Ordinal)
                          .Replace("\\n", "\n", StringComparison.Ordinal)
                          .Replace("\\t", " ", StringComparison.Ordinal)
                          .Replace("\\\\", "\\", StringComparison.Ordinal);
            }
        }

        return null;
    }

    private static string? FindFirstString(JsonElement obj, string[] keys)
    {
        foreach (var key in keys)
            if (obj.TryGetProperty(key, out var val) && val.ValueKind == JsonValueKind.String)
            {
                var str = val.GetString();
                if (!string.IsNullOrWhiteSpace(str)) return str;
            }

        foreach (var prop in obj.EnumerateObject())
            if (prop.Value.ValueKind == JsonValueKind.Object)
            {
                var nested = FindFirstString(prop.Value, keys);
                if (nested is not null) return nested;
            }

        return null;
    }

    private static string ExtractFileNameOrTail(string rawPath)
    {
        var normalized = rawPath.Replace('\\', '/').Trim().TrimEnd('/');
        if (normalized.Length == 0) return rawPath;
        var idx = normalized.LastIndexOf('/');
        var tail = idx >= 0 && idx + 1 < normalized.Length ? normalized[(idx + 1)..] : normalized;
        return ToSingleLine(tail, 44);
    }

    private static string ToSingleLine(string raw, int maxLen)
    {
        var sb = new StringBuilder(Math.Min(raw.Length, maxLen + 1));
        var lastSpace = false;
        foreach (var ch in raw.AsSpan().Trim())
        {
            if (ch is '\r' or '\n' or '\t' or ' ')
            {
                if (!lastSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    lastSpace = true;
                }

                continue;
            }

            lastSpace = false;
            sb.Append(ch);
            if (sb.Length >= maxLen)
            {
                sb.Append('…');
                break;
            }
        }

        return sb.ToString().TrimEnd();
    }

    private static string PrettyJson(JsonElement element)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, IndentedJsonOptions))
        {
            element.WriteTo(writer);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    /// <summary>
    ///     去掉思考文本里的 Markdown 结构符号（标题 <c>#</c>、强调 <c>*</c>、列表 <c>-</c>、
    ///     引用 <c>&gt;</c>、行内代码反引号与围栏行），并把换行 / 连续空白折叠成单个空格。
    ///     只取开头的第一个结构段落（遇到空行、标题 / 列表 / 引用等新块即停止），保证预览是清晰首句。
    /// </summary>
    private static string StripMarkdownForPreview(string text)
    {
        var normalizedLines = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                                  .Replace('\r', '\n')
                                  .Split('\n');

        var blockLines = new List<string>(4);
        foreach (var rawLine in normalizedLines)
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                if (blockLines.Count > 0) break;
                continue;
            }

            // 围栏行本身没有语义内容，直接跳过（围栏内的代码行仍会以文本形式折叠展示）。
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
                continue;

            if (blockLines.Count > 0 && IsMarkdownBlockStart(line)) break;
            blockLines.Add(line);
        }

        var builder = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var rawLine in blockLines)
        {
            // 只剥离行首的结构标记，保留正文里的普通符号（如 2*3、a-b）。
            var index = 0;
            while (index < rawLine.Length && rawLine[index] is '#' or '>' or '-' or '*' or '+')
            {
                index++;
                while (index < rawLine.Length && char.IsWhiteSpace(rawLine[index])) index++;
            }

            for (; index < rawLine.Length; index++)
            {
                var ch = rawLine[index];
                if (ch is '*' or '`')
                    continue;

                if (char.IsWhiteSpace(ch))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(ch);
            }

            if (builder.Length > 0) pendingSpace = true;
        }

        return builder.ToString().Trim();
    }

    /// <summary>判断一行是否开启新的 Markdown 结构块（标题 / 引用 / 列表 / 有序列表 / 围栏）。</summary>
    private static bool IsMarkdownBlockStart(string line)
    {
        var first = line[0];
        if (first is '#' or '>' or '-' or '*' or '+' or '`' or '~') return true;

        // 有序列表：1. / 1) / 10. 后接空格。
        var index = 0;
        while (index < line.Length && char.IsAsciiDigit(line[index])) index++;
        return index > 0
            && index + 1 < line.Length
            && (line[index] == '.' || line[index] == ')')
            && char.IsWhiteSpace(line[index + 1]);
    }

    /// <summary>截取首个句子（中文句号 / 问号 / 感叹号 / 分号，或英文句点、问号、感叹号、分号）。</summary>
    private static string ExtractFirstSentence(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var ch = text[index];
            if (ch is '。' or '！' or '？' or '；' or '!' or '?' or ';')
            {
                var sentence = text[..index].Trim();
                return sentence.Length > 0 ? sentence : text;
            }

            if (ch != '.') continue;
            // 英文句点只有在句末或后接空白时才视为断句，避免把版本号 / 小数误切成两句。
            var next = index + 1 < text.Length ? text[index + 1] : ' ';
            if (next == ' ' || index + 1 == text.Length)
            {
                var sentence = text[..index].Trim();
                return sentence.Length > 0 ? sentence : text;
            }
        }

        return text.Trim();
    }

    /// <summary>按最大字符数截断，超出时优先回退到最近的空格并追加省略号。</summary>
    private static string TruncateWithEllipsis(string text, int maxChars)
    {
        if (maxChars <= 0) return string.Empty;
        if (text.Length <= maxChars) return text;
        if (maxChars == 1) return "…";

        var limit = maxChars - 1;
        var cut = text[..Math.Min(limit, text.Length)];
        var lastSpace = cut.LastIndexOf(' ');
        if (lastSpace >= limit / 2) cut = cut[..lastSpace];
        return cut.TrimEnd() + "…";
    }
}
