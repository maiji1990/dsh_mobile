#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using DshMobile.App.Bridge;
using DshMobile.App.Ui;
using DshMobile.Application.Ui;
using DshMobile.Runtime.Updates;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.Card;
using Google.Android.Material.ProgressIndicator;
using FragmentManager = AndroidX.Fragment.App.FragmentManager;

#endregion

namespace DshMobile.App.Chats;

/// <summary>
///     UI Slice 2 / UI-S6：顶栏宿主状态药丸点击后弹出的快速控制底部抽屉（全 XML <c>sheet_host_quick_control.xml</c>），
///     支持一步启停 DSH、直达远程主机、查看运行环境与凭据配置。
///     已统一为 <see cref="BottomSheetDialogFragment" />：标题/详情等标量经 <c>Arguments</c> 传递，
///     动作经宿主 <see cref="IHost" /> 回调派发；配置变更后若宿主不可用则安全关闭。
/// </summary>
public sealed class HostQuickControlBottomSheet : BottomSheetDialogFragment
{
    public const string SheetTag = "dsh.host_quick_control.bottom_sheet";

    private const string ArgTitle = "sheet.host.title";
    private const string ArgDetail = "sheet.host.detail";
    private BridgeHost _bridge = null!;

    private IHost? _host;

    /// <summary>以 tag 去重打开抽屉；已存在实例时直接复用，避免双击弹出双份。</summary>
    public static void Show(FragmentManager manager, string titleText, string detailText)
    {
        ArgumentNullException.ThrowIfNull(manager);
        if (manager.FindFragmentByTag(SheetTag) is not null) return;

        var args = new Bundle();
        args.PutString(ArgTitle, titleText);
        args.PutString(ArgDetail, detailText);
        new HostQuickControlBottomSheet { Arguments = args }.Show(manager, SheetTag);
    }

