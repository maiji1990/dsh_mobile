#region

using _Microsoft.Android.Resource.Designer;
using Android.App;
using Android.OS;
using Android.Views;
using Android.Widget;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.A11y;
using DshMobile.Runtime.Automation.Relay.Interlock;
using Google.Android.Material.BottomSheet;

#endregion

namespace DshMobile.App.Automation.Relay;

/// <summary>
///     S2：全 App 前台原位安全审批协调器。
///     由 <see cref="DshMobileApplication" /> 的 Activity 生命周期回调驱动，追踪当前 Resumed 的本 App Activity；
///     当 Relay 把审批路由到 Page 而页面自身（手机操控页）不在前台时，用 <see cref="BottomSheetDialog" />
///     承载同一张 <see cref="ApprovalCardView" />，把审批放到用户此刻所在的聊天 / 主页等界面上。
///     安全约束沿用 ADR-0011：弹窗不可取消、窗口 FLAG_SECURE、根视图与卡片均开启
///     <c>FilterTouchesWhenObscured</c>；允许点击先关闭弹窗，必要时退到后台，500ms 后才把应答交回队列。
///     生命周期暂停 / 销毁时只关闭弹窗、不结算请求，交给 <see cref="RelayHost.OnForegroundChanged" />
///     重新路由到悬浮窗或通知，绝不吞掉用户仍可能看到的审批。
/// </summary>
internal static class ForegroundApprovalCoordinator
{
    /// <summary>与 <c>RelayApprovalConfirmActivity</c> / 悬浮卡一致：窗口移除后再投递允许，避免写入撞上本 App 的窗口。</summary>
    private const int AnswerAfterCloseMs = 500;

    private static readonly Lock Gate = new();
    private static readonly Handler Main = new(Looper.MainLooper!);
    private static readonly Action Refresh = RefreshFromRoute;

    private static WeakReference<Activity>? _resumed;
    private static RelayHost? _host;
    private static BottomSheetDialog? _dialog;
    private static ApprovalCardView? _card;
    private static int _requestId;
    private static int _deliveringRequestId;
    private static volatile bool _waitingPostAllowDelay;

    /// <summary>
    ///     当前是否有可直接承载 Page 审批的本 App Activity（供 <see cref="RelayHostPlatform.UiInForeground" /> 仲裁路由）。
    ///     允许后的 500ms 安全等待期内恒为 true：此时窗口刚销毁，必须继续占住 Page 路由，
    ///     避免 <c>OnActivityPaused</c> 触发的重路由在应答投递前闪出悬浮窗 / 通知。
    /// </summary>
    public static bool CanShowInForeground
    {
        get
        {
            lock (Gate)
            {
                if (_waitingPostAllowDelay) return true;
                return ResumedLocked() is not null;
            }
        }
    }

    /// <summary>是否处于点击“允许”后、等待窗口移除并投递应答的 500ms 安全期。</summary>
    public static bool IsWaitingPostAllowDelay => _waitingPostAllowDelay;

    /// <summary>绑定当前 Relay 主机；重复绑定同一实例保持单个事件订阅。</summary>
    public static void Bind(RelayHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        RelayHost? previous;
        lock (Gate)
        {
            previous = _host;
            _host = host;
        }

        if (previous is not null && !ReferenceEquals(previous, host))
            previous.ApprovalRoutingChanged -= OnRoutingChanged;
        host.ApprovalRoutingChanged -= OnRoutingChanged;
        host.ApprovalRoutingChanged += OnRoutingChanged;
        RequestRefresh();
    }

    /// <summary>停止中继时解绑并撤下原位弹窗；不结算任何仍在等待的请求（由 host.Stop 统一结算）。</summary>
    public static void Unbind()
    {
        RelayHost? host;
        lock (Gate)
        {
            host = _host;
            _host = null;
        }

        if (host is not null) host.ApprovalRoutingChanged -= OnRoutingChanged;
        PostDismiss();
    }

