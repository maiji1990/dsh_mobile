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
/// <param name="ContentBottom">内容区（main_shell_content）下内边距。</param>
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
/// <param name="ShowBottomBar">是否显示窄屏底部导航栏。</param>
/// <param name="ShowSideRail">是否显示宽屏左侧导航轨。</param>
public sealed record HostNavigationChromeVisibility(bool ShowBottomBar, bool ShowSideRail);

/// <summary>极简双态壳当前激活的视图。</summary>
public enum TwoStateShellView
{
    /// <summary>启动覆盖层：运行层未就绪时显示启动、导入与诊断界面。</summary>
    LaunchOverlay,

    /// <summary>全屏门户：DSH 就绪后整屏呈现官方对话界面。</summary>
    FullscreenPortal
}

/// <summary>极简双态壳的系统返回键动作决策。</summary>
public enum TwoStateBackAction
{
    /// <summary>交由门户执行 WebView 历史后退。</summary>
    PortalHistoryBack,

    /// <summary>提示用户再按一次返回以退回桌面。</summary>
    DoubleBackPrompt,

    /// <summary>双击确认已成立，退回桌面。</summary>
    DoubleBackExitToHome,

    /// <summary>收起启动覆盖层中展开的日志面板。</summary>
    CollapseLaunchLogs,

    /// <summary>交还系统默认返回处理。</summary>
    SystemBack
}

/// <summary>极简双态壳的布局决策结果。</summary>
/// <param name="ActiveView">当前激活的视图。</param>
/// <param name="OverlayVisible">启动覆盖层是否可见。</param>
/// <param name="PortalVisible">门户宿主是否可见；保持挂载测量以消除切态白屏。</param>
/// <param name="Insets">宿主外壳安全区与 IME 避让结果。</param>
/// <param name="RequiresHostRecreation">是否要求重建宿主 Activity；双态切换恒为 false。</param>
public sealed record TwoStateShellLayout(
    TwoStateShellView ActiveView,
    bool OverlayVisible,
    bool PortalVisible,
    HostShellInsets Insets,
    bool RequiresHostRecreation);

