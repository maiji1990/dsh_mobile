#region

using System;

#endregion

namespace DshMobile.Core.Ui;

/// <summary>宿主窗口宽度档位（按 dp 计算，用于侧栏与双栏布局决策）。</summary>
public enum HostShellWidthClass
{
    /// <summary>紧凑宽度：仅底部导航 + 单页内容。</summary>
    Compact,

    /// <summary>中等宽度：使用侧栏导航（Rail），不启用双栏。</summary>
    MediumRail,

    /// <summary>展开宽度：宽屏侧栏，原生模式可启用双栏。</summary>
    Expanded
}

/// <summary>宿主外壳安全区与输入法（IME）避让计算后的布局结果（单位：px）。</summary>
/// <param name="RootLeft">根布局左内边距。</param>
/// <param name="RootTop">根布局上内边距。</param>
/// <param name="RootRight">根布局右内边距。</param>
/// <param name="RootBottom">根布局下内边距。</param>
/// <param name="ContentBottom">内容容器（tab_content）下内边距。</param>
/// <param name="PageLayerImeCompensation">页面层需要的 IME 补偿；单层避让下必须为 0。</param>
/// <param name="TotalBottomReserve">底部总避让高度（RootBottom + ContentBottom），用于视口高度核算。</param>
/// <param name="HideBottomBar">是否临时收起底部导航栏。</param>
public sealed record HostShellInsets
    (int RootLeft, int RootTop, int RootRight, int RootBottom, int ContentBottom, int PageLayerImeCompensation, int TotalBottomReserve, bool HideBottomBar);

/// <summary>宽度跨断点时的宿主外壳变更决策。</summary>
/// <param name="WidthClass">新宽度对应的宽度档位。</param>
/// <param name="IsWideRail">是否达到侧栏断点（600dp）。</param>
/// <param name="EnablesNativeDualPane">是否启用原生双栏；Web 主模式下恒为 false。</param>
/// <param name="AllowsWebResponsiveCss">是否允许页面使用响应式 CSS（窄于 768px 时允许）。</param>
/// <param name="RequiresHostRecreation">是否要求重建宿主 Activity；跨断点一律不重建。</param>
public sealed record HostShellWidthTransition
    (HostShellWidthClass WidthClass, bool IsWideRail, bool EnablesNativeDualPane, bool AllowsWebResponsiveCss, bool RequiresHostRecreation);

/// <summary>宿主底部导航栏与宽屏侧轨的显隐决策。</summary>
/// <param name="ShowBottomBar">是否显示窄屏底部导航栏（对话 / 工作区 / 设置）。</param>
/// <param name="ShowSideRail">是否显示宽屏左侧导航轨。</param>
public sealed record HostNavigationChromeVisibility(bool ShowBottomBar, bool ShowSideRail);

/// <summary>宿主安全区、IME 单层避让与宽度断点的纯托管策略（可脱离 Android 单测）。</summary>
public static class SafeAreaImePolicy
{
    /// <summary>侧栏导航断点（dp）：600dp 起使用侧栏。</summary>
    public const int RailBreakpointDp = 600;

    /// <summary>页面响应式 CSS 断点（px）：窄于该值时允许页面做响应式布局。</summary>
    public const int WebResponsiveBreakpointPx = 768;

    /// <summary>短视口判定阈值（dp）：可用高度不超过该值视为短视口。</summary>
    public const int ShortViewportHeightThresholdDp = 180;

    /// <summary>
    ///     计算根布局与内容容器的安全区/IME 内边距，严格保证系统栏与键盘只由单层避让（页面层补偿恒为 0）。
    /// </summary>
    /// <param name="barLeft">系统栏/刘海左侧安全区（px）。</param>
    /// <param name="barTop">系统栏/刘海顶部安全区（px）。</param>
    /// <param name="barRight">系统栏/刘海右侧安全区（px）。</param>
    /// <param name="barBottom">系统栏/手势条底部安全区（px）。</param>
    /// <param name="imeBottom">输入法底部高度（px）。</param>
    /// <param name="imeVisible">输入法是否可见。</param>
    /// <param name="hostConsumesIme">宿主是否接管 IME 避让；为 false 时由页面层自行补偿。</param>
    public static HostShellInsets ComputeShellInsets(int barLeft, int barTop, int barRight, int barBottom, int imeBottom, bool imeVisible, bool hostConsumesIme = true)
    {
        var left = Math.Max(0, barLeft);
        var top = Math.Max(0, barTop);
        var right = Math.Max(0, barRight);
        var bottomBar = Math.Max(0, barBottom);
        var ime = Math.Max(0, imeBottom);

        // 宿主消费 IME：根布局不再叠加底栏，改由内容容器承担 max(底栏, IME)。
        // 这样停靠键盘下不会与底栏双扣，悬浮键盘（imeBottom == 0）时也不会跌入三键导航栏/手势条。
        if (imeVisible && hostConsumesIme)
        {
            var contentBottom = Math.Max(bottomBar, ime);
            return new HostShellInsets
                (left, top, right, 0, contentBottom, 0, 0 + contentBottom, true);
        }

        // 键盘收起：底栏高度回到根布局，内容容器残留空白严格归零。
        if (!imeVisible)
            return new HostShellInsets(left, top, right, bottomBar, 0, 0, bottomBar, false);

        // 页面层接管 IME：宿主保持底栏，页面层读取 IME 高度做补偿。
        return new HostShellInsets(left, top, right, bottomBar, 0, ime, bottomBar, false);
    }

