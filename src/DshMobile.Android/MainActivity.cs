#region

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using _Microsoft.Android.Resource.Designer;
using Android;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using AndroidUri = Android.Net.Uri;
using Android.Util;
using Android.Views;
using Android.Widget;
using AndroidX.Activity;
using AndroidX.AppCompat.App;
using AndroidX.Core.View;
using DshMobile.App.Bridge;
using DshMobile.App.Files;
using DshMobile.App.LocalNetwork;
using DshMobile.App.Network;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Application.Ui;
using DshMobile.Core.Files;
using DshMobile.Core.Ui;
using DshMobile.Runtime.Hosting;
using Google.Android.Material.Dialog;

#endregion

namespace DshMobile.App;

/// <summary>
///     应用主界面：无底栏双态极简宿主，在极简启动下载覆盖层与受限门户宿主之间切换。
///     覆盖层的具体渲染逻辑由下一轮新增的分部文件承接，本轮仅保留分部钩子与宿主生命周期。
/// </summary>
[Activity
    (
        Label = "@string/app_name",
        MainLauncher = true,
        Exported = true,
        LaunchMode = LaunchMode.SingleTop,
        // 宽度变化时仅重新应用系统栏内边距，不重建当前页面。
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout
                             | ConfigChanges.SmallestScreenSize | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden,
        WindowSoftInputMode = SoftInput.AdjustResize
    )]
public sealed partial class MainActivity : AppCompatActivity
{
    private const int RequestWorkspaceImport = 81;
    private const int RequestWorkspaceExport = 82;

    private static WeakReference<MainActivity>? _foregroundActivity;

    private View _root = null!;
    private View _shellContent = null!;
    private FrameLayout _portalHost = null!;
    private View _launchOverlay = null!;

    private bool _immersiveWebReady;
    private bool _networkColdStart = true;
    private bool _ownerActive;
    private bool _portalStatusWaiting;
    private bool _stoppingInProgress;
    private readonly PortalEntryRequest _portalEntry = new(TimeProvider.System);
    private int _renderPosted;
    private long _lastBackExitHintElapsedMs;
    private string? _pendingWorkspaceExportRelativePath;

    /// <summary>最近一个处于前台且仍可交互的主界面实例，供宿主桥接定位当前页面。</summary>
    internal static MainActivity? ForegroundActivity =>
        _foregroundActivity is { } reference && reference.TryGetTarget(out var activity) &&
        !activity.IsFinishing && !activity.IsDestroyed
            ? activity
            : null;

    /// <summary>当前是否处于受限门户沉浸就绪态，用于返回手势与覆盖层显隐判断。</summary>
    private bool IsImmersiveWebChromeActive => _bridge.BrowserSelected && _immersiveWebReady;

    /// <summary>顶部安全区（CSS px），供门户桥接向页面同步。</summary>
    internal int SafeAreaTopCssPx { get; private set; }

    /// <summary>底部安全区（CSS px），供门户桥接向页面同步。</summary>
    internal int SafeAreaBottomCssPx { get; private set; }

    /// <summary>同步受限门户是否已具备沉浸式就绪态，并刷新覆盖层显隐。</summary>
    internal void SetImmersiveWebReady(bool ready)
    {
        _immersiveWebReady = ready;
        if (_launchOverlay is not null)
            _launchOverlay.Visibility = ready ? ViewStates.Gone : ViewStates.Visible;
        RenderLaunchOverlay();
        if (_root is not null) ViewCompat.RequestApplyInsets(_root);
    }

    /// <summary>
    ///     由宿主桥接触发切换用户本轮显式进入门户的意愿：线程安全地切到界面线程更新，
    ///     取消进入时立即同步门户挂载，避免后台预热就绪后未经用户点击就打开受限门户。
    /// </summary>
    internal void SetUserRequestedEnterPortalFromBridge(bool requested)
    {
        if (IsFinishing || IsDestroyed) return;
        if (Android.OS.Looper.MyLooper() == Android.OS.Looper.MainLooper)
        {
            ApplyUserRequestedEnterPortal(requested);
            return;
        }

        RunOnUiThread
            (() =>
             {
                 if (IsFinishing || IsDestroyed) return;
                 ApplyUserRequestedEnterPortal(requested);
             }
            );
    }

