#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.OS;
using Android.Views;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Interlock;
using DshMobile.Runtime.Automation.Relay.Logging;
using Google.Android.Material.Button;
using System.Diagnostics.CodeAnalysis;

#endregion

namespace DshMobile.App.Automation.Relay;

/// <summary>
///     手机操控唯一审批卡（ADR-0011 / UI Slice 4）：
///     承载页内顶槽与全局悬浮窗两种展示宿主，布局完全由 <c>view_relay_approval_card.xml</c> 声明，
///     严格开启 <c>FilterTouchesWhenObscured</c> 与单次应答锁定，按钮不使用主色暗示默认“允许”。
/// </summary>
[SuppressMessage
    (
        "Design", "CA1001",
        Justification = "Owned by its host view; Stop() ends the countdown and the Java peers go with the view."
    )]
internal sealed class ApprovalCardView
{
    private readonly Context _context;
    private readonly TextView _countdown;
    private readonly TextView _headline;
    private readonly Handler _main = new(Looper.MainLooper!);
    private readonly Action? _onDeadline;
    private readonly ApprovalPrompt _prompt;
    private bool _answered;
    private bool _stopped;
    private int _waiting;

    public ApprovalCardView
    (
        Context context,
        ApprovalPrompt prompt,
        int waitingCount,
        Action<InterlockChoice> onChoose,
        Action? onDeadline = null,
        bool showMoveToBackHint = false
    )
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(prompt);
        ArgumentNullException.ThrowIfNull(onChoose);
        _prompt = prompt;
        _onDeadline = onDeadline;
        _waiting = waitingCount;
        _context = new ContextThemeWrapper(context, ResourceConstant.Style.Theme_DshMobile);

        var card = LayoutInflater.From(_context)!.Inflate
            (ResourceConstant.Layout.view_relay_approval_card, null, false)!;
        card.FilterTouchesWhenObscured = true;

        _headline = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_headline)!;
        PaintHeadline();

        if (!string.IsNullOrWhiteSpace(prompt.TargetLabel))
        {
            card.FindViewById(ResourceConstant.Id.relay_card_target_label)!.Visibility = ViewStates.Visible;
            var targetValue = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_target_value)!;
            targetValue.Visibility = ViewStates.Visible;
            targetValue.Text = prompt.TargetLabel;
        }

        if (!string.IsNullOrWhiteSpace(prompt.ParamDetail))
        {
            card.FindViewById(ResourceConstant.Id.relay_card_detail_label)!.Visibility = ViewStates.Visible;
            var detailValue = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_detail_value)!;
            detailValue.Visibility = ViewStates.Visible;
            detailValue.Text = prompt.ParamDetail;
        }

        card.FindViewById<TextView>(ResourceConstant.Id.relay_card_risk)!.SetText
            (
             prompt.Risk switch
             {
                 RiskLevel.High   => ResourceConstant.String.relay_card_risk_high,
                 RiskLevel.Medium => ResourceConstant.String.relay_card_risk_medium,
                 _                => ResourceConstant.String.relay_card_risk_low
             }
            );
        _countdown = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_countdown)!;
        var groupHint = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_group_hint)!;
        var moveToBackHint = card.FindViewById<TextView>(ResourceConstant.Id.relay_card_move_to_back_hint)!;

        WireChoiceButton
            (
             card.FindViewById<MaterialButton>(ResourceConstant.Id.relay_card_btn_deny)!, InterlockChoice.Deny, onChoose
            );
        var sessionBtn = card.FindViewById<MaterialButton>(ResourceConstant.Id.relay_card_btn_allow_session)!;
        if (prompt.AllowsSessionGrant)
        {
            sessionBtn.Visibility = ViewStates.Visible;
            sessionBtn.SetText
                (
                 prompt.Group switch
                 {
                     RelayCapabilityGroup.UiRead     => ResourceConstant.String.relay_approval_allow_session_ui_read,
                     RelayCapabilityGroup.UiInteract => ResourceConstant.String.relay_approval_allow_session_ui_interact,
                     _                               => ResourceConstant.String.relay_approval_allow_session
                 }
                );
            WireChoiceButton(sessionBtn, InterlockChoice.AllowSession, onChoose);
            // S2：只有可托管的界面观察 / 交互组才展示“本次会话允许”的适用范围，避免扩大暗示。
            if (prompt.Group is RelayCapabilityGroup.UiRead or RelayCapabilityGroup.UiInteract)
            {
                groupHint.Visibility = ViewStates.Visible;
                groupHint.SetText
                    (
                     prompt.Group == RelayCapabilityGroup.UiRead
                         ? ResourceConstant.String.relay_card_group_hint_ui_read
                         : ResourceConstant.String.relay_card_group_hint_ui_interact
                    );
            }
            else
            {
                groupHint.Visibility = ViewStates.Gone;
            }
        }
        else
        {
            sessionBtn.Visibility = ViewStates.Gone;
            groupHint.Visibility = ViewStates.Gone;
        }

        // S2：原位审批弹窗在需要让出宿主屏时提示用户“批准后将自动退至后台”；其他宿主保持隐藏。
        moveToBackHint.Visibility = showMoveToBackHint ? ViewStates.Visible : ViewStates.Gone;

        WireChoiceButton
            (
             card.FindViewById<MaterialButton>(ResourceConstant.Id.relay_card_btn_allow_once)!,
             InterlockChoice.AllowOnce, onChoose
            );

        View = card;
    }

    public View View { get; }

    public void SetPendingCount(int waiting)
    {
        _waiting = waiting;
        PaintHeadline();
    }

    public void Start()
    {
        _stopped = false;
        Tick();
    }

    public void Stop()
    {
        _stopped = true;
        _main.RemoveCallbacksAndMessages(null);
    }

    private void WireChoiceButton(MaterialButton button, InterlockChoice choice, Action<InterlockChoice> onChoose)
    {
        button.FilterTouchesWhenObscured = true;
        button.Click += (_, _) =>
        {
            if (_answered) return;
            _answered = true;
            onChoose(choice);
        };
    }

    private void Tick()
    {
        if (_stopped) return;
        var left = Math.Max(0L, _prompt.DeadlineAtMs - RelayClock.MonotonicNow());
        _countdown.Text = _context.GetString(ResourceConstant.String.relay_card_countdown, (int)((left + 999) / 1000));
        if (left > 0)
        {
            _main.PostDelayed(Tick, Math.Min(1000L, left));
            return;
        }

        _stopped = true;
        _onDeadline?.Invoke();
    }

    private void PaintHeadline()
    {
        _headline.Text = ApprovalNotificationContent.Text(_prompt.Capability, _waiting);
    }
}
