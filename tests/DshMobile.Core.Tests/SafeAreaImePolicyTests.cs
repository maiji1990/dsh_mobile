#region

using DshMobile.Core.Ui;

#endregion

namespace DshMobile.Core.Tests;

/// <summary>
///     宿主安全区与 IME 单层避让策略测试：防止停靠键盘与底栏双扣、悬浮键盘跌入导航栏、收键盘残留空白，
///     并锁定宽度断点与 Web 主模式不启用双栏。所有数值均为屏幕像素或 dp 的纯计算样本。
/// </summary>
public sealed class SafeAreaImePolicyTests
{
    [Fact]
    public void ComputeShellInsets_DockedIme_SingleLayerReserveWithoutDoubleDeduction()
    {
        // 竖屏真机样本：屏幕高 2340，状态栏 90，停靠 IME 909。
        var docked = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 909, imeVisible: true);
        Assert.Equal(0, docked.RootBottom);
        Assert.Equal(909, docked.ContentBottom);
        Assert.Equal(0, docked.PageLayerImeCompensation);
        Assert.Equal(909, docked.TotalBottomReserve);
        Assert.True(docked.HideBottomBar);
        Assert.Equal(90, docked.RootTop);
        Assert.Equal(1341, SafeAreaImePolicy.ComputeRemainingViewportHeight(2340, docked.RootTop, docked.TotalBottomReserve));

