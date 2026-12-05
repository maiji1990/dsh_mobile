#region

using Android.Runtime;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Bridge;
using DshMobile.App.Ui;
using Google.Android.Material.Color;

#endregion

namespace DshMobile.App;

/// <summary>
///     Owns process-lifetime services. Must stay cheap: no root, no network, no runtime start here (plan 6.3).
/// </summary>
[Application]
public sealed class DshMobileApplication : Android.App.Application, Android.App.Application.IActivityLifecycleCallbacks
{
    private BridgeHost? _bridge;
    private int _startedActivities;

    public DshMobileApplication(IntPtr handle, JniHandleOwnership transfer)
        : base(handle, transfer)
    {
    }

    public static DshMobileApplication Current { get; private set; } = null!;

    public BridgeHost Bridge => _bridge ?? throw new InvalidOperationException("Application not created yet");

    public void OnActivityCreated(Activity activity, Bundle? savedInstanceState)
    {
    }

    public void OnActivityDestroyed(Activity activity)
    {
        // S2：释放原位审批弹窗引用；不结算请求，由 OnForegroundChanged 重路由到悬浮窗 / 通知。
        ForegroundApprovalCoordinator.OnActivityDestroyed(activity);
    }

    public void OnActivityPaused(Activity activity)
    {
        ForegroundApprovalCoordinator.OnActivityPaused(activity);
    }

    public void OnActivityResumed(Activity activity)
    {
        ForegroundApprovalCoordinator.OnActivityResumed(activity);
    }

    public void OnActivitySaveInstanceState(Activity activity, Bundle outState)
    {
    }

    public void OnActivityStarted(Activity activity)
    {
        // 记录可见 Activity 计数，精准驱动后台审批/问答系统通知通道与空闲停机检测（N-06-04 / N-08-02）
        if (Interlocked.Increment(ref _startedActivities) == 1) _bridge?.OnAppBackgroundChanged(false);
    }

    public void OnActivityStopped(Activity activity)
    {
        if (activity.IsChangingConfigurations) return;
        if (Interlocked.Decrement(ref _startedActivities) <= 0)
        {
            Volatile.Write(ref _startedActivities, 0);
            _bridge?.OnAppBackgroundChanged(true);
        }
    }

    public override void OnCreate()
    {
        base.OnCreate();
        Current = this;
        // Polish-P1：先应用用户选择的外观模式（跟随系统 / 浅色 / 深色），再决定是否启用壁纸动态取色。
        UiPrefs.ApplyThemeMode(this);
        // 壁纸动态取色默认关闭，避免医院灰绿等壁纸污染品牌色盘；仅在用户显式开启时应用。
        if (UiPrefs.DynamicColorEnabled(this)) DynamicColors.ApplyToActivitiesIfAvailable(this);
        _bridge = new BridgeHost(this);
        _ = Task.Run(() => _bridge.Governance.InspectStartupExitReason());
        RegisterActivityLifecycleCallbacks(this);
    }
}
