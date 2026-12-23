#region

using System.Xml.Linq;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     5A：后台预热默认开启的源码契约。Android 偏好与资源无法在纯托管测试里实例化，这里直接钉住源码，
///     防止默认值被改回 false 或文案仍写着“默认关闭”。
/// </summary>
public sealed class WarmupDefaultsContractTests
{
    private static string AndroidDir => Path.Combine(Repo.Root, "src", "DshMobile.Android");

    private static string UiPrefs => File.ReadAllText(Path.Combine(AndroidDir, "Ui", "UiPrefs.cs"));

    private static string MainActivity => File.ReadAllText(Path.Combine(AndroidDir, "MainActivity.cs"));

    private static string StringResource(string name)
    {
        var doc = XDocument.Load(Path.Combine(AndroidDir, "Resources", "values", "strings.xml"));
        return doc.Descendants("string")
                  .Single(e => (string?)e.Attribute("name") == name)
                  .Value;
    }

    [Fact]
    public void EagerWarmup_DefaultsToEnabled()
    {
        Assert.Contains("GetBoolean(EagerWarmupKey, true)", UiPrefs, StringComparison.Ordinal);
        Assert.DoesNotContain("GetBoolean(EagerWarmupKey, false)", UiPrefs, StringComparison.Ordinal);
    }

    [Fact]
    public void WarmupSettingText_StatesSilentWarmupAndProtections()
    {
        // 副标题已精简为 ≤2 行：保留“静默预热 / 低电量 / 温控 / 自动跳过”等关键语义。
        foreach (var key in new[] { "more_warmup_sub", "more_warmup_short_sub" })
        {
            var text = StringResource(key);
            Assert.Contains("静默预热", text, StringComparison.Ordinal);
            Assert.Contains("低电量", text, StringComparison.Ordinal);
            Assert.Contains("温控", text, StringComparison.Ordinal);
            Assert.Contains("自动跳过", text, StringComparison.Ordinal);
            Assert.DoesNotContain("默认关闭", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MainActivity_PassesTheRealPreference_NotAHardCodedTrue()
    {
        Assert.Contains("TryWarmupAsync(enabled, lowBattery, powerSave)", MainActivity, StringComparison.Ordinal);
        Assert.Contains("var enabled = UiPrefs.EagerWarmupEnabled(this);", MainActivity, StringComparison.Ordinal);
    }

    [Fact]
    public void SilentWarmup_DoesNotRunTheLanPermissionGate()
    {
        var start = MainActivity.IndexOf("private async Task TryEagerWarmupAsync", StringComparison.Ordinal);
        Assert.True(start >= 0, "未找到 TryEagerWarmupAsync 方法声明。");

        var method = ExtractMethodBody(MainActivity, start);
        Assert.False(string.IsNullOrWhiteSpace(method), "未能按花括号配对提取 TryEagerWarmupAsync 完整方法体。");
        Assert.DoesNotContain("LocalNetworkAccess", method, StringComparison.Ordinal);
        Assert.DoesNotContain("RequestPermissions", method, StringComparison.Ordinal);
    }

    // 从方法声明起按花括号深度配对提取完整方法体（跳过简单字符串/字符字面量与注释）。
    private static string ExtractMethodBody(string source, int declarationStart)
    {
        var openBrace = source.IndexOf('{', declarationStart);
        if (openBrace < 0)
            return string.Empty;

        var depth = 0;
        for (var i = openBrace; i < source.Length; i++)
        {
            var c = source[i];
            if (c == '"' || c == '\'')
            {
                var quote = c;
                i++;
                while (i < source.Length)
                {
                    if (source[i] == '\\')
                    {
                        i += 2;
                        continue;
                    }
                    if (source[i] == quote)
                        break;
                    i++;
                }
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                var newline = source.IndexOf('\n', i + 2);
                if (newline < 0)
                    break;
                i = newline;
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0)
                    break;
                i = close + 1;
                continue;
            }
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                    return source[declarationStart..(i + 1)];
            }
        }
        return string.Empty;
    }
}
