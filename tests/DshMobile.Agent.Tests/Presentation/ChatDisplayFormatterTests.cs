#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;

#endregion

namespace DshMobile.Agent.Tests.Presentation;

public sealed class ChatDisplayFormatterTests
{
    [Fact]
    public void FormatShortSessionTitle_FormatsUuidAndBlankTitles_KeepsNamedTitles()
    {
        Assert.Equal("PR09 OK reply", ChatDisplayFormatter.FormatShortSessionTitle("s1", "PR09 OK reply"));
        Assert.Equal
            (
             "未命名会话 · #bcce5e",
             ChatDisplayFormatter.FormatShortSessionTitle("bcce5e42-1234-4abc-9def-0123456789ab", null)
            );
        Assert.Equal
            (
             "未命名会话 · #bcce5e",
             ChatDisplayFormatter.FormatShortSessionTitle
                 ("session-bcce5e4c-67c8-45b6-a018-81babfcd2d26", "session-bcce5e4c-67c8-45b6-a018-81babfcd2d26")
            );
        Assert.Equal
            (
             "未命名会话 · #bcce5e",
             ChatDisplayFormatter.FormatShortSessionTitle("s1", "bcce5e42-1234-4abc-9def-0123456789ab")
            );
        Assert.Equal("未命名会话 · #1", ChatDisplayFormatter.FormatShortSessionTitle("sess-1", "   "));
    }

