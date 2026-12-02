#region

using DshMobile.Agent.Presentation;
using System.Globalization;
using System.Text;

#endregion

namespace DshMobile.Agent.Tests.Presentation;

/// <summary>切片 2 / S1：工具输出结构化格式化的边界、安全与回退行为。</summary>
public sealed class ToolOutputFormatterTests
{
    [Fact]
    public void TryFormatStructuredJson_FormatsScalarObject_WithInlineScalarArray()
    {
        const string json = """
                            {"name":"demo","count":3,"ok":true,"missing":null,"tags":["a","b"]}
                            """;

        var ok = ToolOutputFormatter.TryFormatStructuredJson("plugin.status", json, out var formatted);

        Assert.True(ok);
        Assert.Equal
            (
             "name: demo\ncount: 3\nok: true\nmissing: null\ntags: [a, b]",
             formatted
            );
    }

    [Fact]
    public void TryFormatStructuredJson_AcceptsOneAndEightProperties()
    {
        Assert.True(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", """{"only":1}""", out var one));
        Assert.Equal("only: 1", one);

        var eight = BuildScalarObject(8);
        Assert.True(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", eight, out var formatted));
        Assert.Equal(8, formatted.Split('\n').Length);
    }

    [Fact]
    public void TryFormatStructuredJson_RejectsMoreThanEightProperties()
    {
        var json = BuildScalarObject(9);

        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", json, out var formatted));
        Assert.Equal(string.Empty, formatted);
    }

    [Fact]
    public void TryFormatStructuredJson_RejectsNestedObjectOrComplexArray()
    {
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"outer":{"inner":1}}""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"items":[["nested"]]}""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"items":[{"a":1}]}""", out _
                 )
            );
    }

    [Fact]
    public void TryFormatStructuredJson_RejectsMultilineOverlongOrFencedStrings()
    {
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"text":"line1\nline2"}""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", $$"""{"text":"{{new string('x', 161)}}"}""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"text":"before ```code``` after"}""", out _
                 )
            );
    }

    [Fact]
    public void TryFormatStructuredJson_RejectsInlineArrayLongerThanFourScalars()
    {
        Assert.True
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"tags":["a","b","c","d"]}""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.tool", """{"tags":["a","b","c","d","e"]}""", out _
                 )
            );
    }

    [Fact]
    public void TryFormatStructuredJson_FormatsObjectArray_PreferringReadableKeys()
    {
        const string json = """
                            [
                              {"description":"ignored","name":"alpha","status":"ok","id":7},
                              {"title":"beta","status":"warn"}
                            ]
                            """;

        var ok = ToolOutputFormatter.TryFormatStructuredJson("plugin.list", json, out var formatted);

        Assert.True(ok);
        Assert.Equal("1. name=alpha · id=7 · status=ok\n2. title=beta · status=warn", formatted);
    }

    [Fact]
    public void TryFormatStructuredJson_AcceptsFiveItems_AndRejectsMore()
    {
        var five = "[" + string.Join(",", Enumerable.Range(0, 5).Select(i => $$"""{"name":"n{{i}}"}""")) + "]";
        Assert.True(ToolOutputFormatter.TryFormatStructuredJson("plugin.list", five, out var formatted));
        Assert.Equal(5, formatted.Split('\n').Length);

        var six = "[" + string.Join(",", Enumerable.Range(0, 6).Select(i => $$"""{"name":"n{{i}}"}""")) + "]";
        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.list", six, out _));
    }

    [Fact]
    public void TryFormatStructuredJson_RejectsArrayWithNonObjectOrNestedItem()
    {
        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.list", """["a","b"]""", out _));
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.list", """[{"name":"a","meta":{"k":1}}]""", out _
                 )
            );
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.list", """[{"name":"a","tags":["x"]}]""", out _
                 )
            );
        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.list", """[{}]""", out _));
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("BASH")]
    [InlineData("shell")]
    [InlineData("exec")]
    [InlineData("run_command")]
    [InlineData("terminal")]
    [InlineData("read_file")]
    [InlineData("write_file")]
    [InlineData("edit_file")]
    [InlineData("diff")]
    [InlineData("functions.bash")]
    [InlineData("mcp__filesystem__read_file")]
    public void TryFormatStructuredJson_SkipsTerminalCodeAndFileTools(string toolName)
    {
        Assert.False
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  toolName, """{"name":"demo","status":"ok"}""", out var formatted
                 )
            );
        Assert.Equal(string.Empty, formatted);
    }

    [Fact]
    public void TryFormatStructuredJson_FormatsOrdinaryPluginJsonTool()
    {
        Assert.True
            (
             ToolOutputFormatter.TryFormatStructuredJson
                 (
                  "plugin.json_status", """{"name":"demo","status":"ok"}""", out var formatted
                 )
            );
        Assert.Equal("name: demo\nstatus: ok", formatted);
    }

    [Fact]
    public void TryFormatStructuredJson_RedactsSecretsInObjectAndArray()
    {
        const string objectJson = """
                                  {"password":"hunter2","api_key":"sk-live-abcdef123456","note":"hi"}
                                  """;
        Assert.True(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", objectJson, out var objectText));
        Assert.DoesNotContain("hunter2", objectText, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-abcdef123456", objectText, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", objectText, StringComparison.Ordinal);

        const string arrayJson = """
                                 [{"name":"alpha","password":"hunter2"},{"name":"beta","token":"sk-live-abcdef123456"}]
                                 """;
        Assert.True(ToolOutputFormatter.TryFormatStructuredJson("plugin.list", arrayJson, out var arrayText));
        Assert.DoesNotContain("hunter2", arrayText, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-live-abcdef123456", arrayText, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", arrayText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{invalid")]
    [InlineData("\"scalar\"")]
    [InlineData("123")]
    [InlineData("{}{}")]
    public void TryFormatStructuredJson_ReturnsFalseForEmptyOrInvalidJson(string raw)
    {
        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", raw, out var formatted));
        Assert.Equal(string.Empty, formatted);
    }

    [Fact]
    public void TryFormatStructuredJson_ReturnsFalseForOutputOver32KiB()
    {
        var raw = "{" + $"\"blob\":\"{new string('x', 32 * 1024)}\"" + "}";

        Assert.False(ToolOutputFormatter.TryFormatStructuredJson("plugin.tool", raw, out var formatted));
        Assert.Equal(string.Empty, formatted);
    }

    private static string BuildScalarObject(int count)
    {
        var builder = new StringBuilder("{");
        for (var i = 0; i < count; i++)
        {
            if (i > 0) builder.Append(',');

            builder.Append(CultureInfo.InvariantCulture, $"\"p{i}\":{i}");
        }

        return builder.Append('}').ToString();
    }
}