    public override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetStyle(StyleNoTitle, ResourceConstant.Style.ThemeOverlay_DshMobile_BottomSheetDialog);
    }

    public override View OnCreateView(LayoutInflater inflater, ViewGroup? container, Bundle? savedInstanceState)
    {
        var view = inflater.Inflate(ResourceConstant.Layout.sheet_host_quick_control, container, false)!;
        Edges.Pad(view, false, true);

        _host = ParentFragment as IHost ?? Activity as IHost;
        _bridge = DshMobileApplication.Current.Bridge;
        var ctx = RequireContext();
        var status = _bridge.Status;

        view.FindViewById<TextView>(ResourceConstant.Id.sheet_host_title)!.Text =
            Arguments?.GetString(ArgTitle) ?? ctx.GetString(ResourceConstant.String.home_title_stopped);
        view.FindViewById<TextView>(ResourceConstant.Id.sheet_host_detail)!.Text =
            Arguments?.GetString(ArgDetail) ?? ctx.GetString(ResourceConstant.String.chats_host_stopped);

        var pill = view.FindViewById<TextView>(ResourceConstant.Id.sheet_host_pill)!;
        var remoteLabel = _bridge.Agent.IsRemoteEndpointReady ? _bridge.Agent.RemoteHostLabel : null;
        ApplyHostPillAppearance(ctx, pill, status.Phase, false, remoteLabel);

        // Polish-P3：运行中用极淡品牌绿雾卡片，其余状态用中性纸面卡，不再以整行分割线划分区域。
        var statusCard = view.FindViewById<MaterialCardView>(ResourceConstant.Id.sheet_host_status_card)!;
        var statusCardColor = status.Phase == HomePhase.Ready
                                  ? ctx.GetColor(ResourceConstant.Color.dshm_selected_tint)
                                  : Rows.Color(statusCard, ResourceConstant.Attribute.colorSurfaceContainerLow);
        statusCard.SetCardBackgroundColor(new Color(statusCardColor));

        var progress = view.FindViewById<LinearProgressIndicator>(ResourceConstant.Id.sheet_host_progress)!;
        var busy = status.Phase is HomePhase.Starting or HomePhase.WaitingForDsh or HomePhase.Stopping
                                or HomePhase.Busy;
        progress.Visibility = busy ? ViewStates.Visible : ViewStates.Gone;
        if (busy && _bridge.Progress is { Total: > 0 } p)
        {
            progress.Indeterminate = false;
            progress.SetProgressCompat((int)Math.Clamp(p.Done * 100 / p.Total, 0, 100), true);
        }
        else if (busy)
        {
            progress.Indeterminate = true;
        }

        var primaryBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_host_primary)!;
        var secondaryBtn = view.FindViewById<MaterialButton>(ResourceConstant.Id.sheet_host_secondary)!;

        // Polish-P3：就绪时主操作是「打开会话」，停止降级为次级 Tonal/Text 动作，不再用填充主按钮强调停止。
        var primaryAction = status.Phase == HomePhase.Ready ? HomeAction.OpenChat : status.Primary;
        BindActionButton(primaryBtn, primaryAction, status.Phase, true, () => DispatchHome(primaryAction));

        var secondaryCancelsDownload = busy
                                    && _bridge.CurrentOperation == HomeStatus.UpdateInstallOperation
                                    && _bridge.Progress is { Step: UpdatePhases.Downloading };
        if (secondaryCancelsDownload)
        {
            secondaryBtn.Visibility = ViewStates.Visible;
            secondaryBtn.SetText(ResourceConstant.String.update_cancel);
            secondaryBtn.SetIconResource(ResourceConstant.Drawable.ic_close);
            secondaryBtn.Click += (_, _) => DispatchCancelUpdate();
        }
        else
        {
            var secondaryAction = status.Phase == HomePhase.Ready ? HomeAction.Stop : status.Secondary;
            BindActionButton(secondaryBtn, secondaryAction, status.Phase, false, () => DispatchHome(secondaryAction));
        }

        // Polish-P3：主次动作都不可用时整行收起，避免残留 12dp 空白撑高抽屉。
        var actionsRow = view.FindViewById(ResourceConstant.Id.sheet_host_actions)!;
        actionsRow.Visibility = primaryBtn.Visibility == ViewStates.Visible
                             || secondaryBtn.Visibility == ViewStates.Visible
                                    ? ViewStates.Visible
                                    : ViewStates.Gone;

        var remoteBadge = _bridge.Agent.IsRemoteEndpointReady
                              ? _bridgeLabelOrDefault(ctx, _bridge.Agent.RemoteHostLabel)
                              : null;
        BindNavRow
            (
             view.FindViewById(ResourceConstant.Id.sheet_host_nav_remote)!,
             ResourceConstant.Drawable.ic_lan,
             ctx.GetString(ResourceConstant.String.more_remote),
             ctx.GetString(ResourceConstant.String.host_sheet_nav_remote_sub),
             remoteBadge,
             DispatchOpenRemote
            );

        BindNavRow
            (
             view.FindViewById(ResourceConstant.Id.sheet_host_nav_runtime)!,
             ResourceConstant.Drawable.ic_build,
             ctx.GetString(ResourceConstant.String.more_runtime),
             ctx.GetString(ResourceConstant.String.host_sheet_nav_runtime_sub),
             status.DshVersion,
             DispatchOpenRuntime
            );

        BindNavRow
            (
             view.FindViewById(ResourceConstant.Id.sheet_host_nav_credentials)!,
             ResourceConstant.Drawable.ic_key,
             ctx.GetString(ResourceConstant.String.more_credentials),
             ctx.GetString(ResourceConstant.String.host_sheet_nav_creds_sub),
             null,
             DispatchOpenCredentials
            );

        return view;
    }

    public override void OnStart()
    {
        base.OnStart();
        if (_host is null)
        {
            // 重建后宿主回调可能已失效：安全关闭，绝不把空引用抛给用户。
            DismissAllowingStateLoss();
            return;
        }

        if (Dialog is BottomSheetDialog sheet)
        {
            sheet.Behavior.SkipCollapsed = true;
            sheet.Behavior.State = BottomSheetBehavior.StateExpanded;
        }
    }

    /// <summary>
    ///     统一设置宿主状态药丸的文案与 Material 3 语义色彩（顶栏与底部抽屉共用）。
    ///     UI-S4：就绪健康态只显示绿点 + 简洁名称（本地 DSH / 远程: label），仅启动中、停止中与异常态显示状态词。
    /// </summary>
    public static void ApplyHostPillAppearance
    (
        Context ctx,
        TextView pill,
        HomePhase phase,
        bool appendCaret,
        string? remoteLabel = null
    )
    {
        if (phase == HomePhase.Ready)
        {
            var name = string.IsNullOrWhiteSpace(remoteLabel)
                           ? ctx.GetString(ResourceConstant.String.chats_pill_local_host)
                           : ctx.GetString(ResourceConstant.String.chats_pill_remote_host_fmt, remoteLabel!);
            pill.Text = appendCaret ? $"{name} ▾" : name;
            pill.SetCompoundDrawablesRelativeWithIntrinsicBounds(ResourceConstant.Drawable.bg_live_status_dot, 0, 0, 0);
            pill.CompoundDrawablePadding = Rows.Dp(ctx, 6);
            pill.BackgroundTintList = ColorStateList.ValueOf
                (
                 new Color(Rows.Color(pill, ResourceConstant.Attribute.colorSurfaceContainerHighest))
                );
            pill.SetTextColor(new Color(Rows.Color(pill, ResourceConstant.Attribute.colorOnSurface)));
            return;
        }

        var (labelRes, bgAttr, fgAttr) = phase switch
                                         {
                                             HomePhase.Starting or HomePhase.WaitingForDsh or HomePhase.Busy
                                              or HomePhase.Stopping =>
                                                 (phase == HomePhase.Stopping
                                                      ? ResourceConstant.String.chats_pill_stopping
                                                      : ResourceConstant.String.chats_pill_starting,
                                                  ResourceConstant.Attribute.colorTertiaryContainer,
                                                  ResourceConstant.Attribute.colorOnTertiaryContainer),
                                             HomePhase.Failed => (ResourceConstant.String.chats_pill_failed,
                                                                  ResourceConstant.Attribute.colorErrorContainer,
                                                                  ResourceConstant.Attribute.colorOnErrorContainer),
                                             HomePhase.NotInstalled =>
                                                 (ResourceConstant.String.chats_pill_not_installed,
                                                  ResourceConstant.Attribute.colorSurfaceContainerHighest,
                                                  ResourceConstant.Attribute.colorOnSurfaceVariant),
                                             _ => (ResourceConstant.String.chats_pill_stopped,
                                                   ResourceConstant.Attribute.colorSurfaceContainerHighest,
                                                   ResourceConstant.Attribute.colorOnSurfaceVariant)
                                         };

        var statusLabel = ctx.GetString(labelRes);
        pill.Text = appendCaret ? $"{statusLabel} ▾" : statusLabel;
        pill.SetCompoundDrawablesRelativeWithIntrinsicBounds(0, 0, 0, 0);
        pill.CompoundDrawablePadding = 0;
        pill.BackgroundTintList = ColorStateList.ValueOf
            (
             new Color(Rows.Color(pill, bgAttr))
            );
        pill.SetTextColor(new Color(Rows.Color(pill, fgAttr)));
    }

    private static string _bridgeLabelOrDefault(Context ctx, string? label)
    {
        return string.IsNullOrWhiteSpace(label) ? ctx.GetString(ResourceConstant.String.chats_pill_remote) : label!;
    }

    private static void BindActionButton
    (
        MaterialButton button,
        HomeAction action,
        HomePhase phase,
        bool primary,
        Action onClick
    )
    {
        if (action == HomeAction.None)
        {
            button.Visibility = ViewStates.Gone;
            return;
        }

        button.Visibility = ViewStates.Visible;
        var (textRes, iconRes) = action switch
                                 {
                                     HomeAction.OnlineInstall => phase switch
                                                                 {
                                                                     HomePhase.NotInstalled => (ResourceConstant.String
                                                                                        .home_action_online_setup,
                                                                                     ResourceConstant.Drawable
                                                                                        .ic_download),
                                                                     HomePhase.Failed => (ResourceConstant.String
                                                                                        .home_action_online_retry,
                                                                                     ResourceConstant.Drawable
                                                                                        .ic_download),
                                                                     _ => (ResourceConstant.String
                                                                              .home_action_online_dsh,
                                                                           ResourceConstant.Drawable.ic_download)
                                                                 },
                                     HomeAction.ImportRuntime => (ResourceConstant.String.home_action_import,
                                                                  ResourceConstant.Drawable.ic_upload),
                                     HomeAction.ImportDsh => (ResourceConstant.String.home_action_import_dsh,
                                                              ResourceConstant.Drawable.ic_upload),
                                     HomeAction.Start => (phase == HomePhase.Failed
                                                              ? ResourceConstant.String.home_action_retry
                                                              : ResourceConstant.String.home_action_start,
                                                          ResourceConstant.Drawable.ic_play),
                                     HomeAction.OpenChat => (ResourceConstant.String.home_action_open_chat,
                                                             ResourceConstant.Drawable.ic_chat),
                                     _ => (ResourceConstant.String.home_action_stop, ResourceConstant.Drawable.ic_stop)
                                 };
        button.SetText(textRes);
        button.SetIconResource(iconRes);

        // Polish-P4 就绪态语义修正：「打开对话」用正向 colorPrimary 主按钮；
        // 「停止」退为中性 surfaceContainerHighest 次级按钮，绝不再用健康绿块标示停止。
        if (phase == HomePhase.Ready)
        {
            var isPositive = primary && action == HomeAction.OpenChat;
            var (bgAttr, fgAttr) = isPositive
                                       ? (ResourceConstant.Attribute.colorPrimary,
                                          ResourceConstant.Attribute.colorOnPrimary)
                                       : (ResourceConstant.Attribute.colorSurfaceContainerHighest,
                                          ResourceConstant.Attribute.colorOnSurface);
            var background = ColorStateList.ValueOf
                (
                 new Color(Rows.Color(button, bgAttr))
                );
            var foreground = ColorStateList.ValueOf
                (
                 new Color(Rows.Color(button, fgAttr))
                );
            button.BackgroundTintList = background;
            button.SetTextColor(foreground);
            button.IconTint = foreground;
            button.StrokeWidth = 0;
        }

        button.Click += (_, _) => onClick();
    }

    private static void BindNavRow
    (
        View row,
        int iconRes,
        string titleText,
        string subtitleText,
        string? trailingBadge,
        Action onClick
    )
    {
        row.FindViewById<ImageView>(ResourceConstant.Id.row_icon)!.SetImageResource(iconRes);
        row.FindViewById<TextView>(ResourceConstant.Id.row_title)!.Text = titleText;
        var sub = row.FindViewById<TextView>(ResourceConstant.Id.row_subtitle)!;
        sub.Text = subtitleText;
        sub.Visibility = ViewStates.Visible;
        var badge = row.FindViewById<TextView>(ResourceConstant.Id.row_trailing_badge)!;
        if (!string.IsNullOrWhiteSpace(trailingBadge))
        {
            badge.Text = trailingBadge;
            badge.Visibility = ViewStates.Visible;
        }
        else
        {
            badge.Visibility = ViewStates.Gone;
        }

        row.Click += (_, _) => onClick();
    }

    private void DispatchHome(HomeAction action)
    {
        var host = _host;
        DismissAllowingStateLoss();
        host?.OnHostQuickAction(action);
    }

    private void DispatchCancelUpdate()
    {
        var host = _host;
        DismissAllowingStateLoss();
        host?.OnHostQuickCancelUpdate();
    }

    private void DispatchOpenRemote()
    {
        var host = _host;
        DismissAllowingStateLoss();
        host?.OnHostQuickOpenRemote();
    }

    private void DispatchOpenRuntime()
    {
        var host = _host;
        DismissAllowingStateLoss();
        host?.OnHostQuickOpenRuntime();
    }

    private void DispatchOpenCredentials()
    {
        var host = _host;
        DismissAllowingStateLoss();
        host?.OnHostQuickOpenCredentials();
    }

    /// <summary>宿主（会话页或更多页）回调契约。</summary>
    public interface IHost
    {
        void OnHostQuickAction(HomeAction action);

        void OnHostQuickOpenRemote();

        void OnHostQuickOpenRuntime();

        void OnHostQuickOpenCredentials();

        void OnHostQuickCancelUpdate();
    }
}