    private void ApplyUserRequestedEnterPortal(bool requested)
    {
        _portalEntry.Set(requested);
        if (!requested) SyncPortalAttachment();
    }

    /// <summary>当前是否同时满足浏览器模式、门户就绪与用户显式进入三项条件。</summary>
    private bool ShouldAttachPortal()
        => SafeAreaImePolicy.ShouldAttachFullscreenPortal
            (_bridge.BrowserSelected, _bridge.CanOpenLocalWebUiPortal, _portalEntry.Requested);

    /// <summary>
    ///     按两态策略同步受限门户的挂载状态：满足进入条件时确保对话可见；
    ///     否则释放旧门户并退回启动覆盖层，防止服务停止或未点击进入时残留门户实例。
    /// </summary>
    private void SyncPortalAttachment()
    {
        var phase = _bridge.Status.Phase;
        // An authenticated page can outlive a failed HTTP probe. Check its own host,
        // proxy and generation before evaluating eligibility for a *new* launch.
        if (_portalEntry.Requested && _bridge.BrowserSelected && phase == HomePhase.Ready &&
            RetainSurface()) return;

        var host = _bridge.Runtime.Host;
        _portalEntry.Reconcile(
            _bridge.BrowserSelected,
            _bridge.CanOpenLocalWebUiPortal,
            _bridge.IsBusy || phase is HomePhase.Starting or HomePhase.WaitingForDsh,
            phase == HomePhase.Ready && host is { WebPrimary: true, State: DshHostState.Ready },
            host?.Web ?? default);

        if (ShouldAttachPortal())
        {
            EnsureChatVisible();
            return;
        }

        if (_surface != null)
            ReleaseChat("stopped");
        else if (_immersiveWebReady)
            SetImmersiveWebReady(false);
    }

    /// <summary>门户状态变化时更新等待态标记与覆盖层显隐，并触发覆盖层重绘。</summary>
    partial void OnPortalStateChanged(bool immersiveReady, string? statusMessage, bool waiting)
    {
        _ = statusMessage;
        _portalStatusWaiting = waiting;
        _launchOverlay.Visibility = immersiveReady ? ViewStates.Gone : ViewStates.Visible;
        RenderLaunchOverlay();
        if (_root is not null) ViewCompat.RequestApplyInsets(_root);
    }

    /// <summary>按 AppCompat 夜间模式配置判断当前是否处于深色主题。</summary>
    private bool IsNightModeActive()
    {
        return AppCompatDelegate.DefaultNightMode switch
               {
                   AppCompatDelegate.ModeNightYes => true,
                   AppCompatDelegate.ModeNightNo => false,
                   _ => (Resources?.Configuration?.UiMode & UiMode.NightMask) == UiMode.NightYes
               };
    }

    /// <summary>按当前主题明暗刷新状态栏与导航栏图标外观。</summary>
    internal void RefreshSystemBarAppearance()
    {
        Edges.ApplySystemBarAppearance(Window, !IsNightModeActive());
    }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(null);
        Edges.Enable(Window!);
        RefreshSystemBarAppearance();
        SetContentView(ResourceConstant.Layout.activity_main);

        _root = FindViewById(ResourceConstant.Id.screen_root)!;
        _shellContent = FindViewById(ResourceConstant.Id.main_shell_content)!;
        _portalHost = FindViewById<FrameLayout>(ResourceConstant.Id.portal_host)!;
        _launchOverlay = FindViewById(ResourceConstant.Id.launch_overlay)!;

        // 先初始化门户宿主，确保桥接字段与门户状态在后续钩子执行前已就绪。
        InitPortalHost(_portalHost, savedInstanceState);