/// <summary>极简双态壳沉浸式安全区与单层 IME 消费结果（单位：px）。</summary>
/// <param name="RootLeft">根布局左内边距。</param>
/// <param name="RootTop">根布局上内边距。</param>
/// <param name="RootRight">根布局右内边距。</param>
/// <param name="RootBottom">根布局下内边距（单层消费 IME 或底栏）。</param>
/// <param name="ContentTop">内容区顶部内边距。</param>
/// <param name="ContentBottom">内容区底部内边距。</param>
/// <param name="PageSafeTopPx">页面（DSH 插件）自行消费的顶部安全区（px）。</param>
/// <param name="PageSafeBottomPx">页面（DSH 插件）自行消费的底部安全区（px）。</param>
public sealed record TwoStateImmersiveInsets(
    int RootLeft,
    int RootTop,
    int RootRight,
    int RootBottom,
    int ContentTop,
    int ContentBottom,
    int PageSafeTopPx,
    int PageSafeBottomPx);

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
    ///     计算宿主底部导航栏与宽屏侧轨的显隐状态：
    ///     当处于对话页签且本机 DSH 官方界面已正常运行并就绪呈现时进入沉浸模式，隐藏原生底栏与侧轨；
    ///     一旦 DSH 停止、启动中或故障恢复，则立即恢复原生导航兜底。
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

    /// <summary>
    ///     评估极简双态壳（启动覆盖层 / 全屏门户）的布局与可见性决策：
    ///     复用 <see cref="ComputeShellInsets" /> 保证系统栏与键盘仅单层避让；
    ///     门户宿主始终保持挂载测量以消除切态白屏，且双态切换不重建宿主 Activity。
    /// </summary>
    /// <param name="portalImmersiveReady">门户是否已就绪且可进入沉浸全屏态。</param>
    /// <param name="barLeft">系统栏/刘海左侧安全区（px）。</param>
    /// <param name="barTop">系统栏/刘海顶部安全区（px）。</param>
    /// <param name="barRight">系统栏/刘海右侧安全区（px）。</param>
    /// <param name="barBottom">系统栏/手势条底部安全区（px）。</param>
    /// <param name="imeBottom">输入法底部高度（px）。</param>
    /// <param name="imeVisible">输入法是否可见。</param>
    /// <param name="hostConsumesIme">宿主是否接管 IME 避让；为 false 时由页面层自行补偿。</param>
    public static TwoStateShellLayout EvaluateTwoStateShell(
        bool portalImmersiveReady,
        int barLeft,
        int barTop,
        int barRight,
        int barBottom,
        int imeBottom,
        bool imeVisible,
        bool hostConsumesIme = true)
    {
        var insets = ComputeShellInsets(barLeft, barTop, barRight, barBottom, imeBottom, imeVisible, hostConsumesIme);
        var activeView = portalImmersiveReady ? TwoStateShellView.FullscreenPortal : TwoStateShellView.LaunchOverlay;
        var overlayVisible = !portalImmersiveReady;
        return new TwoStateShellLayout(activeView, overlayVisible, true, insets, false);
    }

    /// <summary>将物理像素换算为 CSS 像素（px），非正值归零并按 0..128 夹紧；非法 density 沿用 1f 兜底。</summary>
    /// <param name="physicalPx">物理像素值。</param>
    /// <param name="density">屏幕密度（px/dp）；NaN 或非正时按 1f 处理，且下限夹紧为 1f。</param>
    public static int ToCssPx(int physicalPx, float density)
    {
        if (physicalPx <= 0) return 0;
        var safeDensity = float.IsNaN(density) || density <= 0f ? 1f : density;
        var scaled = (int)MathF.Ceiling(physicalPx / MathF.Max(safeDensity, 1f));
        return Math.Clamp(scaled, 0, 128);
    }

    /// <summary>
    ///     计算极简双态壳的沉浸式安全区与单层 IME 消费：
    ///     启动覆盖层允许背景延伸至顶边 y=0 并由 launch_overlay_scroll 消费顶部安全区；
    ///     全屏门户在页面消费顶部安全区时由宿主消费 IME、页面单独消费顶部安全区，避免双扣；
    ///     页面不消费顶部安全区（降级/原生错误覆盖层）时回退为根布局顶部与底部避让。
    /// </summary>
    /// <param name="activeView">当前激活的视图。</param>
    /// <param name="pageConsumesTopInset">页面是否自行消费顶部安全区（DSH 插件单层消费）。</param>
    /// <param name="barLeft">系统栏/刘海左侧安全区（px）。</param>
    /// <param name="barTop">系统栏/刘海顶部安全区（px）。</param>
    /// <param name="barRight">系统栏/刘海右侧安全区（px）。</param>
    /// <param name="barBottom">系统栏/手势条底部安全区（px）。</param>
    /// <param name="imeBottom">输入法底部高度（px）。</param>
    /// <param name="imeVisible">输入法是否可见。</param>
    public static TwoStateImmersiveInsets ComputeTwoStateImmersiveInsets(
        TwoStateShellView activeView,
        bool pageConsumesTopInset,
        int barLeft,
        int barTop,
        int barRight,
        int barBottom,
        int imeBottom,
        bool imeVisible)
    {
        var left = Math.Max(0, barLeft);
        var top = Math.Max(0, barTop);
        var right = Math.Max(0, barRight);
        var bottomBar = Math.Max(0, barBottom);
        var ime = Math.Max(0, imeBottom);

        if (activeView == TwoStateShellView.LaunchOverlay)
        {
            // 背景与滚动延伸至顶边 y=0，顶部安全区交由 launch_overlay_scroll 单层消费；
            // 底部按 IME 显隐在根布局与内容区之间互斥归属，悬浮键盘（ime == 0）保底底栏高度。
            var overlayRootBottom = imeVisible ? Math.Max(bottomBar, ime) : 0;
            var overlayContentBottom = imeVisible ? 0 : bottomBar;
            return new TwoStateImmersiveInsets
                (left, 0, right, overlayRootBottom, top, overlayContentBottom, 0, 0);
        }

        if (pageConsumesTopInset)
        {
            // 全屏门户：WebView 从 y=0 铺满屏幕顶边，顶部安全区交由 DSH 插件单层消费；
            // 宿主根布局单层消费 IME，IME 展开时页面底部安全区归零防止双扣。
            var portalRootBottom = imeVisible ? Math.Max(bottomBar, ime) : 0;
            var pageSafeBottom = imeVisible ? 0 : bottomBar;
            return new TwoStateImmersiveInsets
                (left, 0, right, portalRootBottom, 0, 0, top, pageSafeBottom);
        }

        // 降级/原生错误覆盖层：页面不消费顶部安全区，回退为根布局消费顶部与底部避让。
        var fallbackRootBottom = imeVisible ? Math.Max(bottomBar, ime) : bottomBar;
        return new TwoStateImmersiveInsets
            (left, top, right, fallbackRootBottom, 0, 0, 0, 0);
    }

    /// <summary>
    ///     决定极简双态壳的系统返回键动作，优先级依次为：
    ///     门户可回退历史 → 沉浸全屏双击退出（首次提示、确认窗内二次退回桌面）→ 收起启动日志 → 交还系统返回。
    /// </summary>
    /// <param name="portalCanGoBack">门户 WebView 是否还能执行历史后退。</param>
    /// <param name="portalImmersiveActive">当前是否处于门户沉浸全屏态。</param>
    /// <param name="launchLogsExpanded">启动覆盖层日志面板是否已展开。</param>
    /// <param name="nowElapsedMs">当前单调时钟（毫秒）。</param>
    /// <param name="lastBackHintElapsedMs">上一次返回提示时的单调时钟（毫秒）；0 表示尚未提示。</param>
    /// <param name="windowMs">双击退出的确认时间窗（毫秒），默认 2000ms。</param>
    public static TwoStateBackAction DecideTwoStateBack(
        bool portalCanGoBack,
        bool portalImmersiveActive,
        bool launchLogsExpanded,
        long nowElapsedMs,
        long lastBackHintElapsedMs,
        long windowMs = DoubleBackExitWindowMs)
    {
        if (portalCanGoBack) return TwoStateBackAction.PortalHistoryBack;
        if (portalImmersiveActive)
        {
            return ShouldExitOnSecondBack(nowElapsedMs, lastBackHintElapsedMs, windowMs)
                ? TwoStateBackAction.DoubleBackExitToHome
                : TwoStateBackAction.DoubleBackPrompt;
        }
        if (launchLogsExpanded) return TwoStateBackAction.CollapseLaunchLogs;
        return TwoStateBackAction.SystemBack;
    }

    /// <summary>
    ///     判定当前是否应挂载并进入全屏受限门户：仅当浏览器模式已启用、门户已就绪且用户本轮显式要求进入时返回 true；
    ///     仅后台预热就绪而用户未点击进入，或服务已停止/门户不可用时均停留在原生启动页。
    /// </summary>
    public static bool ShouldAttachFullscreenPortal(bool browserSelected, bool portalReady, bool userRequestedEnter)
        => browserSelected && portalReady && userRequestedEnter;
}