    /// <summary>按窗口宽度（dp）判定宽度档位：&lt;600 紧凑，600..767 侧栏，&gt;=768 展开。</summary>
    public static HostShellWidthClass ClassifyWidth(int widthDp)
    {
        if (widthDp < RailBreakpointDp) return HostShellWidthClass.Compact;
        return widthDp < WebResponsiveBreakpointPx ? HostShellWidthClass.MediumRail : HostShellWidthClass.Expanded;
    }

    /// <summary>
    ///     评估宽度变化时的外壳决策：仅更新侧栏/双栏/响应式开关，跨越 599/600 与 767/768 均不重建宿主。
    /// </summary>
    /// <param name="previousWidthDp">变化前宽度（dp）。</param>
    /// <param name="newWidthDp">变化后宽度（dp）。</param>
    /// <param name="webPrimary">是否处于 Web 主模式；Web 主模式下绝不启用原生双栏。</param>
    public static HostShellWidthTransition EvaluateWidthTransition(int previousWidthDp, int newWidthDp, bool webPrimary)
    {
        // 旧宽度只用于调用方自行记录/遥测，策略本身不做重建判定。
        _ = previousWidthDp;
        var widthClass = ClassifyWidth(newWidthDp);
        var isWideRail = newWidthDp >= RailBreakpointDp;
        var enablesNativeDualPane = !webPrimary && isWideRail;
        var allowsWebResponsiveCss = newWidthDp < WebResponsiveBreakpointPx;
        return new HostShellWidthTransition
            (widthClass, isWideRail, enablesNativeDualPane, allowsWebResponsiveCss, false);
    }

    /// <summary>扣除顶部安全区与底部总避让后的剩余视口高度，结果不为负。</summary>
    public static int ComputeRemainingViewportHeight(int totalHeight, int topInset, int bottomReserve)
    {
        return Math.Max(0, totalHeight - Math.Max(0, topInset) - Math.Max(0, bottomReserve));
    }

    /// <summary>可用高度（dp）是否属于短视口。</summary>
    public static bool IsShortViewport(int availableHeightDp)
    {
        return availableHeightDp <= ShortViewportHeightThresholdDp;
    }

    /// <summary>
    ///     计算宿主底部三栏导航与宽屏侧轨的显隐状态：
    ///     当处于对话页签且本机 DSH 官方界面已正常运行并就绪呈现时进入沉浸模式，隐藏原生底栏与侧轨；
    ///     一旦 DSH 停止、启动中、故障恢复或切入原生工作区/设置页，则立即恢复原生导航兜底。
    /// </summary>
    public static HostNavigationChromeVisibility ComputeNavigationChromeVisibility(
        bool isWideLayout,
        bool imeVisible,
        bool immersiveWebActive)
    {
        if (immersiveWebActive) return new HostNavigationChromeVisibility(false, false);
        return new HostNavigationChromeVisibility(!isWideLayout && !imeVisible, isWideLayout);
    }

    /// <summary>沉浸式主对话页「再按一次返回桌面」默认确认时间窗（毫秒）。</summary>
    public const long DoubleBackExitWindowMs = 2000L;

    /// <summary>
    ///     判定当前系统返回是否应立即退回桌面：
    ///     仅当距离上一次顶层返回提示在有效时间窗内（默认 2 秒）且时钟单调递增时返回 true；
    ///     首次按下、超过时间窗或时钟回拨一律返回 false（提示用户再按一次，防止边缘侧滑误退）。
    /// </summary>
    public static bool ShouldExitOnSecondBack(
        long nowElapsedMs,
        long lastBackHintElapsedMs,
        long windowMs = DoubleBackExitWindowMs)
    {
        if (lastBackHintElapsedMs <= 0 || windowMs <= 0) return false;
        var delta = nowElapsedMs - lastBackHintElapsedMs;
        return delta >= 0 && delta <= windowMs;
    }
}
