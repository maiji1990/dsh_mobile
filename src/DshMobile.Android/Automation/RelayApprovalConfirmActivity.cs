#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.App;
using DshMobile.App.Automation.Relay;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;

#endregion

namespace DshMobile.App.Automation;

/// <summary>
///     通知审批的站内确认页（UI Slice 4 全 XML 化，布局 <c>activity_relay_approval_confirm.xml</c>）。
///     通知栏不再挂“允许一次 / 本次会话允许”伪直批按钮：点通知正文或「查看并审批」都进入本页，
///     页面用与页内 / 悬浮窗完全相同的 <see cref="ApprovalCardView" /> 展示完整操作对象、参数、风险、组说明与实时倒计时，
///     用户在此按下「允许一次 / 本次会话允许 / 拒绝」中的任意一项即为最终答复，不再出现“点两次允许”。
///     安全属性保持不变：<c>FLAG_SECURE</c> 防截屏、根容器与卡片按钮均 <c>filterTouchesWhenObscured</c> 防叠加点击劫持，
///     答复仍携带通知卡的一次性 token，并在页面关闭 500ms 后投递给白名单接收器。
/// </summary>
[Activity
    (
        Name = ApprovalNotificationContent.ConfirmActivity,
        Label = "@string/relay_approval_confirm_title",
        Theme = "@style/Theme.DshMobile",
        Exported = false,
        ExcludeFromRecents = true,
        NoHistory = true,
        TaskAffinity = "",
        LaunchMode = LaunchMode.SingleTop
    )]
public sealed class RelayApprovalConfirmActivity : AppCompatActivity
{
    private const int AnswerAfterCloseMs = 500;
    private Intent? _answer;
    private bool _answered;
    private ApprovalCardView? _card;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.Secure);
        Show(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        Show(intent);
    }

    private void Show(Intent? intent)
    {
        if (_answered || intent is null) return;
        if (!TryReadPrompt(intent, out var prompt, out var requestId, out var waitingCount))
        {
            Finish();
            return;
        }

        SetContentView(ResourceConstant.Layout.activity_relay_approval_confirm);
        FindViewById(ResourceConstant.Id.relay_confirm_root)!.FilterTouchesWhenObscured = true;
        var slot = FindViewById<FrameLayout>(ResourceConstant.Id.relay_confirm_card_slot)!;
        slot.FilterTouchesWhenObscured = true;

        _card?.Stop();
        var card = new ApprovalCardView
            (this, prompt, waitingCount, choice => Deliver(requestId, intent, choice), Finish);
        card.View.FilterTouchesWhenObscured = true;
        slot.RemoveAllViews();
        slot.AddView
            (
             card.View,
             new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
            );
        _card = card;
        card.Start();
    }

    /// <summary>把通知意图还原成完整 <see cref="ApprovalPrompt" />；缺少关键字段时整页拒绝显示（fail-closed）。</summary>
    private static bool TryReadPrompt
        (Intent intent, out ApprovalPrompt prompt, out int requestId, out int waitingCount)
    {
        prompt = null!;
        waitingCount = 0;
        requestId = intent.GetIntExtra(ApprovalNotificationContent.ExtraRequestId, -1);
        var receiver = intent.GetStringExtra(ApprovalNotificationContent.ExtraReceiver);
        var token = intent.GetStringExtra(ApprovalNotificationContent.ExtraToken);
        var capability = intent.GetStringExtra(RelayApprovalConfirmExtras.Capability);
        if (requestId < 0 || string.IsNullOrEmpty(token)
                           || ApprovalNotificationContent.ConfirmTarget(receiver) is null
                           || string.IsNullOrWhiteSpace(capability))
            return false;

        waitingCount = Math.Max(0, intent.GetIntExtra(RelayApprovalConfirmExtras.WaitingCount, 0));
        prompt = new ApprovalPrompt
            (
             capability,
             intent.GetStringExtra(RelayApprovalConfirmExtras.ArgsIdentity) ?? "",
             intent.GetBooleanExtra(RelayApprovalConfirmExtras.VolatileTarget, false),
             intent.GetStringExtra(RelayApprovalConfirmExtras.TargetLabel),
             (RiskLevel)intent.GetIntExtra(RelayApprovalConfirmExtras.Risk, (int)RiskLevel.Low),
             intent.GetIntExtra(RelayApprovalConfirmExtras.CallIndex, 0),
             intent.GetStringExtra(RelayApprovalConfirmExtras.ParamDetail),
             intent.GetBooleanExtra(RelayApprovalConfirmExtras.AllowsSessionGrant, false),
             intent.GetLongExtra(RelayApprovalConfirmExtras.DeadlineAtMs, 0),
             (RelayCapabilityGroup)intent.GetIntExtra
                 (RelayApprovalConfirmExtras.Group, (int)RelayCapabilityGroup.None)
            );
        return true;
    }

    /// <summary>三项中的任意一项都按最终答复投递；拒绝同样经一次性 token 的接收器，不绕过安全校验。</summary>
    private void Deliver(int requestId, Intent request, InterlockChoice choice)
    {
        if (_answered || _answer is not null) return;
        if (ApprovalNotificationContent.ConfirmTarget
                (request.GetStringExtra(ApprovalNotificationContent.ExtraReceiver)) is not { } target)
            return;

        _answered = true;
        _answer = new Intent(target.Action)
                 .SetClassName(PackageName!, target.ClassName)
                 .PutExtra(ApprovalNotificationContent.ExtraRequestId, requestId)
                 .PutExtra(ApprovalNotificationContent.ExtraChoice, choice.Wire())
                 .PutExtra
                      (
                       ApprovalNotificationContent.ExtraToken,
                       request.GetStringExtra(ApprovalNotificationContent.ExtraToken)
                      );
        _card?.Stop();
        Finish();
        OverrideActivityTransition(OverrideTransition.Close, 0, 0);
    }

    protected override void OnDestroy()
    {
        _card?.Stop();
        _card = null;
        var answer = _answer;
        _answer = null;
        if (answer is not null)
        {
            var app = ApplicationContext!;
            new Handler(Looper.MainLooper!).PostDelayed(() => app.SendBroadcast(answer), AnswerAfterCloseMs);
        }

        base.OnDestroy();
    }
}

/// <summary>
///     通知 → 确认页意图的字段名。确认页需要完整 <see cref="ApprovalPrompt" /> 才能复用唯一审批卡展示全部信息；
///     这些额外字段只影响展示，真正的放行仍以一次性 token + 白名单接收器为准。
/// </summary>
public static class RelayApprovalConfirmExtras
{
    public const string Capability = "prompt.capability";
    public const string ArgsIdentity = "prompt.argsIdentity";
    public const string VolatileTarget = "prompt.volatileTarget";
    public const string TargetLabel = "prompt.targetLabel";
    public const string Risk = "prompt.risk";
    public const string CallIndex = "prompt.callIndex";
    public const string ParamDetail = "prompt.paramDetail";
    public const string AllowsSessionGrant = "prompt.allowsSessionGrant";
    public const string DeadlineAtMs = "prompt.deadlineAtMs";
    public const string Group = "prompt.group";
    public const string WaitingCount = "prompt.waitingCount";
}
