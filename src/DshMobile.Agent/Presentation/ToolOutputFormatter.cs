using System.Text;
using System.Text.Json;
using DshMobile.Agent.Engines;

namespace DshMobile.Agent.Presentation;

/// <summary>
/// 工具输出展示层格式化（切片 2 / S1）：把插件返回的“标量 JSON”整理成可读的键值文本。
/// 只使用 <see cref="JsonDocument"/> 做只读解析，不反序列化为强类型、不反射、不生成动态代码，
/// 因而保持 DshMobile.Agent 的 Full Trim / AOT 安全约束。
/// 终端 / 代码 / 文件类工具，以及超长、嵌套、非法 JSON 一律返回 <c>false</c>，由调用方回退原始文本。
/// </summary>
public static class ToolOutputFormatter
{
    /// <summary>原始输出上限 32 KiB；超过后不再尝试格式化，避免长输出解析成本。</summary>
    private const int MaxRawOutputChars = 32 * 1024;

    /// <summary>标量对象的属性数上限（1..8）。</summary>
    private const int MaxObjectProperties = 8;

    /// <summary>标量对象中单个字符串值的长度上限。</summary>
    private const int MaxScalarStringLength = 160;

    /// <summary>标量对象属性值允许的极简数组长度上限。</summary>
    private const int MaxInlineScalarArrayItems = 4;

    /// <summary>轻量对象数组的条目数上限（1..5）。</summary>
    private const int MaxArrayItems = 5;

    /// <summary>轻量对象数组每个条目提取的属性数上限。</summary>
    private const int MaxArrayPreviewProperties = 3;

    /// <summary>轻量对象数组单个值的长度上限。</summary>
    private const int MaxArrayValueLength = 80;

    private const string CodeFence = "```";

