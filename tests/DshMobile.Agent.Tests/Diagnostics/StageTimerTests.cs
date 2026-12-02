#region

using DshMobile.Agent.Diagnostics;
using System.Globalization;

#endregion

namespace DshMobile.Agent.Tests.Diagnostics;

/// <summary>
///     A0 首屏可观测性：锁定 `StageTimer` 的输出格式（`perf &lt;scope&gt;.&lt;stage&gt; ms=… total=…`），
///     保证真机日志可直接按前缀 grep；未注入委托时不得产生任何输出或副作用。
/// </summary>
public sealed class StageTimerTests
{
    [Fact]
    public void Mark_WithoutNote_DoesNothing()
    {
        var timer = new StageTimer("plugin_detail", null);

        var elapsed = timer.Mark("inventory");

        Assert.True(elapsed >= TimeSpan.Zero);
    }

    [Fact]
    public void Mark_WithNote_WritesScopeStageAndTotals()
    {
        var lines = new List<string>();
        var timer = new StageTimer("plugin_detail", lines.Add);

        timer.Mark("inventory");
        timer.Mark("bundle");

        Assert.Equal(2, lines.Count);
        Assert.StartsWith("perf plugin_detail.inventory ms=", lines[0], StringComparison.Ordinal);
        Assert.Contains(" total=", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("perf plugin_detail.bundle ms=", lines[1], StringComparison.Ordinal);
        Assert.Contains(" total=", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Mark_TotalIsCumulative()
    {
        var lines = new List<string>();
        var timer = new StageTimer("plugin_inventory", lines.Add);

        timer.Mark("gateway");
        timer.Mark("cli");

        var firstTotal = ParseTotal(lines[0]);
        var secondTotal = ParseTotal(lines[1]);

        Assert.True(secondTotal >= firstTotal);
    }

    private static double ParseTotal(string line)
    {
        var index = line.LastIndexOf(" total=", StringComparison.Ordinal);
        Assert.True(index >= 0, line);
        return double.Parse(line[(index + " total=".Length)..], CultureInfo.InvariantCulture);
    }
}
