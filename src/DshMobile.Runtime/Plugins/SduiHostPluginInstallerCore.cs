using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace DshMobile.Runtime.Plugins;

/// <summary>
/// 两个 Host-only SDUI 插件安装器共享的原子写入与 <c>cordis.patch.yml</c> 补丁逻辑。
/// 只写目标插件自己的文件与一条 <c>insert</c> 记录；不联网、不执行包管理器、不改动其它条目与注释。
/// 目标文件不是 YAML 序列时拒绝改写，避免破坏用户自定义的 profile 补丁。
/// </summary>
internal static class SduiHostPluginInstallerCore
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>读取程序集内嵌的 UTF-8 文本资源；缺失时返回 <see langword="null"/>。</summary>
    public static string? ReadEmbeddedResource(Assembly assembly, string name)
    {
        using var stream = assembly.GetManifestResourceStream(name);
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        return reader.ReadToEnd();
    }

    /// <summary>内容不同才原子落盘；返回是否真的写入。</summary>
    public static bool WriteIfChanged(string path, string content)
    {
        if (File.Exists(path))
        {
            try
            {
                if (string.Equals(File.ReadAllText(path, Encoding.UTF8), content, StringComparison.Ordinal))
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 读不到就按需要重写处理，真正失败会在下面的写入阶段暴露。
            }
        }

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = string.Concat(path, ".tmp-", Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temporaryPath, content, Utf8NoBom);
            File.Move(temporaryPath, path, overwrite: true);
            return true;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 临时文件清理失败不影响已完成的原子替换。
                }
            }
        }
    }

    /// <summary>
    /// 在 <c>cordis.patch.yml</c> 顶层数组追加指定插件的 <c>insert</c> 记录；
    /// 已存在时只确保条目带 <c>inject: [typert]</c>。文件不是 YAML 序列时拒绝改写。
    /// </summary>
    public static (bool Ok, bool Changed, string? Diagnostic) EnsurePatchEntry(
        string patchFile,
        string entryId,
        string packageName)
    {
        var raw = File.Exists(patchFile)
            ? File.ReadAllText(patchFile, Encoding.UTF8)
            : string.Empty;
        var normalized = raw.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var trimmed = normalized.Trim();

        // 模板形态：注释 + 末尾的空数组 `[]`。它不是“非序列文件”，而是空序列，必须能追加。
        var codeLines = normalized
            .Split('\n')
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0 && !line.StartsWith('#'))
            .ToArray();

        if (trimmed.Length > 0 && !(trimmed == "[]" || (codeLines.Length == 1 && codeLines[0] == "[]")))
        {
            foreach (var line in normalized.Split('\n'))
            {
                var candidate = line.Trim();
                if (candidate.Length == 0 || candidate.StartsWith('#'))
                {
                    continue;
                }

                // 序列项必须以 '-' 开头；缩进行属于上一个序列项的映射体，允许通过。
                if (!line.StartsWith('-') && !char.IsWhiteSpace(line[0]))
                {
                    return (false, false, "profile cordis.patch.yml 不是 YAML 序列，拒绝改写。");
                }
            }
        }

        var lines = normalized.Split('\n');
        var patchEntryRegex = PatchEntryRegex(entryId);
        for (var index = 0; index < lines.Length; index++)
        {
            if (!patchEntryRegex.IsMatch(lines[index]))
            {
                continue;
            }

            // 已有条目可能由旧版安装器写入（没有 inject）。Cordis loader 只从 entry options
            // 解析依赖，插件里的 `export const inject` 对 loader 装载不生效；缺 inject 时
            // 插件 Context 读 ctx.typert 会抛错，最终变成 gateway/internal。
            var updatedLines = EnsureTypertInject(lines, index);
            if (updatedLines is null)
            {
                return (true, false, null);
            }

            var upgraded = string.Join('\n', updatedLines);
            return WritePatch(patchFile, upgraded);
        }

        string prefix;
        if (normalized.Length == 0 || trimmed == "[]")
        {
            prefix = string.Empty;
        }
        else if (codeLines.Length == 1 && codeLines[0] == "[]")
        {
            // 保留模板注释，只把最后的空数组替换为 insert 记录。
            var index = normalized.LastIndexOf("[]", StringComparison.Ordinal);
            prefix = normalized[..index];
        }
        else
        {
            prefix = normalized.EndsWith('\n') ? normalized : normalized + "\n";
        }
        var updated = string.Concat(
            prefix,
            "- insert:\n",
            "    - id: ", entryId, "\n",
            "      name: '", packageName, "'\n",
            "      inject: [typert]\n");

        return WritePatch(patchFile, updated);
    }

    private static Regex PatchEntryRegex(string entryId) =>
        new(
            @"^\s*-\s+id:\s*['""]?" + Regex.Escape(entryId) + @"['""]?\s*$",
            RegexOptions.CultureInvariant);

    /// <summary>
    /// 保证命中的插件条目声明 <c>inject: [typert]</c>。
    /// 返回更新后的行（未变化时返回 <see langword="null"/>）。
    /// </summary>
    private static string[]? EnsureTypertInject(string[] lines, int entryIndex)
    {
        var entryIndent = LeadingWhitespace(lines[entryIndex]);
        var entryEnd = entryIndex + 1;
        while (entryEnd < lines.Length)
        {
            var line = lines[entryEnd];
            var trimmed = line.TrimStart();
            if (trimmed.Length > 0 && trimmed[0] == '-' && LeadingWhitespace(line) == entryIndent)
            {
                break;
            }

            entryEnd++;
        }

        // 以 name 行的缩进为准；手工格式化的 profile 可能用 4 空格而不是安装器的 2 空格。
        var propertyIndent = entryIndent + "  ";
        for (var index = entryIndex + 1; index < entryEnd; index++)
        {
            var candidate = lines[index];
            if (LeadingWhitespace(candidate) != entryIndent &&
                candidate.TrimStart().StartsWith("name:", StringComparison.Ordinal))
            {
                propertyIndent = LeadingWhitespace(candidate);
                break;
            }
        }

        for (var index = entryIndex + 1; index < entryEnd; index++)
        {
            // 只认条目直属属性；config 下更深缩进的同名键不属于本插件 entry。
            if (LeadingWhitespace(lines[index]) != propertyIndent)
            {
                continue;
            }

            var trimmed = lines[index].TrimStart();
            if (!trimmed.StartsWith("inject:", StringComparison.Ordinal))
            {
                continue;
            }

            var value = trimmed["inject:".Length..].Trim();
            if (value.Contains("typert", StringComparison.Ordinal))
            {
                return null;
            }

            var upgraded = value.EndsWith(']')
                ? string.Concat(
                    propertyIndent,
                    "inject: ",
                    value[..^1].TrimEnd(),
                    value[..^1].TrimEnd().EndsWith('[') ? string.Empty : ", ",
                    "typert]")
                : string.Concat(propertyIndent, "inject: [typert]");
            var copy = (string[])lines.Clone();
            copy[index] = upgraded;
            return copy;
        }

        // 没有 inject 行：插到 name 行之后（没有 name 就紧接 id）。
        var insertAfter = entryIndex;
        for (var index = entryIndex + 1; index < entryEnd; index++)
        {
            if (lines[index].TrimStart().StartsWith("name:", StringComparison.Ordinal))
            {
                insertAfter = index;
                break;
            }
        }

        var result = new List<string>(lines.Length + 1);
        result.AddRange(lines.Take(insertAfter + 1));
        result.Add(string.Concat(propertyIndent, "inject: [typert]"));
        result.AddRange(lines.Skip(insertAfter + 1));
        return result.ToArray();
    }

    private static string LeadingWhitespace(string line)
    {
        var length = 0;
        while (length < line.Length && char.IsWhiteSpace(line[length]))
        {
            length++;
        }

        return line[..length];
    }

    /// <summary>原子替换补丁文件；写失败返回失败结果，绝不留下半截内容。</summary>
    private static (bool Ok, bool Changed, string? Diagnostic) WritePatch(string patchFile, string content)
    {
        var directory = Path.GetDirectoryName(patchFile);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = string.Concat(patchFile, ".tmp-", Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(temporaryPath, content, Utf8NoBom);
            File.Move(temporaryPath, patchFile, overwrite: true);
            return (true, true, null);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 临时文件清理失败不影响已完成的原子替换。
                }
            }
        }
    }
}