    [Fact]
    public void FormatRelativeSessionTime_UsesJustNowClockYesterdayAndMonthDayBuckets()
    {
        // 一律以本机时区构造时间，断言不依赖测试机所在时区。
        static DateTimeOffset LocalAt(int year, int month, int day, int hour, int minute)
        {
            var local = new DateTime(year, month, day, hour, minute, 0, DateTimeKind.Unspecified);
            return new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local));
        }

        var now = LocalAt(2026, 3, 18, 14, 30);
        Assert.Equal
            (
             "刚刚", ChatDisplayFormatter.FormatRelativeSessionTime
                 (
                  now.AddMinutes(-1).ToUnixTimeMilliseconds(), now
                 )
            );
        Assert.Equal
            (
             "09:20", ChatDisplayFormatter.FormatRelativeSessionTime
                 (
                  LocalAt(2026, 3, 18, 9, 20).ToUnixTimeMilliseconds(), now
                 )
            );
        Assert.Equal
            (
             "昨天", ChatDisplayFormatter.FormatRelativeSessionTime
                 (
                  LocalAt(2026, 3, 17, 23, 59).ToUnixTimeMilliseconds(), now
                 )
            );
        Assert.Equal
            (
             "03-01", ChatDisplayFormatter.FormatRelativeSessionTime
                 (
                  LocalAt(2026, 3, 1, 8, 0).ToUnixTimeMilliseconds(), now
                 )
            );
        Assert.Equal(string.Empty, ChatDisplayFormatter.FormatRelativeSessionTime(0, now));
    }

    [Fact]
    public void ExtractLastPathSegment_HandlesSlashBackslashAndTrailingSeparators()
    {
        Assert.Equal("projects", ChatDisplayFormatter.ExtractLastPathSegment("/root/projects"));
        Assert.Equal("dsh_mobile", ChatDisplayFormatter.ExtractLastPathSegment(@"D:\CSharp\Github\dsh_mobile\"));
        Assert.Equal("root", ChatDisplayFormatter.ExtractLastPathSegment("root"));
        Assert.Null(ChatDisplayFormatter.ExtractLastPathSegment("   "));
        Assert.Null(ChatDisplayFormatter.ExtractLastPathSegment(null));
    }

    [Fact]
    public void FormatCompactModelBadge_StripsProviderPrefixAndAppendsEffort()
    {
        var spec = new ModelSelectionSpec("deepseek-official", "deepseek-flash", "max");
        Assert.Equal
            (
             "deepseek-flash · max",
             ChatDisplayFormatter.FormatCompactModelBadge("deepseek-official/deepseek-flash · max", spec, "切换模型")
            );
        Assert.Equal
            (
             "deepseek-chat",
             ChatDisplayFormatter.FormatCompactModelBadge("deepseek-official/deepseek-chat", null, "切换模型")
            );
        Assert.Equal("切换模型", ChatDisplayFormatter.FormatCompactModelBadge(null, null, "切换模型"));
    }

    [Fact]
    public void FormatToolCallSummary_ExtractsHumanReadableFieldsAndFormatsDetailJson()
    {
        var bashSummary = ChatDisplayFormatter.FormatToolCallSummary
            (
             "bash",
             """{"description":"List user guide docs","command":"cd /opt/dshapp &&\nls user/guide"}"""
            );

        Assert.Equal("bash · List user guide docs", bashSummary.HeaderLabel);
        Assert.Equal("$ cd /opt/dshapp && ls user/guide", bashSummary.SummaryLine);
        Assert.Contains("&&", bashSummary.DetailJson);
        Assert.DoesNotContain("\\u0026", bashSummary.DetailJson);

        var truncatedBash = ChatDisplayFormatter.FormatToolCallSummary
            (
             "bash",
             """{"description": "Find registered command definitions", "command": "cd /opt/dshapp/runtime && grep -rn \"foo\"…"""
            );
        Assert.Equal("bash · Find registered command definitions", truncatedBash.HeaderLabel);
        Assert.StartsWith("$ cd /opt/dshapp/runtime && grep", truncatedBash.SummaryLine);

        var readSummary = ChatDisplayFormatter.FormatToolCallSummary
            (
             "read",
             """{"file_path":"/root/projects/docs/commands.md"}"""
            );

        Assert.Equal("read · commands.md", readSummary.HeaderLabel);
        Assert.Equal("/root/projects/docs/commands.md", readSummary.SummaryLine);

        var malformed = ChatDisplayFormatter.FormatToolCallSummary("custom", "{not-json");
        Assert.Equal("执行工具 · custom", malformed.HeaderLabel);
        Assert.Equal("{not-json", malformed.SummaryLine);
        Assert.Equal("{not-json", malformed.DetailJson);
    }

    [Fact]
    public void FormatToolCallSummary_UsesSingleSpaceBetweenGlobPatternAndPath()
    {
        var summary = ChatDisplayFormatter.FormatToolCallSummary
            (
             "glob",
             """{"pattern":"probe4","path":"/tmp"}"""
            );

        Assert.Equal("glob · tmp", summary.HeaderLabel);
        Assert.Equal("probe4 @ /tmp", summary.SummaryLine);
        Assert.DoesNotContain("  @ ", summary.SummaryLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KeptTranscriptStore_ListRecentAsync_OrdersNewestFirstAndSkipsCorrupt()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dshm-kept-list-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var t0 = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.Zero);
            var store1 = new KeptTranscriptStore(dir, time: new FixedTimeProvider(t0));
            var store2 = new KeptTranscriptStore(dir, time: new FixedTimeProvider(t0.AddMinutes(5)));

            await store1.SaveAsync
                (
                 new ChatSnapshot
                     (
                      1,
                      new SessionKey("local", "web", "sess-older"),
                      1,
                      RunPhase.Idle,
                      false,
                      false,
                      null,
                      [new UserMessageRow("msg:u1", 1, "u1", "hi", 0, false)],
                      TranscriptCounters.Zero,
                      "Older session"
                     )
                );

            await store2.SaveAsync
                (
                 new ChatSnapshot
                     (
                      2,
                      new SessionKey("local", "web", "sess-newer"),
                      2,
                      RunPhase.Idle,
                      false,
                      false,
                      null,
                      [new UserMessageRow("msg:u2", 1, "u2", "hello", 0, false)],
                      TranscriptCounters.Zero,
                      "Newer session"
                     )
                );

            await File.WriteAllTextAsync(Path.Combine(dir, "corrupt.kept.json"), "{broken json");

            var recent = await store2.ListRecentAsync(10);
            Assert.Equal(2, recent.Count);
            Assert.Equal("sess-newer", recent[0].Scope.SessionId);
            Assert.Equal("sess-older", recent[1].Scope.SessionId);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData(0, "0.0s")]
    [InlineData(100, "0.1s")]
    [InlineData(6_200, "6.2s")]
    [InlineData(9_999, "9.9s")]
    [InlineData(10_000, "10s")]
    [InlineData(27_999, "27s")]
    [InlineData(59_999, "59s")]
    [InlineData(60_000, "1m 0s")]
    [InlineData(468_000, "7m 48s")]
    [InlineData(3_599_999, "59m 59s")]
    [InlineData(3_600_000, "1h 0m")]
    [InlineData(7_500_000, "2h 5m")]
    public void FormatCompactDuration_UsesCompactRealDurationBuckets(long elapsedMs, string expected)
    {
        Assert.Equal(expected, ChatDisplayFormatter.FormatCompactDuration(elapsedMs));
    }

    [Fact]
    public void FormatCompactDuration_ClampsNegativeInputWithoutEstimating()
    {
        Assert.Equal("0.0s", ChatDisplayFormatter.FormatCompactDuration(-50));
    }

    [Theory]
    [InlineData("# 分析唤醒锁与后台耗电\n\n继续排查", "分析唤醒锁与后台耗电")]
    [InlineData("> **检查** `batterystats` 输出。第二句不应出现", "检查 batterystats 输出")]
    [InlineData("- 列出所有 `wakelock`\n- 对比待机电流", "列出所有 wakelock")]
    [InlineData("   \n\t ", "")]
    [InlineData(null, "")]
    [InlineData("```csharp\nvar x = 1;\n```", "var x = 1")]
    public void ExtractReasoningPreview_StripsMarkdownAndKeepsFirstSentence(string? text, string expected)
    {
        Assert.Equal(expected, ChatDisplayFormatter.ExtractReasoningPreview(text));
    }

    [Fact]
    public void ExtractReasoningPreview_TruncatesAtMaxCharsWithEllipsis()
    {
        var preview = ChatDisplayFormatter.ExtractReasoningPreview
        (
            "这是一个没有标点而且非常非常长的思考段落用于验证截断行为",
            10
        );

        Assert.Equal("这是一个没有标点而…", preview);
        Assert.Equal(10, preview.Length);
        Assert.Empty(ChatDisplayFormatter.ExtractReasoningPreview("内容", 0));
        Assert.Equal("…", ChatDisplayFormatter.ExtractReasoningPreview("内容", 1));
        Assert.Throws<ArgumentOutOfRangeException>
            (() => ChatDisplayFormatter.ExtractReasoningPreview("内容", -1));
    }

    [Fact]
    public void FormatProcessSummary_CompletedAndActiveUseReadableCounts()
    {
        var counts = new ProcessToolCounts(Read: 2, Search: 1, Edit: 1, Command: 4, Other: 1);

        Assert.Equal
        (
         "已思考 6 次 · 读取 2 个文件 · 搜索 1 次 · 编辑 1 个文件 · 运行 4 条命令 · 执行 1 个工具",
         ChatDisplayFormatter.FormatProcessSummary(6, counts)
        );

        Assert.Equal
        (
         "正在运行 bash · 检查唤醒锁",
         ChatDisplayFormatter.FormatProcessSummary
             (2, counts, isActive: true, activeStepSummary: "运行 bash · 检查唤醒锁")
        );

        Assert.Equal
        (
         "正在思考 · 1 步失败",
         ChatDisplayFormatter.FormatProcessSummary(0, ProcessToolCounts.Empty, 1, true, "思考")
        );
    }

    [Fact]
    public void FormatProcessSummary_HandlesZeroCountsAndErrors()
    {
        Assert.Equal("执行过程", ChatDisplayFormatter.FormatProcessSummary(0, ProcessToolCounts.Empty));
        Assert.Equal
        (
         "已思考 1 次 · 2 步失败",
         ChatDisplayFormatter.FormatProcessSummary(1, ProcessToolCounts.Empty, errorCount: 2)
        );
        Assert.Throws<ArgumentNullException>
            (() => ChatDisplayFormatter.FormatProcessSummary(0, null!));
    }

    [Fact]
    public void FormatProcessPreview_ComposesReasoningAndTerminalAction()
    {
        Assert.Equal
        (
         "💭 分析唤醒锁与后台耗电 · >_ dumpsys batterystats",
         ChatDisplayFormatter.FormatProcessPreview
             (
              ChatDisplayFormatter.ExtractReasoningPreview("分析唤醒锁与后台耗电。"),
              "$ dumpsys batterystats"
             )
        );

        Assert.Equal
        (
         "💭 仅思考",
         ChatDisplayFormatter.FormatProcessPreview("仅思考", null)
        );
        Assert.Equal(">_ ls -la", ChatDisplayFormatter.FormatProcessPreview(null, "  $ ls -la  "));
        Assert.Equal(string.Empty, ChatDisplayFormatter.FormatProcessPreview(null, "  "));
        Assert.Empty(ChatDisplayFormatter.FormatProcessPreview("内容", "动作", 0));
    }

    [Fact]
    public void FormatProcessPreview_TruncatesToMaxChars()
    {
        var preview = ChatDisplayFormatter.FormatProcessPreview
        (
            "这是一个很长很长的思考摘要用于截断",
            "运行命令",
            12
        );

        Assert.Equal(12, preview.Length);
        Assert.EndsWith("…", preview, StringComparison.Ordinal);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()
        {
            return utcNow;
        }
    }
}
