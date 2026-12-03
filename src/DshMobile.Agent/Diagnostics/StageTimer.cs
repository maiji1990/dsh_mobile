#region

using System.Diagnostics;

#endregion

namespace DshMobile.Agent.Diagnostics;

/// <summary>
///     阶段计时器（A0 首屏可观测性）：把一次页面加载拆成若干命名阶段，逐段输出
///     <c>perf &lt;scope&gt;.&lt;stage&gt; ms=&lt;本段&gt; total=&lt;累计&gt;</c> 诊断行。
///     只读、无锁、无分配以外的副作用；未注入日志委托时完全不产生输出，
///     因此可以在生产构建中保留（真机取证需要 release 行为一致）。
/// </summary>
public sealed class StageTimer
{
    private readonly Action<string>? _note;
    private readonly string _scope;
    private readonly long _start;
    private long _last;

    /// <summary>以当前时刻为起点创建计时器。</summary>
    /// <param name="scope">日志前缀，例如 <c>plugin_detail</c>。</param>
    /// <param name="note">诊断输出委托；为 <see langword="null" /> 时不输出。</param>
    public StageTimer(string scope, Action<string>? note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scope);
        _scope = scope;
        _note = note;
        _start = Stopwatch.GetTimestamp();
        _last = _start;
    }

    /// <summary>结束当前阶段并输出该段耗时与自创建以来的累计耗时。</summary>
    /// <param name="stage">阶段名，例如 <c>inventory</c>。</param>
    /// <returns>本阶段耗时。</returns>
    public TimeSpan Mark(string stage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stage);
        var now = Stopwatch.GetTimestamp();
        var sinceLast = Stopwatch.GetElapsedTime(_last, now);
        var total = Stopwatch.GetElapsedTime(_start, now);
        _last = now;
        _note?.Invoke
            (
             $"perf {_scope}.{stage} ms={sinceLast.TotalMilliseconds:F0} total={total.TotalMilliseconds:F0}"
            );
        return sinceLast;
    }
}
