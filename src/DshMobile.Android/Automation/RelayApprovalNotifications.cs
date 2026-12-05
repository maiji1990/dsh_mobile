#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Util;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;

#endregion

namespace DshMobile.App.Automation;

/// <summary>
///     The C# Relay approval surface (PR-07 step 4): a heads-up card that never carries a one-tap approval of its own.
///     Tapping the notification body or 「查看并审批」opens <see cref="RelayApprovalConfirmActivity" />, where the one
///     shared approval card shows the full target, parameters, risk and live countdown; the user's single press there is
///     the final answer. 「拒绝」stays a one-step broadcast. No overlay permission is needed.
///     Notifications blocked → <see cref="CanShow" /> false → the call fails closed; nothing here approves.
/// </summary>
public sealed class RelayApprovalNotifications(Context context) : IApprovalNotificationSurface
{
    private readonly Context _context = context.ApplicationContext ?? context;
    private volatile string _state = ApprovalPostStates.None;

    private NotificationManager? Manager
        => (NotificationManager?)_context.GetSystemService(Context.NotificationService);

    public string LastPostState()
    {
        return _state;
    }

    public bool CanShow()
    {
        return Manager?.AreNotificationsEnabled() == true;
    }

    public void Show(InterlockQueue.Request request, int waitingCount)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Manager is not { } nm)
        {
            _state = ApprovalPostStates.NoManager;
            return;
        }

        if (!nm.AreNotificationsEnabled())
        {
            _state = ApprovalPostStates.Blocked;
            return;
        }

        nm.CreateNotificationChannel
            (
             new NotificationChannel
                 (
                  ApprovalNotificationContent.Channel,
                  _context.GetString(ResourceConstant.String.relay_approval_channel), NotificationImportance.High
                 )
            );
        var capability = request.Prompt.Capability;
        var headline = ApprovalNotificationContent.Text(capability, waitingCount);
        var text = ApprovalNotificationContent.Detail
            (capability, waitingCount, request.Prompt.TargetLabel, request.Prompt.ParamDetail);
        var token = RelayApprovalReceiver.Tokens.Issue(request.Id);
        const PendingIntentFlags flags = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;
        // 通知栏不再挂需要再确认一遍的“允许一次 / 本次会话允许”伪直批按钮：
        // 正文点击与主操作都进入确认页，由用户在唯一审批卡上按一次即为最终答复；拒绝保留一步广播。
        var confirm = ConfirmIntent(request, waitingCount, token);
        var confirmPending = PendingIntent.GetActivity
            (_context, ApprovalNotificationContent.RequestCode(request.Id, InterlockChoice.AllowOnce), confirm, flags);
        var builder = new Notification.Builder(_context, ApprovalNotificationContent.Channel)
                     .SetSmallIcon(Android.Resource.Drawable.IcDialogAlert)
                     .SetContentTitle(capability)
                     .SetContentText(headline)
                     .SetStyle(new Notification.BigTextStyle().BigText(text))
                     .SetCategory(Notification.CategoryCall)
                     .SetOngoing(true)
                     .SetAutoCancel(false)
                     .SetContentIntent(confirmPending)
                     .AddAction
                          (
                           new Notification.Action.Builder
                               (null, _context.GetString(ResourceConstant.String.relay_approval_view_and_approve),
                                confirmPending).Build()
                          )
                     .AddAction
                          (
                           new Notification.Action.Builder
                               (null, Label(InterlockChoice.Deny), DenyAction(request.Id, token, flags)).Build()
                          );
        try
        {
            nm.Notify(ApprovalNotificationContent.Tag, request.Id, builder.Build());
            _state = ApprovalPostStates.PostedUnverified;
        }
        catch (Exception e) when (e is Java.Lang.Exception or InvalidOperationException)
        {
            _state = ApprovalPostStates.PostFailed;
        }
    }

    public void Cancel()
    {
        _state = ApprovalPostStates.Cancelled;
        RelayApprovalReceiver.Tokens.Clear();
        if (Manager is not { } nm) return;
        foreach (var n in nm.GetActiveNotifications() ?? [])
            if (n.Tag == ApprovalNotificationContent.Tag)
                nm.Cancel(ApprovalNotificationContent.Tag, n.Id);
    }

    public void CancelFor(int requestId)
    {
        RelayApprovalReceiver.Tokens.Revoke(requestId);
        Manager?.Cancel(ApprovalNotificationContent.Tag, requestId);
    }

    private string Label(InterlockChoice choice)
    {
        return _context.GetString
            (
             choice switch
             {
                 InterlockChoice.AllowOnce    => ResourceConstant.String.relay_approval_allow_once,
                 InterlockChoice.AllowSession => ResourceConstant.String.relay_approval_allow_session,
                 _                            => ResourceConstant.String.relay_approval_deny
             }
            );
    }

    /// <summary>
    ///     打开展示完整请求的站内确认页；页面上的唯一审批卡给出三项选择，用户按一次即完成放行或拒绝。
    /// </summary>
    private Intent ConfirmIntent(InterlockQueue.Request request, int waitingCount, string token)
    {
        var prompt = request.Prompt;
        return new Intent(_context, typeof(RelayApprovalConfirmActivity))
              .AddFlags(ActivityFlags.NewTask)
              .PutExtra(ApprovalNotificationContent.ExtraRequestId, request.Id)
              .PutExtra(ApprovalNotificationContent.ExtraToken, token)
              .PutExtra(ApprovalNotificationContent.ExtraReceiver, ApprovalNotificationContent.ReceiverCSharp)
              .PutExtra(ApprovalNotificationContent.ExtraTitle, prompt.Capability)
              .PutExtra
                   (
                    ApprovalNotificationContent.ExtraText,
                    ApprovalNotificationContent.Detail
                        (prompt.Capability, waitingCount, prompt.TargetLabel, prompt.ParamDetail)
                   )
              .PutExtra(RelayApprovalConfirmExtras.Capability, prompt.Capability)
              .PutExtra(RelayApprovalConfirmExtras.ArgsIdentity, prompt.ArgsIdentity)
              .PutExtra(RelayApprovalConfirmExtras.VolatileTarget, prompt.VolatileTarget)
              .PutExtra(RelayApprovalConfirmExtras.TargetLabel, prompt.TargetLabel)
              .PutExtra(RelayApprovalConfirmExtras.Risk, (int)prompt.Risk)
              .PutExtra(RelayApprovalConfirmExtras.CallIndex, prompt.CallIndexInSession)
              .PutExtra(RelayApprovalConfirmExtras.ParamDetail, prompt.ParamDetail)
              .PutExtra(RelayApprovalConfirmExtras.AllowsSessionGrant, prompt.AllowsSessionGrant)
              .PutExtra(RelayApprovalConfirmExtras.DeadlineAtMs, prompt.DeadlineAtMs)
              .PutExtra(RelayApprovalConfirmExtras.Group, (int)prompt.Group)
              .PutExtra(RelayApprovalConfirmExtras.WaitingCount, waitingCount);
    }

    /// <summary>Deny is a direct broadcast: one step, no page, and still gated by the card's one-time token.</summary>
    private PendingIntent DenyAction(int requestId, string token, PendingIntentFlags flags)
    {
        var intent = new Intent(_context, typeof(RelayApprovalReceiver))
                    .SetAction(RelayApprovalReceiver.ActionName)
                    .PutExtra(ApprovalNotificationContent.ExtraRequestId, requestId)
                    .PutExtra(ApprovalNotificationContent.ExtraChoice, InterlockChoice.Deny.Wire())
                    .PutExtra(ApprovalNotificationContent.ExtraToken, token);
        return PendingIntent.GetBroadcast
            (_context, ApprovalNotificationContent.RequestCode(requestId, InterlockChoice.Deny), intent, flags)!;
    }
}