        ViewCompat.SetOnApplyWindowInsetsListener
            (
             _root, new Edges.Listener
                 ((view, insets) =>
                  {
                      var bars = insets.GetInsets
                          (WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout())!;
                      var imeBottom = insets.GetInsets(WindowInsetsCompat.Type.Ime())!.Bottom;
                      var imeVisible = Edges.ImeVisible(insets);
                      var density = Resources?.DisplayMetrics?.Density ?? 1f;
                      SafeAreaTopCssPx = SafeAreaImePolicy.ToCssPx(bars.Top, density);
                      SafeAreaBottomCssPx = SafeAreaImePolicy.ToCssPx(imeVisible ? 0 : bars.Bottom, density);
                      var activeView = IsImmersiveWebChromeActive
                          ? TwoStateShellView.FullscreenPortal
                          : TwoStateShellView.LaunchOverlay;
                      // 仅当本代 DSH 成功挂载 dshmobile-host-bridge 插件时，才把顶部安全区交给页面单层消费；
                      // 插件因版本不兼容或冲突未挂载时自动回退由原生根布局兜底避让状态栏，防止按钮顶入状态栏。
                      var pageConsumesTop = IsImmersiveWebChromeActive && _bridge.HostBridgeStaged;
                      var layout = SafeAreaImePolicy.ComputeTwoStateImmersiveInsets
                          (activeView, pageConsumesTop, bars.Left, bars.Top, bars.Right, bars.Bottom, imeBottom, imeVisible);
                      view.SetPadding(layout.RootLeft, layout.RootTop, layout.RootRight, layout.RootBottom);
                      _shellContent.SetPadding(0, 0, 0, 0);
                      ApplyLaunchOverlayInsets(layout.ContentTop, layout.ContentBottom);
                      return insets;
                  }
                 )
            );

        InitLaunchOverlay();
        OnBackPressedDispatcher.AddCallback(this, new BackCallback(this));