    /// <summary>
    /// 明显输出代码 / 终端 / 文件内容的工具名（大小写不敏感）。命中后保留原始文本，
    /// 避免 JSON 美化破坏 <c>$ </c> 命令行高亮与 stdout / stderr 的原貌。
    /// </summary>
    private static readonly HashSet<string> NonStructuredToolNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bash",
        "shell",
        "sh",
        "zsh",
        "powershell",
        "pwsh",
        "cmd",
        "exec",
        "execute",
        "run_command",
        "run_terminal_cmd",
        "terminal",
        "read_file",
        "write_file",
        "edit_file",
        "replace_in_file",
        "apply_patch",
        "diff",
    };

    /// <summary>工具名命名空间分隔符（不含双下划线，MCP 前缀单独处理）。</summary>
    private static readonly char[] ToolNameSeparators = ['.', ':', '/', '\\'];

    /// <summary>对象数组中优先展示的可读键（顺序即优先级）。</summary>
    private static readonly string[] PreferredArrayKeys = ["name", "title", "label", "id", "status"];

    /// <summary>
    /// 尝试把工具输出格式化为结构化键值文本。
    /// 成功时 <paramref name="formattedText"/> 为多行文本（对象）或编号单行（对象数组）；失败时为空串。
    /// </summary>
    public static bool TryFormatStructuredJson(string? toolName, string? rawOutput, out string formattedText)
    {
        formattedText = string.Empty;
        if (string.IsNullOrWhiteSpace(rawOutput) || rawOutput.Length > MaxRawOutputChars)
        {
            return false;
        }

        if (IsNonStructuredTool(toolName))
        {
            return false;
        }

        var trimmed = rawOutput.Trim();
        if (trimmed.Length == 0 || (trimmed[0] != '{' && trimmed[0] != '['))
        {
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(trimmed);
        }
        catch (JsonException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                return TryFormatScalarObject(root, out formattedText);
            }

            if (root.ValueKind == JsonValueKind.Array)
            {
                return TryFormatObjectArray(root, out formattedText);
            }

            return false;
        }
    }

    /// <summary>
    /// 判断工具名是否属于终端 / 代码 / 文件类。支持命名空间前缀（如 <c>functions.bash</c>、
    /// <c>mcp__filesystem__read_file</c>），但仅按完整名或最后一段精确匹配，避免误伤普通 JSON 插件工具。
    /// </summary>
    private static bool IsNonStructuredTool(string? toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName))
        {
            return false;
        }

        var name = toolName.Trim();
        if (NonStructuredToolNames.Contains(name))
        {
            return true;
        }

        return NonStructuredToolNames.Contains(GetLastToolNameSegment(name));
    }

    /// <summary>取工具名的最后一段：先按 <c>. : / \</c> 切分，再处理 MCP 风格的双下划线前缀。</summary>
    private static string GetLastToolNameSegment(string name)
    {
        var cut = -1;
        foreach (var separator in ToolNameSeparators)
        {
            var index = name.LastIndexOf(separator);
            if (index > cut)
            {
                cut = index;
            }
        }

        var doubleUnderscore = name.LastIndexOf("__", StringComparison.Ordinal);
        if (doubleUnderscore >= 0 && doubleUnderscore + 1 > cut)
        {
            cut = doubleUnderscore + 1;
        }

        return cut < 0 ? name : name[(cut + 1)..];
    }

    /// <summary>标量对象：1..8 个属性，值为标量或 ≤4 个标量的极简数组。</summary>
    private static bool TryFormatScalarObject(JsonElement root, out string formattedText)
    {
        formattedText = string.Empty;

        var propertyCount = 0;
        foreach (var property in root.EnumerateObject())
        {
            propertyCount++;
            if (propertyCount > MaxObjectProperties)
            {
                return false;
            }

            if (!IsSafeLabel(property.Name)
                || !TryFormatScalarValue(property.Value, MaxScalarStringLength, out _))
            {
                return false;
            }
        }

        if (propertyCount == 0)
        {
            return false;
        }

        var builder = new StringBuilder();
        foreach (var property in root.EnumerateObject())
        {
            if (!TryFormatScalarValue(property.Value, MaxScalarStringLength, out var valueText))
            {
                return false;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            var key = SecretRedactor.RedactAndTruncate(property.Name, 64);
            // 对整行统一脱敏：既能命中已知令牌前缀，也能命中 "password: xxx" 这类键值形态。
            var line = $"{key}: {valueText}";
            builder.Append(SecretRedactor.RedactAndTruncate(line, MaxScalarStringLength + 64));
        }

        formattedText = builder.ToString();
        return formattedText.Length > 0;
    }

    /// <summary>轻量对象数组：1..5 个元素，每个元素取最多 3 个标量属性拼成编号单行。</summary>
    private static bool TryFormatObjectArray(JsonElement root, out string formattedText)
    {
        formattedText = string.Empty;

        var count = 0;
        foreach (var item in root.EnumerateArray())
        {
            count++;
            if (count > MaxArrayItems || item.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!TryBuildArrayLine(item, out _))
            {
                return false;
            }
        }

        if (count == 0)
        {
            return false;
        }

        var lines = new List<string>(count);
        var index = 0;
        foreach (var item in root.EnumerateArray())
        {
            index++;
            if (!TryBuildArrayLine(item, out var line))
            {
                return false;
            }

            lines.Add($"{index}. {line}");
        }

        formattedText = string.Join('\n', lines);
        return true;
    }

    /// <summary>
    /// 为数组中的一个对象生成紧凑单行（如 <c>name=foo · status=ok</c>）。
    /// 任一属性为嵌套对象 / 数组（复杂嵌套）即判定不适配，回退原始文本。
    /// </summary>
    private static bool TryBuildArrayLine(JsonElement item, out string line)
    {
        line = string.Empty;

        var properties = new List<JsonProperty>();
        foreach (var property in item.EnumerateObject())
        {
            if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return false;
            }

            properties.Add(property);
        }

        if (properties.Count == 0)
        {
            return false;
        }

        var selected = new List<JsonProperty>(MaxArrayPreviewProperties);
        var selectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 先按可读键优先级挑选，再按声明顺序补齐到 3 个。
        foreach (var preferred in PreferredArrayKeys)
        {
            if (selected.Count >= MaxArrayPreviewProperties)
            {
                break;
            }

            foreach (var property in properties)
            {
                if (!string.Equals(property.Name, preferred, StringComparison.OrdinalIgnoreCase)
                    || !selectedNames.Add(property.Name))
                {
                    continue;
                }

                selected.Add(property);
                break;
            }
        }

        foreach (var property in properties)
        {
            if (selected.Count >= MaxArrayPreviewProperties)
            {
                break;
            }

            if (selectedNames.Add(property.Name))
            {
                selected.Add(property);
            }
        }

        if (selected.Count == 0)
        {
            return false;
        }

        var parts = new List<string>(selected.Count);
        foreach (var property in selected)
        {
            if (!TryFormatScalarValue(property.Value, MaxArrayValueLength, out var valueText))
            {
                return false;
            }

            if (!IsSafeLabel(property.Name))
            {
                return false;
            }

            var key = SecretRedactor.RedactAndTruncate(property.Name, 48);
            var value = SecretRedactor.RedactAndTruncate(valueText, MaxArrayValueLength);
            parts.Add(SecretRedactor.RedactAndTruncate($"{key}={value}", MaxArrayValueLength + 48));
        }

        line = string.Join(" · ", parts);
        return true;
    }

    /// <summary>
    /// 标量值转文本；字符串需满足长度、无换行、无代码围栏。极简数组只允许 ≤4 个标量元素。
    /// </summary>
    private static bool TryFormatScalarValue(JsonElement value, int maxStringLength, out string text)
    {
        text = string.Empty;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var raw = value.GetString() ?? string.Empty;
                if (!IsSafeSingleLineString(raw, maxStringLength))
                {
                    return false;
                }

                text = raw;
                return true;

            case JsonValueKind.Number:
                text = value.GetRawText();
                return true;

            case JsonValueKind.True:
                text = "true";
                return true;

            case JsonValueKind.False:
                text = "false";
                return true;

            case JsonValueKind.Null:
                text = "null";
                return true;

            case JsonValueKind.Array:
                return TryFormatInlineScalarArray(value, maxStringLength, out text);

            default:
                return false;
        }
    }

    /// <summary>极简标量数组（≤4 项）：格式化为 <c>[a, b]</c>；空数组为 <c>[]</c>。</summary>
    private static bool TryFormatInlineScalarArray(JsonElement value, int maxStringLength, out string text)
    {
        text = string.Empty;

        var items = new List<string>();
        foreach (var element in value.EnumerateArray())
        {
            if (element.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
            {
                return false;
            }

            if (!TryFormatScalarValue(element, maxStringLength, out var itemText))
            {
                return false;
            }

            items.Add(itemText);
            if (items.Count > MaxInlineScalarArrayItems)
            {
                return false;
            }
        }

        text = $"[{string.Join(", ", items)}]";
        return true;
    }

    /// <summary>单行字符串校验：长度上限、不含 CR/LF、不含代码围栏。</summary>
    private static bool IsSafeSingleLineString(string value, int maxLength) =>
        value.Length <= maxLength
        && value.AsSpan().IndexOfAny('\r', '\n') < 0
        && !value.Contains(CodeFence, StringComparison.Ordinal);

    /// <summary>键名校验：长度合理、不含换行，避免破坏行式布局。</summary>
    private static bool IsSafeLabel(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && name.Length <= 64
        && name.AsSpan().IndexOfAny('\r', '\n') < 0;
}