/// <summary>
///     Receives the C# card's answers (deny directly, approve via the confirmation page). Not exported, and since guest
///     processes share this app's UID an answer counts only with the card's one-time token (<see cref="Tokens" />). The
///     answer
///     goes to <see cref="Resolve" /> (the C# queue's ResolveCurrent, pinned to the card's request id); with no sink wired
///     the press is dropped and logged — never treated as an approval.
/// </summary>
[BroadcastReceiver(Name = "dshmobile.app.RelayApprovalReceiver", Exported = false)]
public sealed class RelayApprovalReceiver : BroadcastReceiver
{
    public const string ActionName = "dshmobile.app.RELAY_APPROVAL";

    /// <summary>(choice, requestId) → whether a pending request took it. Wired by the C# Relay container.</summary>
    public static Func<InterlockChoice, int, bool>? Resolve { get; set; }

    /// <summary>One-time tokens of the posted C# cards.</summary>
    public static ApprovalTokens Tokens { get; } = new();

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent?.Action != ActionName) return;
        var id = intent.GetIntExtra(ApprovalNotificationContent.ExtraRequestId, -1);
        if (ApprovalNotificationContent.ParseReceived
                (id, intent.GetStringExtra(ApprovalNotificationContent.ExtraChoice)) is not { } choice)
            return;
        if (!Tokens.Consume(id, intent.GetStringExtra(ApprovalNotificationContent.ExtraToken)))
        {
            Log.Warn("DshRelayApproval", $"request {id}: answer without a valid token dropped");
            return;
        }

        var delivered = Resolve?.Invoke(choice, id) ?? false;
        ((NotificationManager?)context.GetSystemService(Context.NotificationService))?.Cancel
            (ApprovalNotificationContent.Tag, id);
        Log.Info("DshRelayApproval", $"request {id} -> {choice.Wire()} (delivered={delivered})");
    }
}