        // 前台服务通知在 Android 13+ 需要该权限才可见；无论用户是否授权，服务都会继续运行。
        if (savedInstanceState is null && OperatingSystem.IsAndroidVersionAtLeast(33)
                                       && CheckSelfPermission
                                              (Manifest.Permission.PostNotifications) != Permission.Granted)
            RequestPermissions([Manifest.Permission.PostNotifications], 1);
    }

    protected override void OnStart()
    {
        base.OnStart();
        _portalStarted = true;
        _ownerActive = true;

        // 网络探测仅在首帧后进行；进程首次前台强制探测，之后按节流间隔静默探测。
        var coldStart = _networkColdStart;
        _networkColdStart = false;
        _ = _bridge.RefreshNetworkAsync(coldStart, coldStart ? "cold-start" : "foreground");
        _bridge.Changed += OnMainBridgeChanged;

        // 回到前台时按节流间隔静默检查签名通道清单，仅只读拉取清单，不下载不安装。
        if (UiPrefs.ShouldAutoCheckUpdates(this, DateTimeOffset.UtcNow))
        {
            var channel = UiPrefs.UpdateChannel(this);
            _ = _bridge.RunAutoUpdateCheckAsync
                (
                 channel,
                 () => UiPrefs.SetLastAutoCheckUtcMs(this, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds())
                );
        }

        // 到前台时按用户开关与电源约束静默预热 DSH，让启动操作落在已就绪或接近就绪的宿主上。
        _ = TryEagerWarmupAsync();
        OnLaunchStart();
    }

    protected override void OnResume()
    {
        base.OnResume();
        RefreshSystemBarAppearance();
        _portalResumed = true;
        _foregroundActivity = new WeakReference<MainActivity>(this);
        UpdatePortalVisibility(false);
        SyncPortalAttachment();
        RenderLaunchOverlay();
    }

    protected override void OnPause()
    {
        _portalResumed = false;
        UpdatePortalVisibility(true);
        if (_foregroundActivity is { } reference && reference.TryGetTarget(out var current) &&
            ReferenceEquals(current, this))
            _foregroundActivity = null;
        base.OnPause();
    }

    protected override void OnStop()
    {
        _portalStarted = false;
        _ownerActive = false;
        _bridge.Changed -= OnMainBridgeChanged;
        UpdatePortalVisibility(true);
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        OnPortalDestroy();
        base.OnDestroy();
    }

    protected override void OnSaveInstanceState(Bundle outState)
    {
        SavePortalState(outState);
        base.OnSaveInstanceState(outState);
    }

    public override void OnLowMemory()
    {
        OnPortalLowMemory();
        base.OnLowMemory();
    }

    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        RefreshSystemBarAppearance();
        ViewCompat.RequestApplyInsets(_root);
    }

    /// <summary>局域网权限请求结果在此转发，具体门禁位于本地网络访问控制。</summary>
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        LocalNetworkAccess.OnRequestResult(requestCode, grantResults);
    }

    /// <summary>合并短时间内重复的桥接状态通知，并在界面线程刷新覆盖层与对话可见性。</summary>
    private void OnMainBridgeChanged(object? sender, EventArgs args)
    {
        if (IsFinishing || IsDestroyed) return;
        if (Interlocked.Exchange(ref _renderPosted, 1) != 0) return;
        RunOnUiThread
            (() =>
             {
                 Volatile.Write(ref _renderPosted, 0);
                 if (IsDestroyed || IsFinishing || !_ownerActive) return;
                 OnLaunchBridgeChanged();
                 RenderLaunchOverlay();
                 SyncPortalAttachment();
                 if (_root is not null) ViewCompat.RequestApplyInsets(_root);
             }
            );
    }

    /// <summary>
    ///     到前台时只做一次预热决策（开关 / 用户已停止 / 忙 / 运行层未就绪 / 低电量 / 省电 / 温控），失败只写操作日志。
    ///     静默预热不经过局域网权限门禁（该门禁只在手动启动或远程页触发），因此不会弹出打断用户的系统对话框。
    /// </summary>
    private async Task TryEagerWarmupAsync()
    {
        var enabled = UiPrefs.EagerWarmupEnabled(this);
        if (!enabled) return;
        var (lowBattery, powerSave) = UiPrefs.WarmupPower(this);
        try
        {
            await _bridge.TryWarmupAsync(enabled, lowBattery, powerSave).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            Log.Warn("DshMobile", "eager warmup failed: " + e.GetType().Name);
        }
    }

    /// <summary>由宿主桥接触发独立 SAF 工作区导入，不依赖已移除的页签界面。</summary>
    internal bool TriggerWorkspaceImportFromBridge()
    {
        if (IsFinishing || IsDestroyed || SupportFragmentManager.IsStateSaved) return false;
        if (_bridge is null || !Directory.Exists(_bridge.Layout.UserDataDir)) return false;
        try
        {
#pragma warning disable CS0618
            StartActivityForResult(DocumentPicker.OpenIntent(["*/*"], true), RequestWorkspaceImport);
#pragma warning restore CS0618
            return true;
        }
        catch (ActivityNotFoundException)
        {
            ShowToastOnUi("系统文件选择器不可用。");
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>由宿主桥接触发独立 SAF 工作区导出，仅允许受保护校验通过且真实存在的相对路径。</summary>
    internal bool TriggerWorkspaceExportFromBridge(string relativePath)
    {
        if (IsFinishing || IsDestroyed || SupportFragmentManager.IsStateSaved) return false;
        if (_bridge is null) return false;
        try
        {
            var normalized = WorkspaceFileSystem.NormalizeRelative(relativePath);
            if (string.IsNullOrWhiteSpace(normalized) || WorkspaceFileSystem.IsProtected(normalized)) return false;
            var fileSystem = new WorkspaceFileSystem(_bridge.Layout.UserDataDir);
            var fullPath = fileSystem.Resolve(normalized);
            if (!File.Exists(fullPath)) return false;
            _pendingWorkspaceExportRelativePath = normalized;
#pragma warning disable CS0618
            StartActivityForResult
                (DocumentPicker.CreateIntent(Path.GetFileName(normalized)), RequestWorkspaceExport);
#pragma warning restore CS0618
            return true;
        }
        catch
        {
            _pendingWorkspaceExportRelativePath = null;
            return false;
        }
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (HandleDocument(requestCode, (Result)resultCode, data)) return;
        if (HostQuickControlSupport.HandleActivityResult(_bridge, requestCode, (Result)resultCode, data)) return;
        if (requestCode is RequestWorkspaceImport or RequestWorkspaceExport)
            _ = HandleWorkspaceSafResultAsync(requestCode, (Result)resultCode, data);
    }

    private async Task HandleWorkspaceSafResultAsync(int requestCode, Result resultCode, Intent? data)
    {
        if (requestCode == RequestWorkspaceExport && resultCode != Result.Ok)
            _pendingWorkspaceExportRelativePath = null;
        if (resultCode != Result.Ok) return;
        if (_bridge is null) return;

        if (requestCode == RequestWorkspaceImport)
        {
            try
            {
                var uris = DocumentPicker.ResultUris(data);
                if (uris.Length == 0) return;
                await Task.Run
                    (async () =>
                     {
                         var files = new WorkspaceFileSystem(_bridge.Layout.UserDataDir);
                         foreach (var uri in uris)
                         {
                             var name = DocumentPicker.DisplayName(ContentResolver!, uri);
                             await using var input = ContentResolver!.OpenInputStream(uri) ??
                                                      throw new IOException("无法读取所选文档");
                             await files.ImportAsync("", name, input).ConfigureAwait(false);
                         }
                     }
                    ).ConfigureAwait(false);
                ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_imported));
            }
            catch (WorkspaceException e)
            {
                Log.Warn("DshMobile", "workspace import rejected: " + e.Message);
                ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
            }
            catch (IOException e)
            {
                Log.Warn("DshMobile", "workspace import io failed: " + e.Message);
                ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
            }
            catch (Java.Lang.Exception e)
            {
                Log.Warn("DshMobile", "workspace import java failed: " + e.Message);
                ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
            }

            return;
        }

        if (requestCode != RequestWorkspaceExport) return;
        var uri = data?.Data;
        if (uri is null) return;
        var relative = _pendingWorkspaceExportRelativePath;
        _pendingWorkspaceExportRelativePath = null;
        if (string.IsNullOrWhiteSpace(relative)) return;
        try
        {
            await Task.Run
                (async () =>
                 {
                     var files = new WorkspaceFileSystem(_bridge.Layout.UserDataDir);
                     await using var input = files.OpenRead(relative!);
                     await using var output = ContentResolver!.OpenOutputStream(uri, "wt") ??
                                              throw new IOException("无法打开导出目标");
                     await input.CopyToAsync(output).ConfigureAwait(false);
                     await output.FlushAsync().ConfigureAwait(false);
                 }
                ).ConfigureAwait(false);
            ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_exported));
        }
        catch (WorkspaceException e)
        {
            Log.Warn("DshMobile", "workspace export rejected: " + e.Message);
            ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
        }
        catch (IOException e)
        {
            Log.Warn("DshMobile", "workspace export io failed: " + e.Message);
            ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
        }
        catch (Java.Lang.Exception e)
        {
            Log.Warn("DshMobile", "workspace export java failed: " + e.Message);
            ShowToastOnUi(GetString(ResourceConstant.String.launch_saf_failed));
        }
    }

    /// <summary>兼容旧调用方：打开官方对话入口，不再创建任何页签界面。</summary>
    internal void OpenOfficialChat(bool reload = false)
    {
        if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return;
        _portalEntry.Set(true);
        if (reload) ReleaseOfficialChat();
        EnsureChatVisible();
    }

    /// <summary>兼容旧调用方：官方对话实例由受限门户统一持有。</summary>
    internal void ReleaseOfficialChat() => ReleaseChat("chats");

    /// <summary>宿主桥接触发官方对话重载确认弹窗；用户确认后才重载，取消则不改变当前会话。</summary>
    internal bool TriggerOfficialChatReloadFromBridge()
    {
        if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return false;
        if (!_bridge.BrowserSelected || _bridge.IsBusy || !_bridge.CanOpenLocalWebUiPortal) return false;
        new MaterialAlertDialogBuilder(this)
            .SetTitle(ResourceConstant.String.web_inline_reload)!
            .SetMessage(ResourceConstant.String.web_inline_reload_warning)!
            .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
            .SetPositiveButton
                (ResourceConstant.String.web_inline_reload, (_, _) =>
                 {
                     if (SupportFragmentManager.IsStateSaved || IsFinishing || IsDestroyed) return;
                     if (!_bridge.BrowserSelected || _bridge.IsBusy || !_bridge.CanOpenLocalWebUiPortal) return;
                     OpenOfficialChat(true);
                 }
                ).Show();
        return true;
    }

    private void ShowToastOnUi(string text)
    {
        if (IsFinishing || IsDestroyed) return;
        RunOnUiThread
            (() =>
             {
                 if (IsFinishing || IsDestroyed) return;
                 Toast.MakeText(this, text, ToastLength.Short)?.Show();
             }
            );
    }

    /// <summary>启动下载覆盖层的视图与事件初始化钩子，具体实现由下一轮的覆盖层分部文件提供。</summary>
    partial void InitLaunchOverlay();

    /// <summary>前台启动时的覆盖层钩子，具体实现由下一轮的覆盖层分部文件提供。</summary>
    partial void OnLaunchStart();

    /// <summary>按两态安全区计算刷新启动覆盖层顶部与底部内边距的钩子，具体实现由覆盖层分部文件提供。</summary>
    partial void ApplyLaunchOverlayInsets(int contentTop, int contentBottom);

    /// <summary>桥接状态变化后的覆盖层钩子，具体实现由下一轮的覆盖层分部文件提供。</summary>
    partial void OnLaunchBridgeChanged();

    /// <summary>覆盖层返回键处理钩子；将 handled 置为 true 表示已收起日志等覆盖层内容。</summary>
    partial void HandleLaunchOverlayBack(ref bool handled);

    /// <summary>重绘启动下载覆盖层的钩子，具体实现由下一轮的覆盖层分部文件提供。</summary>
    partial void RenderLaunchOverlay();

    /// <summary>
    ///     返回键分层处理：先让受限门户消费返回，其次沉浸态双击返回桌面，再收起日志，最后交给系统默认返回。
    /// </summary>
    private sealed class BackCallback(MainActivity owner) : OnBackPressedCallback(true)
    {
        public override void HandleOnBackPressed()
        {
            if (owner.OnPortalBack())
            {
                owner._lastBackExitHintElapsedMs = 0;
                return;
            }

            // 沉浸式主界面无浮层可退时，启用「再按一次返回桌面」防边缘侧滑误退；
            // 二次确认通过 MoveTaskToBack 移至后台，保留运行中的 DSH 与页面实例。
            if (owner.IsImmersiveWebChromeActive)
            {
                var now = Android.OS.SystemClock.ElapsedRealtime();
                if (!SafeAreaImePolicy.ShouldExitOnSecondBack(now, owner._lastBackExitHintElapsedMs))
                {
                    owner._lastBackExitHintElapsedMs = now;
                    Toast.MakeText(owner, "再按一次返回桌面", ToastLength.Short)?.Show();
                    return;
                }

                owner._lastBackExitHintElapsedMs = 0;
                owner.MoveTaskToBack(true);
                return;
            }

            owner._lastBackExitHintElapsedMs = 0;
            var handled = false;
            owner.HandleLaunchOverlayBack(ref handled);
            if (handled) return;

            Enabled = false;
            owner.OnBackPressedDispatcher.OnBackPressed();
            Enabled = true;
        }
    }
}