        // 横屏样本：可用高 990，底部总避让 717，剩余 273。
        var landscape = SafeAreaImePolicy.ComputeShellInsets(0, 0, 0, 0, 717, imeVisible: true);
        Assert.Equal(717, landscape.ContentBottom);
        Assert.Equal(0, landscape.RootBottom);
        Assert.Equal(0, landscape.PageLayerImeCompensation);
        Assert.Equal(273, SafeAreaImePolicy.ComputeRemainingViewportHeight(990, 0, landscape.TotalBottomReserve));
    }

    [Fact]
    public void ComputeShellInsets_FloatingImeZeroBottom_KeepsBottomBarClearanceInContent()
    {
        // 悬浮键盘：imeVisible 为 true 但 imeBottom == 0，内容区必须仍保留底栏高度，不能跌到三键导航/手势栏下方。
        var floating = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 0, imeVisible: true);
        Assert.Equal(0, floating.RootBottom);
        Assert.Equal(132, floating.ContentBottom);
        Assert.Equal(0, floating.PageLayerImeCompensation);
        Assert.Equal(132, floating.TotalBottomReserve);
        Assert.True(floating.HideBottomBar);
    }

    [Fact]
    public void ComputeShellInsets_ImeDismissed_ResetsContentBottomToZero()
    {
        var closed = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 0, imeVisible: false);
        Assert.Equal(132, closed.RootBottom);
        Assert.Equal(0, closed.ContentBottom);
        Assert.Equal(0, closed.PageLayerImeCompensation);
        Assert.Equal(132, closed.TotalBottomReserve);
        Assert.False(closed.HideBottomBar);

        // 即使系统仍上报残留 IME 高度，收起后内容区底部留白也必须归零。
        var stale = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 909, imeVisible: false);
        Assert.Equal(132, stale.RootBottom);
        Assert.Equal(0, stale.ContentBottom);
        Assert.Equal(132, stale.TotalBottomReserve);
    }

    [Fact]
    public void ComputeShellInsets_PageConsumesIme_LeavesCompensationToPageLayerOnly()
    {
        var pageOwned = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 909, imeVisible: true, hostConsumesIme: false);
        Assert.Equal(132, pageOwned.RootBottom);
        Assert.Equal(0, pageOwned.ContentBottom);
        Assert.Equal(909, pageOwned.PageLayerImeCompensation);
        Assert.Equal(132, pageOwned.TotalBottomReserve);
        Assert.False(pageOwned.HideBottomBar);

        var pageIdle = SafeAreaImePolicy.ComputeShellInsets(0, 90, 0, 132, 909, imeVisible: false, hostConsumesIme: false);
        Assert.Equal(0, pageIdle.PageLayerImeCompensation);
    }

    [Fact]
    public void ComputeShellInsets_NegativeInputs_AreClampedToZero()
    {
        var clamped = SafeAreaImePolicy.ComputeShellInsets(-10, -20, -30, -40, -50, imeVisible: true);
        Assert.Equal(0, clamped.RootLeft);
        Assert.Equal(0, clamped.RootTop);
        Assert.Equal(0, clamped.RootRight);
        Assert.Equal(0, clamped.RootBottom);
        Assert.Equal(0, clamped.ContentBottom);
        Assert.Equal(0, clamped.TotalBottomReserve);
        Assert.Equal(0, SafeAreaImePolicy.ComputeRemainingViewportHeight(-100, -10, -20));
    }

    [Fact]
    public void ClassifyWidth_AllBreakpointSamples_ReturnExpectedClasses()
    {
        (int Width, HostShellWidthClass Expected)[] samples =
        [
            (320, HostShellWidthClass.Compact),
            (360, HostShellWidthClass.Compact),
            (393, HostShellWidthClass.Compact),
            (412, HostShellWidthClass.Compact),
            (480, HostShellWidthClass.Compact),
            (599, HostShellWidthClass.Compact),
            (600, HostShellWidthClass.MediumRail),
            (767, HostShellWidthClass.MediumRail),
            (768, HostShellWidthClass.Expanded),
            (840, HostShellWidthClass.Expanded),
            (1024, HostShellWidthClass.Expanded)
        ];

        foreach (var (width, expected) in samples)
            Assert.Equal(expected, SafeAreaImePolicy.ClassifyWidth(width));
    }

    [Fact]
    public void EvaluateWidthTransition_CrossingBreakpoints_NeverRecreatesHostAndWebPrimaryNeverDualPane()
    {
        // 跨越 599↔600 与 767↔768 均不触发 Activity 重建。
        (int Previous, int Next, bool WebPrimary)[] transitions =
        [
            (599, 600, false),
            (600, 599, false),
            (767, 768, false),
            (768, 767, false),
            (599, 600, true),
            (767, 768, true),
            (1024, 360, true)
        ];

        foreach (var (previous, next, webPrimary) in transitions)
        {
            var transition = SafeAreaImePolicy.EvaluateWidthTransition(previous, next, webPrimary);
            Assert.False(transition.RequiresHostRecreation);
            if (webPrimary)
                Assert.False(transition.EnablesNativeDualPane);
        }

        var compact = SafeAreaImePolicy.EvaluateWidthTransition(1024, 360, webPrimary: false);
        Assert.Equal(HostShellWidthClass.Compact, compact.WidthClass);
        Assert.False(compact.IsWideRail);
        Assert.False(compact.EnablesNativeDualPane);
        Assert.True(compact.AllowsWebResponsiveCss);

        var rail = SafeAreaImePolicy.EvaluateWidthTransition(360, 600, webPrimary: false);
        Assert.Equal(HostShellWidthClass.MediumRail, rail.WidthClass);
        Assert.True(rail.IsWideRail);
        Assert.True(rail.EnablesNativeDualPane);
        Assert.True(rail.AllowsWebResponsiveCss);

        var expanded = SafeAreaImePolicy.EvaluateWidthTransition(600, 768, webPrimary: false);
        Assert.Equal(HostShellWidthClass.Expanded, expanded.WidthClass);
        Assert.True(expanded.IsWideRail);
        Assert.True(expanded.EnablesNativeDualPane);
        Assert.False(expanded.AllowsWebResponsiveCss);

        // Web 主模式：任何宽度都不启用原生双栏。
        foreach (var width in new[] { 320, 360, 393, 412, 480, 599, 600, 767, 768, 840, 1024 })
        {
            var webTransition = SafeAreaImePolicy.EvaluateWidthTransition(360, width, webPrimary: true);
            Assert.False(webTransition.EnablesNativeDualPane);
            Assert.False(webTransition.RequiresHostRecreation);
        }
    }

    [Fact]
    public void IsShortViewport_UsesInclusiveHeightThreshold()
    {
        Assert.True(SafeAreaImePolicy.IsShortViewport(SafeAreaImePolicy.ShortViewportHeightThresholdDp));
        Assert.True(SafeAreaImePolicy.IsShortViewport(120));
        Assert.False(SafeAreaImePolicy.IsShortViewport(181));
    }

    [Fact]
    public void ComputeNavigationChromeVisibility_HidesBarsInImmersiveWebAndRestoresOnFallback()
    {
        // 非沉浸状态（原生模式 / DSH 启动中 / 停机 / 崩溃恢复 / 切到原生文件页）：
        // 窄屏收键盘显示底栏、弹键盘收起底栏；宽屏显示侧轨。
        var compactNormal = SafeAreaImePolicy.ComputeNavigationChromeVisibility(isWideLayout: false, imeVisible: false, immersiveWebActive: false);
        Assert.True(compactNormal.ShowBottomBar);
        Assert.False(compactNormal.ShowSideRail);

        var compactIme = SafeAreaImePolicy.ComputeNavigationChromeVisibility(isWideLayout: false, imeVisible: true, immersiveWebActive: false);
        Assert.False(compactIme.ShowBottomBar);
        Assert.False(compactIme.ShowSideRail);

        var wideNormal = SafeAreaImePolicy.ComputeNavigationChromeVisibility(isWideLayout: true, imeVisible: false, immersiveWebActive: false);
        Assert.False(wideNormal.ShowBottomBar);
        Assert.True(wideNormal.ShowSideRail);

        // 沉浸式状态（DSH 正常运行且官方界面就绪）：窄屏与宽屏均自动隐藏原生三栏/侧轨。
        var compactImmersive = SafeAreaImePolicy.ComputeNavigationChromeVisibility(isWideLayout: false, imeVisible: false, immersiveWebActive: true);
        Assert.False(compactImmersive.ShowBottomBar);
        Assert.False(compactImmersive.ShowSideRail);

        var wideImmersive = SafeAreaImePolicy.ComputeNavigationChromeVisibility(isWideLayout: true, imeVisible: false, immersiveWebActive: true);
        Assert.False(wideImmersive.ShowBottomBar);
        Assert.False(wideImmersive.ShowSideRail);
    }

    [Fact]
    public void ShouldExitOnSecondBack_EnforcesWindowAndMonotonicClock()
    {
        // 首次按下或未记录时间戳：不退出，提示再按一次。
        Assert.False(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 5000, lastBackHintElapsedMs: 0));
        // 2 秒确认窗内（含 0ms 与 2000ms 边界）：允许退回桌面。
        Assert.True(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 5000, lastBackHintElapsedMs: 5000));
        Assert.True(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 6500, lastBackHintElapsedMs: 5000));
        Assert.True(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 7000, lastBackHintElapsedMs: 5000));
        // 超过 2 秒确认窗：不退出，重新计时。
        Assert.False(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 7001, lastBackHintElapsedMs: 5000));
        // 时钟回拨或非法窗口：安全拒绝。
        Assert.False(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 4999, lastBackHintElapsedMs: 5000));
        Assert.False(SafeAreaImePolicy.ShouldExitOnSecondBack(nowElapsedMs: 5100, lastBackHintElapsedMs: 5000, windowMs: 0));
    }

    [Fact]
    public void EvaluateTwoStateShell_SwitchesOverlayAndPreservesSingleLayerIme()
    {
        // 启动覆盖层态（门户未就绪）：显示覆盖层，门户仍保持挂载，不重建宿主。
        var overlayPortrait = SafeAreaImePolicy.EvaluateTwoStateShell(
            portalImmersiveReady: false,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: true);
        Assert.Equal(TwoStateShellView.LaunchOverlay, overlayPortrait.ActiveView);
        Assert.True(overlayPortrait.OverlayVisible);
        Assert.True(overlayPortrait.PortalVisible);
        Assert.False(overlayPortrait.RequiresHostRecreation);
        Assert.Equal(0, overlayPortrait.Insets.PageLayerImeCompensation);
        Assert.Equal(909, overlayPortrait.Insets.ContentBottom);
        Assert.Equal(0, overlayPortrait.Insets.RootBottom);

        // 全屏门户态（门户就绪）：隐藏覆盖层，门户可见，横屏 IME 同样保持单层避让。
        var portalLandscape = SafeAreaImePolicy.EvaluateTwoStateShell(
            portalImmersiveReady: true,
            barLeft: 0, barTop: 0, barRight: 0, barBottom: 0,
            imeBottom: 717, imeVisible: true);
        Assert.Equal(TwoStateShellView.FullscreenPortal, portalLandscape.ActiveView);
        Assert.False(portalLandscape.OverlayVisible);
        Assert.True(portalLandscape.PortalVisible);
        Assert.False(portalLandscape.RequiresHostRecreation);
        Assert.Equal(0, portalLandscape.Insets.PageLayerImeCompensation);
        Assert.Equal(717, portalLandscape.Insets.ContentBottom);
        Assert.Equal(0, portalLandscape.Insets.RootBottom);

        // 收起键盘后内容区底部留白归零，底栏回到根布局，且不重建宿主。
        var portalIdle = SafeAreaImePolicy.EvaluateTwoStateShell(
            portalImmersiveReady: true,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: false);
        Assert.Equal(TwoStateShellView.FullscreenPortal, portalIdle.ActiveView);
        Assert.True(portalIdle.PortalVisible);
        Assert.False(portalIdle.RequiresHostRecreation);
        Assert.Equal(0, portalIdle.Insets.ContentBottom);
        Assert.Equal(132, portalIdle.Insets.RootBottom);
        Assert.Equal(0, portalIdle.Insets.PageLayerImeCompensation);
    }

    [Fact]
    public void DecideTwoStateBack_PrioritizesPortalHistoryThenDoubleBackThenLogs()
    {
        // 1) 门户可回退历史永远优先，即便处于 2 秒双击确认窗内也不误退出。
        Assert.Equal(
            TwoStateBackAction.PortalHistoryBack,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: true,
                portalImmersiveActive: true,
                launchLogsExpanded: true,
                nowElapsedMs: 6100,
                lastBackHintElapsedMs: 5000));

        // 2) 沉浸全屏首按提示；2000ms 内（含边界）二次返回退回桌面；超时或时钟回拨重新提示。
        Assert.Equal(
            TwoStateBackAction.DoubleBackPrompt,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: true,
                launchLogsExpanded: false,
                nowElapsedMs: 5000,
                lastBackHintElapsedMs: 0));
        Assert.Equal(
            TwoStateBackAction.DoubleBackExitToHome,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: true,
                launchLogsExpanded: false,
                nowElapsedMs: 7000,
                lastBackHintElapsedMs: 5000));
        Assert.Equal(
            TwoStateBackAction.DoubleBackPrompt,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: true,
                launchLogsExpanded: false,
                nowElapsedMs: 7001,
                lastBackHintElapsedMs: 5000));
        Assert.Equal(
            TwoStateBackAction.DoubleBackPrompt,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: true,
                launchLogsExpanded: false,
                nowElapsedMs: 4999,
                lastBackHintElapsedMs: 5000));

        // 3) 启动覆盖层展开日志时先收起日志，收起后才交还系统返回。
        Assert.Equal(
            TwoStateBackAction.CollapseLaunchLogs,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: false,
                launchLogsExpanded: true,
                nowElapsedMs: 5000,
                lastBackHintElapsedMs: 0));
        Assert.Equal(
            TwoStateBackAction.SystemBack,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: false,
                launchLogsExpanded: false,
                nowElapsedMs: 5000,
                lastBackHintElapsedMs: 0));
    }

    [Fact]
    public void DecideTwoStateBack_LaunchLogsCollapsed_ReturnsSystemBackAndPlatformConsumesImeFallsBackToPageLayer()
    {
        // 非沉浸态下双击窗口不生效，收起日志后直接交还系统返回。
        Assert.Equal(
            TwoStateBackAction.SystemBack,
            SafeAreaImePolicy.DecideTwoStateBack(
                portalCanGoBack: false,
                portalImmersiveActive: false,
                launchLogsExpanded: false,
                nowElapsedMs: 5500,
                lastBackHintElapsedMs: 5000));

        // 页面层接管 IME 时，双态壳同样沿用单层归责，不叠加内容底部避让。
        var pageOwned = SafeAreaImePolicy.EvaluateTwoStateShell(
            portalImmersiveReady: true,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: true, hostConsumesIme: false);
        Assert.Equal(0, pageOwned.Insets.ContentBottom);
        Assert.Equal(132, pageOwned.Insets.RootBottom);
        Assert.Equal(909, pageOwned.Insets.PageLayerImeCompensation);
        Assert.False(pageOwned.RequiresHostRecreation);
    }

    [Fact]
    public void ComputeTwoStateImmersiveInsets_LaunchOverlay_MutuallyExclusiveTopAndBottomWithSingleLayerIme()
    {
        // IME 展开：背景延伸至 y=0（RootTop=0），顶部交给 launch_overlay_scroll（ContentTop=top），
        // 底部由根布局单层消费 max(底栏, IME)，内容区底部归零，页面安全区全部为 0。
        var docked = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.LaunchOverlay,
            pageConsumesTopInset: false,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: true);
        Assert.Equal(0, docked.RootLeft);
        Assert.Equal(0, docked.RootTop);
        Assert.Equal(0, docked.RootRight);
        Assert.Equal(909, docked.RootBottom);
        Assert.Equal(90, docked.ContentTop);
        Assert.Equal(0, docked.ContentBottom);
        Assert.Equal(0, docked.PageSafeTopPx);
        Assert.Equal(0, docked.PageSafeBottomPx);

        // 悬浮键盘（imeBottom == 0）：根布局底部仍保底底栏高度，避免跌入导航栏/手势条。
        var floating = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.LaunchOverlay,
            pageConsumesTopInset: false,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 0, imeVisible: true);
        Assert.Equal(0, floating.RootTop);
        Assert.Equal(132, floating.RootBottom);
        Assert.Equal(90, floating.ContentTop);
        Assert.Equal(0, floating.ContentBottom);

        // 键盘收起：根布局底部归零，底栏高度移入内容区底部，避免残留空白与双扣。
        var idle = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.LaunchOverlay,
            pageConsumesTopInset: false,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: false);
        Assert.Equal(0, idle.RootTop);
        Assert.Equal(0, idle.RootBottom);
        Assert.Equal(90, idle.ContentTop);
        Assert.Equal(132, idle.ContentBottom);
        Assert.Equal(0, idle.PageSafeTopPx);
        Assert.Equal(0, idle.PageSafeBottomPx);
    }

    [Fact]
    public void ComputeTwoStateImmersiveInsets_FullscreenPortal_PageConsumesTopInset_KeepsRootTopZeroAndPageOwnsTop()
    {
        // 门户沉浸态：WebView 从 y=0 铺满屏幕顶边，顶部安全区交由 DSH 插件单层消费；
        // IME 展开时宿主单层消费 max(底栏, IME)，页面底部安全区归零防止双扣。
        var imeOpen = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.FullscreenPortal,
            pageConsumesTopInset: true,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: true);
        Assert.Equal(0, imeOpen.RootTop);
        Assert.Equal(909, imeOpen.RootBottom);
        Assert.Equal(0, imeOpen.ContentTop);
        Assert.Equal(0, imeOpen.ContentBottom);
        Assert.Equal(90, imeOpen.PageSafeTopPx);
        Assert.Equal(0, imeOpen.PageSafeBottomPx);

        // 悬浮键盘：宿主根布局保底底栏高度，页面底部安全区仍归零。
        var floating = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.FullscreenPortal,
            pageConsumesTopInset: true,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 0, imeVisible: true);
        Assert.Equal(0, floating.RootTop);
        Assert.Equal(132, floating.RootBottom);
        Assert.Equal(90, floating.PageSafeTopPx);
        Assert.Equal(0, floating.PageSafeBottomPx);

        // 键盘收起：根布局底部归零，底部安全区归还页面层。
        var idle = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.FullscreenPortal,
            pageConsumesTopInset: true,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: false);
        Assert.Equal(0, idle.RootTop);
        Assert.Equal(0, idle.RootBottom);
        Assert.Equal(0, idle.ContentTop);
        Assert.Equal(0, idle.ContentBottom);
        Assert.Equal(90, idle.PageSafeTopPx);
        Assert.Equal(132, idle.PageSafeBottomPx);
    }

    [Fact]
    public void ComputeTwoStateImmersiveInsets_FullscreenPortal_PageDoesNotConsumeTopInset_FallsBackToHostInsets()
    {
        // 降级/原生错误覆盖层：页面不消费顶部安全区，回退为根布局消费顶部与底部避让。
        var imeOpen = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.FullscreenPortal,
            pageConsumesTopInset: false,
            barLeft: 0, barTop: 90, barRight: 0, barBottom: 132,
            imeBottom: 909, imeVisible: true);
        Assert.Equal(90, imeOpen.RootTop);
        Assert.Equal(909, imeOpen.RootBottom);
        Assert.Equal(0, imeOpen.ContentTop);
        Assert.Equal(0, imeOpen.ContentBottom);
        Assert.Equal(0, imeOpen.PageSafeTopPx);
        Assert.Equal(0, imeOpen.PageSafeBottomPx);

        // 键盘收起时根布局保留底栏高度；负入参一律夹紧至 0。
        var idle = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.FullscreenPortal,
            pageConsumesTopInset: false,
            barLeft: -10, barTop: 90, barRight: -30, barBottom: 132,
            imeBottom: 909, imeVisible: false);
        Assert.Equal(0, idle.RootLeft);
        Assert.Equal(90, idle.RootTop);
        Assert.Equal(0, idle.RootRight);
        Assert.Equal(132, idle.RootBottom);
        Assert.Equal(0, idle.ContentTop);
        Assert.Equal(0, idle.ContentBottom);
        Assert.Equal(0, idle.PageSafeTopPx);
        Assert.Equal(0, idle.PageSafeBottomPx);

        var clamped = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets(
            TwoStateShellView.LaunchOverlay,
            pageConsumesTopInset: true,
            barLeft: -5, barTop: -10, barRight: -15, barBottom: -20,
            imeBottom: -25, imeVisible: true);
        Assert.Equal(0, clamped.RootLeft);
        Assert.Equal(0, clamped.RootTop);
        Assert.Equal(0, clamped.RootRight);
        Assert.Equal(0, clamped.RootBottom);
        Assert.Equal(0, clamped.ContentTop);
        Assert.Equal(0, clamped.ContentBottom);
        Assert.Equal(0, clamped.PageSafeTopPx);
        Assert.Equal(0, clamped.PageSafeBottomPx);
    }

    [Fact]
    public void ToCssPx_ConvertsByDensity_AndClampsZeroNegativeNaNAndUpperBound()
    {
        // 常规换算：向上取整（物理像素 90 / density 3 = 30；1 / 2 = 0.5 → 1）。
        Assert.Equal(30, SafeAreaImePolicy.ToCssPx(90, 3f));
        Assert.Equal(1, SafeAreaImePolicy.ToCssPx(1, 2f));
        Assert.Equal(34, SafeAreaImePolicy.ToCssPx(100, 3f));
        Assert.Equal(50, SafeAreaImePolicy.ToCssPx(100, 2f));

        // 零值与负值：直接归零。
        Assert.Equal(0, SafeAreaImePolicy.ToCssPx(0, 3f));
        Assert.Equal(0, SafeAreaImePolicy.ToCssPx(-90, 3f));

        // 非法 density：NaN / 0 / 负值均按 1f 兜底。
        Assert.Equal(90, SafeAreaImePolicy.ToCssPx(90, float.NaN));
        Assert.Equal(90, SafeAreaImePolicy.ToCssPx(90, 0f));
        Assert.Equal(90, SafeAreaImePolicy.ToCssPx(90, -3f));

        // density < 1 时按 MathF.Max(density, 1f) 夹紧，不会放大像素值。
        Assert.Equal(90, SafeAreaImePolicy.ToCssPx(90, 0.5f));

        // 128 上限边界：不超过 128 原样返回，超过一律夹紧为 128。
        Assert.Equal(128, SafeAreaImePolicy.ToCssPx(128, 1f));
        Assert.Equal(128, SafeAreaImePolicy.ToCssPx(129, 1f));
        Assert.Equal(128, SafeAreaImePolicy.ToCssPx(20000, 1f));
    }

    [Fact]
    public void ShouldAttachFullscreenPortal_RequiresExplicitUserEnterReadyPortalAndBrowserMode()
    {
        // 后台预热已就绪但用户本轮未点击进入：停留在原生启动页，不自动挂载全屏门户。
        Assert.False
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: true, portalReady: true, userRequestedEnter: false));

        // 浏览器模式、门户已就绪且用户本轮显式点击进入：允许挂载并进入全屏受限门户。
        Assert.True
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: true, portalReady: true, userRequestedEnter: true));

        // 服务已停止或门户不可用：即便用户点击进入也停留在原生启动页。
        Assert.False
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: true, portalReady: false, userRequestedEnter: true));
        Assert.False
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: true, portalReady: false, userRequestedEnter: false));

        // 原生模式（未启用浏览器模式）：无论门户是否就绪、用户是否点击均不进入全屏门户。
        Assert.False
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: false, portalReady: true, userRequestedEnter: true));
        Assert.False
            (SafeAreaImePolicy.ShouldAttachFullscreenPortal(browserSelected: false, portalReady: true, userRequestedEnter: false));
    }
}