    /// <summary>记录新的前台 Activity；手机操控页或页内卡片在场时让出舞台，其余页面按当前路由重绘。</summary>
    public static void OnActivityResumed(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        // 通知二次确认页自身不承载原位卡片：它在前台期间给出“没有可展示页面”的明确信号。
        if (activity is RelayApprovalConfirmActivity)
        {
            lock (Gate)
            {
                _resumed = null;
            }

            PostDismiss();
            TriggerForegroundChanged();
            return;
        }

        if (activity.IsFinishing || activity.IsDestroyed) return;
        lock (Gate)
        {
            _resumed = new WeakReference<Activity>(activity);
        }

        if (IsPageCardStage(activity)) PostDismiss();
        else RequestRefresh();
        TriggerForegroundChanged();
    }

    /// <summary>
    ///     Activity 暂停：若不是正在投递 500ms 应答，安全关闭弹窗并置空引用，不调用 Resolve / Expire；
    ///     随后让主机重路由，把同一个请求交给悬浮窗或通知。
    /// </summary>
    public static void OnActivityPaused(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!ClearResumed(activity)) return;
        if (!IsDelivering) PostDismiss();
        TriggerForegroundChanged();
    }

    /// <summary>Activity 销毁：与暂停相同，只释放本协调器持有的视图引用，不影响队列里的审批。</summary>
    public static void OnActivityDestroyed(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        if (!ClearResumed(activity)) return;
        if (!IsDelivering) PostDismiss();
        TriggerForegroundChanged();
    }

    private static bool IsDelivering => Volatile.Read(ref _deliveringRequestId) != 0;

    private static void OnRoutingChanged(InterlockQueue.Presentation routing)
    {
        _ = routing;
        RequestRefresh();
    }

    private static void RequestRefresh()
    {
        if (Looper.MyLooper() == Looper.MainLooper) RefreshFromRoute();
        else Main.Post(Refresh);
    }

    private static void RefreshFromRoute()
    {
        RelayHost? host;
        Activity? activity;
        InterlockQueue.Presentation? routing;
        lock (Gate)
        {
            host = _host;
            activity = ResumedLocked();
            routing = host?.ApprovalRouting;
        }

        if (host is null || activity is null || IsPageCardStage(activity)
            || routing is not { Via: InterlockChannel.Page, Request: { } request })
        {
            DismissDialog();
            return;
        }

        ShowDialog(activity, host, request, routing.WaitingCount);
    }

    private static void ShowDialog(Activity activity, RelayHost host, InterlockQueue.Request request, int waiting)
    {
        if (_dialog is not null && _requestId == request.Id)
        {
            _card?.SetPendingCount(waiting);
            return;
        }

        DismissDialog();
        var themeContext = new ContextThemeWrapper(activity, ResourceConstant.Style.Theme_DshMobile);
        var dialog = new BottomSheetDialog(activity, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
        // 安全审批不可取消：返回键与点外部都不能在不作决定的情况下消失。
        dialog.SetCancelable(false);
        dialog.SetCanceledOnTouchOutside(false);

        // 全部视图来自 XML（XmlFirstUiGateTests 禁止命令式控件构造），只在此处显式再收紧防遮挡触摸。
        var root = LayoutInflater.From(themeContext)!.Inflate
            (ResourceConstant.Layout.dialog_relay_approval, null, false)!;
        root.FilterTouchesWhenObscured = true;
        var slot = root.FindViewById<FrameLayout>(ResourceConstant.Id.relay_approval_dialog_slot)!;

        var prompt = request.Prompt;
        var id = request.Id;
        // 与 HostWindowRule.Suspends / SurfacePolicy 对齐：写操作只有落在前台可信宿主时才需要让出本 App。
        var needsMoveToBack = A11yRules.WritingCapabilities.Contains(prompt.Capability)
                           && host.Policy.Decide(prompt.Capability).Surface != SurfaceKind.BackendTrusted;
        var card = new ApprovalCardView
            (
             themeContext, prompt, waiting, choice => OnChoice(activity, host, id, choice, needsMoveToBack),
             () => OnDeadline(host, id), needsMoveToBack
            );
        card.View.FilterTouchesWhenObscured = true;
        slot.AddView
            (
             card.View,
             new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            );

        dialog.SetContentView(root);
        dialog.Window?.AddFlags(WindowManagerFlags.Secure);
        // Show() 前固定展开、禁止拖拽与折叠，避免用户把审批卡拖成半屏或误触关闭。
        dialog.Behavior.SkipCollapsed = true;
        dialog.Behavior.State = BottomSheetBehavior.StateExpanded;
        dialog.Behavior.Draggable = false;

        _dialog = dialog;
        _card = card;
        _requestId = id;
        try
        {
            card.Start();
            dialog.Show();
        }
        catch (Exception e) when (e is Java.Lang.Exception or ObjectDisposedException)
        {
            // Activity 恰好销毁 / 窗口令牌失效：撤下引用，请求保持等待并由生命周期回调重路由。
            DismissDialog();
        }
    }

    private static void OnChoice
        (Activity activity, RelayHost host, int requestId, InterlockChoice choice, bool needsMoveToBack)
    {
        if (_requestId != requestId || _dialog is null) return;
        if (choice == InterlockChoice.Deny)
        {
            DismissDialog();
            host.ResolveApproval(InterlockChoice.Deny, requestId);
            return;
        }

        if (choice is not (InterlockChoice.AllowOnce or InterlockChoice.AllowSession)) return;
        // 允许：先关窗口（必要时退后台），500ms 后再投递，确保立即执行的写操作不会撞上本 App 自己的窗口。
        Interlocked.Exchange(ref _deliveringRequestId, requestId);
        _waitingPostAllowDelay = true;
        DismissDialog();
        if (needsMoveToBack) activity.MoveTaskToBack(true);
        Main.PostDelayed
            (
             () =>
             {
                 // 先落定安全期，再结算：此时窗口已经关闭、应答马上投递，下一条排队请求在 ResolveApproval 内部
                 // 重路由时必须看到真实的前后台状态。若仍挂着 _waitingPostAllowDelay，UiInForeground 会假装
                 // 还在前台，把下一个请求判成已退后台的 Page 路由，悬浮窗 / 通知都不会出现。
                 Interlocked.Exchange(ref _deliveringRequestId, 0);
                 _waitingPostAllowDelay = false;
                 try
                 {
                     host.ResolveApproval(choice, requestId);
                 }
                 finally
                 {
                     // 多请求排队时，退后台后的下一个请求要立刻重路由到悬浮窗 / 通知，不能等到下一次生命周期事件。
                     if (host.ApprovalRouting?.Request is not null) TriggerForegroundChanged();
                 }
             }, AnswerAfterCloseMs
            );
    }

    private static void OnDeadline(RelayHost host, int requestId)
    {
        if (_requestId == requestId) DismissDialog();
        host.ExpireApproval(requestId);
    }

    private static void PostDismiss()
    {
        if (Looper.MyLooper() == Looper.MainLooper) DismissDialog();
        else Main.Post(DismissDialog);
    }

    /// <summary>只释放协调器持有的弹窗 / 卡片引用，不调用 Resolve 或 Expire（主线程）。</summary>
    private static void DismissDialog()
    {
        var card = _card;
        var dialog = _dialog;
        _card = null;
        _dialog = null;
        _requestId = 0;
        card?.Stop();
        if (dialog is null) return;
        try
        {
            dialog.Dismiss();
        }
        catch (Exception e) when (e is Java.Lang.Exception or ObjectDisposedException)
        {
            // 窗口已随 Activity 销毁：没有需要再撤的内容。
        }
    }

    private static bool ClearResumed(Activity activity)
    {
        lock (Gate)
        {
            if (_resumed is null || !_resumed.TryGetTarget(out var current) || !ReferenceEquals(current, activity))
                return false;
            _resumed = null;
            return true;
        }
    }

    /// <summary>当前 Resumed 且仍有资格承载审批的本 App Activity；调用方持有 <see cref="Gate" />。</summary>
    private static Activity? ResumedLocked()
    {
        if (_resumed is null || !_resumed.TryGetTarget(out var activity)) return null;
        if (activity is RelayApprovalConfirmActivity || activity.IsFinishing || activity.IsDestroyed) return null;
        return activity;
    }

    /// <summary>手机操控页自己的顶部审批槽在场时，原位弹窗必须让出舞台。</summary>
    private static bool IsPageCardStage(Activity activity)
    {
        return activity is AutomationActivity || CsRelay.PageCardShown;
    }

    private static void TriggerForegroundChanged()
    {
        RelayHost? host;
        lock (Gate)
        {
            host = _host;
        }

        // 与 CsRelay.PageCardShown 一致：重路由会读取可信显示状态（Shizuku binder），绝不能占用主线程。
        if (host is not null) _ = Task.Run(host.OnForegroundChanged);
    }
}
