// ADR-0055：受限 Android 原生 WebView 唯一容器实现（常规 Debug 与 Release 默认启用）。
using Android.Content;
using _Microsoft.Android.Resource.Designer;
using Message = Android.OS.Message;
using Android.Views;
using Android.Webkit;
using DshMobile.App.Bridge;
using DshMobile.App.Remote;
using DshMobile.Application.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Runtime.Hosting;
using AView = Android.Webkit.WebView;

namespace DshMobile.App.Bridge
{
    public sealed partial class BridgeHost
    {
        private readonly Lock _diagnosticGate = new();
        private LoopbackPortalProxy? _diagnosticPortal;

        internal bool CanPrepareBlankEngine()
        {
            var (low, saving) = DshMobile.App.Ui.UiPrefs.WarmupPower(_context);
            return WarmupPolicy.Decide(true, Volatile.Read(ref _userStopped) != 0, false,
                Runtime.HostOwnsProcesses, low, saving, Governance.CurrentHeatGovernance().Tier)
                == WarmupDecision.Start;
        }

        internal LoopbackPortalProxy? BeginDiagnosticPortal(DshHost host, WebGeneration key, bool accelerate)
        {
            bool Current() => host is { WebPrimary: true } && ReferenceEquals(host, Runtime.Host) &&
                host.Web.Key == key && CanOpenLocalWebUiPortal;
            lock (_diagnosticGate)
            {
                if (!Current() || !BrowserSelected || IsBusy || _diagnosticPortal != null ||
                    Governance.Leases.HasActiveLease || CsRemoteConnection.Current ||
                    _localPortalProxy.HasActiveOrRecentClients(TimeSpan.Zero)) return null;
                _localPortalProxy.RevokeAll();
                return _diagnosticPortal = new LoopbackPortalProxy(
                    () => host?.Port, Runtime.HostTokenSource, Current,
                    log: text =>
                    {
                        if (text == "portal: socket upgraded") Android.Util.Log.Info("DshMobile", "portal-lab socket upgraded");
                    }, generation: () => host?.Web.Key ?? default,
                    authenticated: id => host?.ReportPortal(id, false))
                    {
                        Restricted = true, AcquireUpload = AcquireUploadLease,
                        BootLayout = Layout, DiagnosticAssets = accelerate ? Layout : null,
                        DiagnosticTiming = (kind, ms) => Android.Util.Log.Info("DshMobile",
                            $"portal-lab transfer={kind} elapsed_ms={ms}"),
                        HostBridge = CreatePortalHostBridge()
                    };
            }
        }

        internal bool OwnsDiagnosticPortal(LoopbackPortalProxy proxy)
            => ReferenceEquals(Volatile.Read(ref _diagnosticPortal), proxy);

        internal void CloseDiagnosticPortal(LoopbackPortalProxy? expected = null)
        {
            lock (_diagnosticGate)
            {
                var portal = _diagnosticPortal;
                if (portal == null || expected != null && !ReferenceEquals(expected, portal)) return;
                _diagnosticPortal = null;
                portal.Dispose();
            }
        }
    }
}

namespace DshMobile.App
{
    public sealed partial class MainActivity
    {
        private const string RecycledNotice = "对话页面已回收，未提交的草稿未恢复。";

        private BridgeHost _bridge = null!;
        private Surface? _surface;
        private readonly PortalRecoveryTracker _recovery = new();
        private FrameLayout? _chatRoot;
        private View _status = null!;
        private TextView _message = null!;
        private View _wait = null!;
        private (DshHost Host, WebGeneration Key)? _failed;
        private AView? _prepared;
        private bool _prepareAttempted;
        private bool _firstFrame;
        private bool _queued;
        private bool _paused;
        private bool _portalStarted;
        private bool _portalResumed;
        private string? _portalDiagnosticMessage;

        internal void InitPortalHost(FrameLayout portalHost, Bundle? savedState)
        {
            _bridge = DshMobileApplication.Current.Bridge;
            _chatRoot = portalHost;
            _firstFrame = false;
            // 仅预测性引擎创建等待首帧绘制；已就绪页面绝不等待首帧。
            portalHost.PostOnAnimation(new Java.Lang.Runnable(() => portalHost.Post(() =>
            {
                if (!ReferenceEquals(_chatRoot, portalHost) || !portalHost.IsAttachedToWindow) return;
                _firstFrame = portalHost.IsLaidOut;
                EnsureChatVisible();
            })));
            _status = portalHost.FindViewById(ResourceConstant.Id.portal_status)!;
            _message = portalHost.FindViewById<TextView>(ResourceConstant.Id.portal_message)!;
            _wait = portalHost.FindViewById(ResourceConstant.Id.portal_wait)!;
            if (savedState?.GetBoolean("portalWasOpen") == true)
            {
                Hint(RecycledNotice);
                _recovery.MarkRecycled();
            }
            if (!_bridge.BrowserSelected) EnsurePortalState(false);
        }

        private void Hint(string text)
        {
            Toast.MakeText(this, text, ToastLength.Long)?.Show();
        }

        private void SyncImmersiveChrome(bool ready)
        {
            SetPortalOverlayState(ready, ready ? null : _portalDiagnosticMessage, false);
        }

        /// <summary>同步受限门户的沉浸式就绪态与启动/恢复覆盖层提示；具体覆盖层渲染由该 partial 钩子衔接。</summary>
        internal void SetPortalOverlayState(bool immersiveReady, string? statusMessage, bool waiting)
        {
            SetImmersiveWebReady(immersiveReady);
            _portalDiagnosticMessage = statusMessage;
            OnPortalStateChanged(immersiveReady, statusMessage, waiting);
        }

        partial void OnPortalStateChanged(bool immersiveReady, string? statusMessage, bool waiting);

        private void Status(string text, bool waiting = false)
        {
            if (_recovery.RecycledDraftNoticePending && !text.Contains(RecycledNotice, StringComparison.Ordinal))
                text += RecycledNotice;
            _portalDiagnosticMessage = text;
            _status.Visibility = ViewStates.Visible;
            _wait.Visibility = waiting ? ViewStates.Visible : ViewStates.Gone;
            if (_message.Text != text) _message.Text = text;
            SetPortalOverlayState(false, text, waiting);
        }

        /// <summary>仅保留原生模式切换的最小解耦：原生模式只释放门户并隐藏门户状态层。</summary>
        internal bool EnsurePortalState(bool web)
        {
            if (_chatRoot is null) return false;
            if (!web)
            {
                SetPortalOverlayState(false, null, false);
                ReleaseChat("mode");
                _status.Visibility = ViewStates.Gone;
                return false;
            }
            if (RetainSurface()) return true;
            EnsureChatVisible();
            return true;
        }

        internal void EnsureChatVisible()
        {
            if (_queued || _surface != null || !_portalStarted || !_portalResumed || _paused ||
                _chatRoot is not { } root || !_bridge.BrowserSelected || !ShouldAttachPortal()) return;
            // 合并状态变化，并在分配引擎之前离开当前布局事务。
            _queued = true;
            root.Post(() =>
            {
                if (!ReferenceEquals(root, _chatRoot)) return;
                _queued = false;
                if (_surface != null || !_portalStarted || !_portalResumed || _paused ||
                    !_bridge.BrowserSelected || !ShouldAttachPortal()) return;
                Connect(root);
            });
        }

        private void Connect(FrameLayout root)
        {
            var host = _bridge.Runtime.Host;
            if (CsRemoteConnection.Current)
            {
                DropPrepared();
                Status("远程连接使用原生界面。请先在设置中断开远程连接。");
                return;
            }
            if (host is not { WebPrimary: true } || !_bridge.CanOpenLocalWebUiPortal)
            {
                var phase = _bridge.Status.Phase;
                if (host?.Web.Error == "WEB_TOKEN_TIMEOUT")
                    Status(GetString(ResourceConstant.String.plugins_webui_token_timeout));
                else if (_bridge.IsWarmingUp || phase is HomePhase.Starting or HomePhase.WaitingForDsh)
                {
                    Status("正在连接本机 DSH…", true);
                    // 真实启动期间预创建一个空白引擎，此时尚无票据、URL 或网络请求。
                    if (_firstFrame && !_prepareAttempted && _bridge.Runtime.HostOwnsProcesses)
                    {
                        _prepareAttempted = true;
                        try
                        {
                            if (!_bridge.CanPrepareBlankEngine()) return;
                            // 让 Android 在状态层后方完成空引擎的测量与挂载。
                            _prepared = Surface.Create(this);
                            _prepared.ImportantForAccessibility = ImportantForAccessibility.NoHideDescendants;
                            root.AddView(_prepared, 0, new FrameLayout.LayoutParams(-1, -1));
                        }
                        catch (Exception) { DropPrepared(); }
                    }
                    return;
                }
                else if (phase == HomePhase.Ready && host?.WebPrimary == true)
                    Status("正在等待本机认证…", true);
                else if (_bridge.IsBusy)
                    Status("正在更新运行状态…", true);
                else if (phase == HomePhase.NotInstalled)
                    Status("请在设置的运行控制中安装运行环境。");
                else if (phase == HomePhase.Failed)
                    Status("DSH 启动失败，请在设置的运行控制中查看详情。");
                else
                    Status("DSH 未启动，请在设置的运行控制中启动。");
                DropPrepared();
                return;
            }
            var key = host.Web.Key;
            if (_failed == (host, key)) return; // 渲染器或认证失败后不再进入重试循环。
            _recovery.BeginNavigation(key);
            if (_recovery.IsLocked)
            {
                _failed = (host, key);
                Status("已达到本代次自动恢复上限，请到「设置」中重新加载对话，或在运行控制中管理与停止服务。");
                return;
            }
            _failed = null;
            if (_bridge.IsBusy) { Status("正在连接本机 DSH…", true); return; }
            LoopbackPortalProxy? proxy = null;
            try
            {
                proxy = _bridge.BeginDiagnosticPortal(host, key, accelerate: false);
                if (proxy == null)
                {
                    DropPrepared();
                    Status("请先关闭外部浏览器中的 DSH 标签页并结束传输，再切回对话。");
                    return;
                }
                Status("正在加载对话…", true);
                _surface = new Surface(this, host, proxy, key);
                _paused = false;
                _surface.Open(root);
            }
            catch (Exception ex)
            {
                if (proxy != null) _bridge.CloseDiagnosticPortal(proxy);
                if (ex.GetType().Name.Contains("MissingWebView", StringComparison.Ordinal) ||
                    ex is Android.Util.AndroidRuntimeException or Android.Views.InflateException)
                    Failed(host, key, PortalFailureKind.EngineMissing,
                        "当前设备缺少可用网页渲染引擎，请在「设置」中切回原生模式或管理服务。");
                else
                    Failed(host, key, PortalFailureKind.LoadError,
                        "无法加载官方对话，请在「设置」中重新加载对话或管理服务。");
            }
        }

        private void Failed(DshHost host, WebGeneration key, PortalFailureKind kind, string message)
        {
            var outcome = _recovery.RecordFailure(key, kind);
            if (outcome.LockGeneration) _failed = (host, key);
            DestroySurface("failure");
            DropPrepared();
            Status(outcome.LockGeneration
                ? message + " 请到「设置」中重新加载对话，或在运行控制中管理与停止服务。"
                : message + " 请稍后重试，或到「设置」中重新加载对话。");
        }

        private void DropPrepared()
        {
            var page = _prepared;
            _prepared = null;
            if (page == null) return;
            (page.Parent as ViewGroup)?.RemoveView(page);
            page.Destroy();
        }

        internal void ReleaseChat(string reason = "explicit")
        {
            if (reason == "reload") _recovery.Reset();
            _failed = null;
            _prepareAttempted = false;
            DestroySurface(reason);
            DropPrepared();
        }

        private bool RetainSurface()
        {
            if (_surface is not { } page) return false;
            if (page.ReleaseReason() is not { } reason)
            {
                // Preserve the landed document's visibility while held. Current still
                // denies requests, navigation and file access until the host recovers.
                if (!page.IsHeld && _immersiveWebReady != page.IsImmersiveReady)
                    SyncImmersiveChrome(page.IsImmersiveReady);
                return true;
            }
            DestroySurface(reason);
            return false;
        }

        private void DestroySurface(string reason)
        {
            SyncImmersiveChrome(false);
            var old = _surface;
            _surface = null;
            // Only the old WebView was paused. Its replacement has its own lifecycle.
            _paused = false;
            old?.Close(reason);
        }

        /// <summary>由宿主生命周期同步门户的暂停/恢复态；未启动、未恢复或显式暂停时统一按暂停处理。</summary>
        internal void UpdatePortalVisibility(bool paused)
        {
            var shouldPause = paused || !_portalStarted || !_portalResumed;
            if (shouldPause) DropPrepared();
            if (_surface is not { } page) return;
            if (RetainSurface() && shouldPause != _paused)
            {
                _paused = shouldPause;
                if (shouldPause) page.Page.OnPause();
                else page.Page.OnResume();
            }
        }

        /// <summary>保存门户是否曾打开的最小布尔状态，不保存票据、表单或网页历史。</summary>
        internal void SavePortalState(Bundle outState)
        {
            if (_surface != null) outState.PutBoolean("portalWasOpen", true);
        }

        /// <summary>宿主销毁时释放门户实例与引用，避免复用旧视图。</summary>
        internal void OnPortalDestroy()
        {
            ReleaseChat("view");
            _queued = false;
            _chatRoot = null;
            _status = _message = null!;
            _wait = null!;
            _portalStarted = false;
            _portalResumed = false;
            _paused = false;
        }

        internal void OnPortalLowMemory()
        {
            DropPrepared();
            if (_surface != null && (!_portalStarted || !_portalResumed || _paused))
            {
                _recovery.MarkRecycled();
                DestroySurface("memory");
            }
        }

        internal bool OnPortalBack()
        {
            if (!_portalStarted || !_portalResumed || _paused) return false;
            if (_surface is not { } page) return false;
            var history = page.Page.CopyBackForwardList();
            var previousUrl = history is { CurrentIndex: > 0 }
                ? history.GetItemAtIndex(history.CurrentIndex - 1)?.Url
                : null;
            if (PortalRecoveryPolicy.DecideBack(page.Current, previousUrl, page.Port, page.BoundKey,
                    _bridge.Runtime.Host?.Web.Key ?? default) != PortalBackDecision.GoBack)
                return false;
            if (!page.Page.CanGoBack()) return false;
            page.Page.GoBack();
            return true;
        }

        private sealed partial class Surface(MainActivity owner, DshHost host, LoopbackPortalProxy proxy, WebGeneration key)
        {
            private static long _sequence;
            private readonly long _id = Interlocked.Increment(ref _sequence);
            private readonly DshHost _host = host;
            private bool _held;
            private readonly HashSet<string> _signals = [];
            private readonly MainActivity _owner = owner;
            private readonly LoopbackPortalProxy _proxy = proxy;
            private readonly WebGeneration _key = key;
            private readonly CancellationTokenSource _lifetime = new();
            private int _port;
            private string? _ticket;
            private bool _landed;
            private AView? _popupTrap;
            private long _popupTrapToken;
            private bool _committed;
            private bool _rendererGone;
            private readonly long _startedAt = Android.OS.SystemClock.ElapsedRealtime();
            private void Mark(string stage, bool diagnostic = false)
            {
                if (!Current && !(diagnostic && ReferenceEquals(_owner._surface, this) &&
                    _landed && _owner._bridge.OwnsDiagnosticPortal(_proxy) &&
                    ReferenceEquals(_owner._bridge.Runtime.Host, _host) && _host.Web.Key == _key)) return;
                var elapsed = Android.OS.SystemClock.ElapsedRealtime() - _startedAt;
                Android.Util.Log.Info("DshMobile", $"portal-lab stage={stage} elapsed_ms={elapsed} width={Page.Width} height={Page.Height} page_id={_id}");
            }
            public AView Page { get; private set; } = null!;
            public bool Current => ReferenceEquals(_owner._surface, this) &&
                _owner._bridge.OwnsDiagnosticPortal(_proxy) &&
                ReferenceEquals(_owner._bridge.Runtime.Host, _host) && _host.WebPrimary &&
                _host.Web.Key == _key && _owner._bridge.CanOpenLocalWebUiPortal && !CsRemoteConnection.Current;
            public bool IsHeld => _held;
            public bool IsImmersiveReady => (_committed || _landed) && Current;
            internal int Port => _port;
            internal WebGeneration BoundKey => _key;

            public string? ReleaseReason()
            {
                var bridge = _owner._bridge;
                if (!bridge.OwnsDiagnosticPortal(_proxy)) return "revoked";
                if (CsRemoteConnection.Current) return "remote";
                if (!ReferenceEquals(bridge.Runtime.Host, _host)) return "host";
                if (!_host.WebPrimary || _host.State != DshHostState.Ready || !bridge.IsFullWebUiCompatActive ||
                    string.IsNullOrWhiteSpace(_host.Token)) return "inactive";
                var state = _host.Web.PageState(_key, _landed);
                if (state is not (WebPageState.Current or WebPageState.Hold)) return state.ToString();
                if (_held != (state == WebPageState.Hold))
                {
                    _held = !_held;
                    var elapsed = Android.OS.SystemClock.ElapsedRealtime() - _startedAt;
                    Android.Util.Log.Info("DshMobile", $"portal-lab hold={_held} page_id={_id} elapsed_ms={elapsed}");
                }
                return null;
            }

            public bool Allows(string? raw, PortalRequestKind kind) =>
                Current && raw != null && PortalNavigation.Decide(raw, kind, _port, _key,
                    _owner._bridge.Runtime.Host?.Web.Key ?? default, _ticket, false) == PortalDecision.Allow;

            public static AView Create(Context context, bool urlTrapOnly = false)
            {
                AView.SetWebContentsDebuggingEnabled(false);
                var page = new AView(context)
                {
                    SaveEnabled = false, SaveFromParentEnabled = false,
                    ImportantForAutofill = ImportantForAutofill.NoExcludeDescendants
                };
                try
                {
                    var settings = page.Settings;
                    settings.AllowFileAccess = false;
                    settings.AllowContentAccess = false;
                    #pragma warning disable CS0618, CA1422
                    settings.AllowFileAccessFromFileURLs = false;
                    settings.AllowUniversalAccessFromFileURLs = false;
                    #pragma warning restore CS0618, CA1422
                    settings.MixedContentMode = MixedContentHandling.NeverAllow;
                    settings.JavaScriptCanOpenWindowsAutomatically = false;
                    settings.SetSupportMultipleWindows(!urlTrapOnly);
                    settings.SetGeolocationEnabled(false);
                    settings.SafeBrowsingEnabled = true;
                    settings.MediaPlaybackRequiresUserGesture = true;
                    settings.DomStorageEnabled = !urlTrapOnly;
                    settings.UseWideViewPort = true;
                    settings.LoadWithOverviewMode = false;
                    settings.JavaScriptEnabled = !urlTrapOnly;
                    CookieManager.Instance?.SetAcceptThirdPartyCookies(page, false);
                    return page;
                }
                catch { page.Destroy(); throw; }
            }

            public void DisposePopupTrap()
            {
                Interlocked.Increment(ref _popupTrapToken);
                var trap = _popupTrap;
                _popupTrap = null;
                if (trap == null) return;
                try
                {
                    trap.SetWebViewClient(null!);
                    trap.StopLoading();
                    trap.Destroy();
                }
                catch (Exception)
                {
                    // 无 WebView 引擎或视图已销毁时，清理路径不应阻断后续释放。
                }
            }

            private bool OpenPopupUrlTrap(AView.WebViewTransport transport, Message result)
            {
                DisposePopupTrap();
                var token = Volatile.Read(ref _popupTrapToken);
                AView trap;
                try
                {
                    trap = Create(_owner, urlTrapOnly: true);
                }
                catch (Exception)
                {
                    // 无 WebView 引擎或系统组件不可用时，捕获器创建失败，直接拒绝新窗口。
                    DisposePopupTrap();
                    return false;
                }
                _popupTrap = trap;
                trap.SetWebViewClient(new PopupUrlTrapClient(this, token));
                transport.WebView = trap;
                result.SendToTarget();
                Page.PostDelayed(() =>
                {
                    if (token != Volatile.Read(ref _popupTrapToken)) return;
                    DisposePopupTrap();
                }, 15000);
                return true;
            }

            public void HandleCapturedPopupUrl(string raw)
            {
                if (!Current) return;
                var currentKey = _owner._bridge.Runtime.Host?.Web.Key ?? default;
                var external = PortalNavigation.Decide(raw, PortalRequestKind.ExternalLink, _port, _key, currentKey, null,
                    userGesture: true);
                var navigate = Allows(raw, PortalRequestKind.Navigate);
                PortalExportDecision? classify = null;
                if (external != PortalDecision.ConfirmExternally && !navigate)
                    classify = PortalExportPolicy.ClassifyNavigationOrDownload(
                        raw, _port, _key, currentKey, hasUserGesture: true, isNewWindow: false);
                Uri.TryCreate(raw, UriKind.Absolute, out var u);
                var outcome = external == PortalDecision.ConfirmExternally
                    ? "ExternalLink:ConfirmExternally"
                    : navigate
                        ? "Navigate:Allow"
                        : classify is { } rejected
                            ? $"Classify:{rejected.Category}:{rejected.ReasonCode}"
                            : "Classify:unknown";
                Android.Util.Log.Info("DshMobile",
                    $"portal-popup scheme={u?.Scheme ?? "none"} host={u?.Host ?? "none"} result={outcome}");
                if (external == PortalDecision.ConfirmExternally)
                    ConfirmLink(raw, hasUserGesture: true);
                else if (navigate)
                    Page?.LoadUrl(raw);
                else
                    _owner.Hint(classify?.RejectionHint ?? "当前页面不支持打开该链接，请留在当前页面。");
            }

            private sealed class PopupUrlTrapClient(Surface scope, long token) : WebViewClient
            {
                private int _captured;

                private bool TryCapture(string? raw)
                {
                    if (string.IsNullOrEmpty(raw)) return false;
                    var captured = Interlocked.Exchange(ref _captured, 1) == 0;
                    if (!captured) return false;
                    scope._owner.RunOnUiThread(() =>
                    {
                        if (Volatile.Read(ref scope._popupTrapToken) != token) return;
                        scope.DisposePopupTrap();
                        scope.HandleCapturedPopupUrl(raw);
                    });
                    return true;
                }

                public override bool ShouldOverrideUrlLoading(AView? trapView, IWebResourceRequest? request)
                {
                    if (request?.IsForMainFrame != true) return true;
                    var raw = request.Url?.ToString();
                    if (string.IsNullOrEmpty(raw) || raw.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                        return false; // 等待 window.open('about:blank') 后的首次地址赋值。
                    TryCapture(raw);
                    return true;
                }

                public override WebResourceResponse? ShouldInterceptRequest(AView? trapView, IWebResourceRequest? request)
                {
                    if (Volatile.Read(ref scope._popupTrapToken) != token || !scope.Current ||
                        request is not { IsForMainFrame: true })
                        return new WebResourceResponse("text/plain", "utf-8", 204, "No Content",
                            new Dictionary<string, string>(), Stream.Null);
                    var raw = request.Url?.ToString();
                    if (string.IsNullOrEmpty(raw) || raw.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                        return null;
                    TryCapture(raw);
                    return new WebResourceResponse("text/plain", "utf-8", 204, "No Content",
                        new Dictionary<string, string>(), Stream.Null);
                }

                public override void OnPageStarted(AView? trapView, string? url, Android.Graphics.Bitmap? favicon)
                {
                    if (Volatile.Read(ref scope._popupTrapToken) != token || string.IsNullOrEmpty(url) ||
                        url.Equals("about:blank", StringComparison.OrdinalIgnoreCase))
                        return;
                    trapView?.StopLoading();
                    TryCapture(url);
                }
            }

            public void Open(FrameLayout root)
            {
                var ticket = _proxy.TryIssueLaunchUri() ?? throw new InvalidOperationException();
                _port = ticket.Port;
                _ticket = ticket.AbsoluteUri;
                if (!Allows(_ticket, PortalRequestKind.Launch)) throw new InvalidOperationException();
                Page = _owner._prepared ?? Create(_owner);
                _owner._prepared = null;
                Page.SetWebViewClient(new Client(this));
                Page.SetWebChromeClient(new Chrome(this));
                Page.SetDownloadListener(new Downloads(this));
                if (Page.Parent == null) root.AddView(Page, 0, new FrameLayout.LayoutParams(-1, -1));
                Page.ImportantForAccessibility = ImportantForAccessibility.Auto;
                Page.LayoutChange += (_, e) =>
                {
                    if (e.Right == e.OldRight && e.Bottom == e.OldBottom) return;
                    Mark("layout");
                    if (Current && Page.RootWindowInsets is { } insets)
                    {
                        var ime = insets.GetInsets(WindowInsets.Type.Ime())?.Bottom ?? 0;
                        var bars = insets.GetInsets(WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout());
                        Android.Util.Log.Info("DshMobile", $"portal-lab insets page_id={_id} ime={ime} top={bars?.Top} bottom={bars?.Bottom}");
                    }
                };
                Mark("navigate");
                if (Page.Width > 0 && Page.Height > 0) Mark("layout");
                Page.LoadUrl(_ticket);
                Page.PostDelayed(() =>
                {
                    if (Current && !_committed)
                        Fail(PortalFailureKind.BlankTimeout, "网页连续白屏超时，请到「设置」中重新加载对话或停止服务。");
                }, 12000);
                Page.PostDelayed(() =>
                {
                    if (Current && !_landed)
                        Fail(PortalFailureKind.LoadError, "网页加载超时。请检查服务或在「设置」中重新加载对话。");
                }, 25000);
            }


            public void Close(string reason)
            {
                Android.Util.Log.Info("DshMobile", $"portal-lab release={reason} page_id={_id}");
                _lifetime.Cancel();
                DisposePopupTrap();
                CancelFiles();
                _owner._bridge.CloseDiagnosticPortal(_proxy);
                try
                {
                    if (Page != null)
                    {
                        (Page.Parent as ViewGroup)?.RemoveView(Page);
                        try
                        {
                            if (!_rendererGone) Page.StopLoading();
                            Page.Destroy();
                        }
                        catch (Exception)
                        {
                            // 无 WebView 引擎或系统组件不可用时，销毁路径不应阻断后续清理与释放。
                        }
                        try
                        {
                            WebStorage.Instance?.DeleteOrigin($"http://127.0.0.1:{_port}");
                            CookieManager.Instance?.SetCookie($"http://127.0.0.1:{_port}/",
                                "__dshmobile_portal=; Max-Age=0; Path=/; HttpOnly; SameSite=Strict");
                        }
                        catch (Exception)
                        {
                            // WebStorage/CookieManager 在无 WebView 引擎（MissingWebViewPackageException /
                            // AndroidRuntimeException）或系统组件不可用时可能抛出异常，清理失败不二次崩溃。
                        }
                    }
                }
                finally
                {
                    _lifetime.Dispose();
                }
            }

            private void Fail(PortalFailureKind kind, string message)
            {
                if (!ReferenceEquals(_owner._surface, this)) return;
                _owner.Failed(_host, _key, kind, message);
            }

            private sealed class Client(Surface scope) : WebViewClient
            {
                public override void OnPageStarted(AView? view, string? url, Android.Graphics.Bitmap? icon)
                {
                    if (scope._landed && !scope.Allows(url, PortalRequestKind.Navigate))
                        scope.Fail(PortalFailureKind.LoadError, "原页面已离开。请重新打开，以免把文件交给其他页面。");
                }

                public override WebResourceResponse? ShouldInterceptRequest(AView? view, IWebResourceRequest? request)
                {
                    var url = request?.Url?.ToString();
                    if (request != null && (request.IsForMainFrame
                        ? request.Method == "GET" && (scope.Allows(url, PortalRequestKind.Navigate) ||
                            scope.Allows(url, PortalRequestKind.Launch))
                        : scope.Allows(url, request.Method is "GET" or "HEAD" ?
                            PortalRequestKind.Resource : PortalRequestKind.Form))) return null;
                    return new WebResourceResponse("text/plain", "UTF-8", 403, "Forbidden",
                        new Dictionary<string, string>(), Stream.Null);
                }

                public override bool ShouldOverrideUrlLoading(AView? view, IWebResourceRequest? request)
                {
                    if (request is not { IsForMainFrame: true, Method: "GET" } || !scope.Current) return true;
                    var raw = request.Url?.ToString();
                    if (scope.Allows(raw, request.IsRedirect ? PortalRequestKind.Redirect : PortalRequestKind.Navigate))
                        return false;
                    if (raw != null && !request.IsRedirect)
                        scope.ConfirmLink(raw, request.HasGesture);
                    return true;
                }

                public override void OnPageCommitVisible(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate)) return;
                    scope._committed = true;
                    scope._owner._recovery.MarkCommitted();
                    scope._owner._status.Visibility = ViewStates.Gone;
                    scope._owner.SetPortalOverlayState(scope.IsImmersiveReady, null, false);
                    scope.Mark("commit");
                }

                public override void OnPageFinished(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate) || scope._landed ||
                        scope._owner._bridge.Runtime.Host?.Web.Authenticated != true) return;
                    scope._ticket = null;
                    scope._landed = true;
                    scope._owner._status.Visibility = ViewStates.Gone;
                    scope._owner.SetPortalOverlayState(scope.IsImmersiveReady, null, false);
                    scope.Mark("document");
                    view?.ClearHistory();
                }

                public override void OnReceivedSslError(AView? view, SslErrorHandler? handler, Android.Net.Http.SslError? error)
                    => handler?.Cancel();

                public override void OnReceivedError(AView? view, IWebResourceRequest? request, WebResourceError? error)
                {
                    if (request?.IsForMainFrame == true)
                        scope.Fail(PortalFailureKind.LoadError, "网页连接失败。请返回运行管理检查服务。");
                }

                public override void OnReceivedHttpError(AView? view, IWebResourceRequest? request, WebResourceResponse? error)
                {
                    if (request?.IsForMainFrame != true) return;
                    if (error?.StatusCode is 401 or 403)
                        scope.Fail(PortalFailureKind.AuthFailed,
                            "网页认证已失效，请在「设置」中重新加载对话或停止服务。");
                    else
                        scope.Fail(PortalFailureKind.LoadError, "网页认证或加载失败，请重新打开。");
                }

                public override bool OnRenderProcessGone(AView? view, RenderProcessGoneDetail? detail)
                {
                    scope._rendererGone = true;
                    scope.Fail(PortalFailureKind.RendererGone,
                        "网页进程已退出。未提交的草稿未恢复，请在「设置」中重新加载对话。");
                    return true;
                }
            }

            private sealed class Chrome(Surface scope) : WebChromeClient
            {
                private int _fieldChanges;
                public override bool OnConsoleMessage(ConsoleMessage? message)
                {
                    // 绝不输出控制台文本、URL、账号数据或脚本参数。
                    var text = message?.Message() ?? "";
                    // 仅作为不可信诊断提示，任何信号都无权授权或驱动操作。
                    if (text is "dshmobile:field-clipped" or "dshmobile:field-visible" && _fieldChanges < 32)
                    {
                        _fieldChanges++;
                        scope.Mark(text == "dshmobile:field-visible" ? "field-visible" : "field-clipped", diagnostic: true);
                    }
                    var stage = text switch
                    {
                        "dshmobile:mounted" => "mounted",
                        "dshmobile:editor-found" => "editor-found",
                        "dshmobile:editable" => "editable",
                        "dshmobile:focus" => "focus",
                        "dshmobile:beforeinput" => "beforeinput",
                        "dshmobile:mutation" => "mutation",
                        "dshmobile:input" => "input",
                        "dshmobile:feedback" => "feedback",
                        _ => null
                    };
                    if (stage != null && scope._signals.Add(stage)) scope.Mark(stage, diagnostic: true);
                    var code = text.Contains("Content Security Policy", StringComparison.OrdinalIgnoreCase) ?
                        text.Contains("eval", StringComparison.OrdinalIgnoreCase) ? "csp-eval" :
                        text.Contains("inline", StringComparison.OrdinalIgnoreCase) ? "csp-inline" : "csp-other" :
                        text.Contains("403", StringComparison.Ordinal) ? "denied" :
                        text.Contains("Uncaught", StringComparison.Ordinal) ? "script" : null;
                    if (code != null && scope.Current) Android.Util.Log.Warn("DshMobile", "portal-lab event=" + code);
                    return true;
                }
                public override void OnPermissionRequest(PermissionRequest? request) => request?.Deny();
                public override bool OnCreateWindow(AView? view, bool dialog, bool gesture, Message? result)
                {
                    // 官方聊天正文外链通常带 target="_blank"；仅在用户主动点击锚点且通过外部 HTTPS 分类策略时弹出原生外链确认框，
                    // 其余用户手势弹窗交给单工厂创建的瞬态 URL 捕获器读取首个真实 URL，绝不创建可见第二窗口或放行任意弹窗。
                    var currentKey = scope._owner._bridge.Runtime.Host?.Web.Key ?? default;
                    var hitLink = gesture && !dialog && view?.GetHitTestResult() is { } hit &&
                        hit.Type is HitTestResult.SrcAnchorType or HitTestResult.SrcImageAnchorType &&
                        !string.IsNullOrEmpty(hit.Extra) ? hit.Extra : null;
                    if (hitLink != null)
                    {
                        var linkDecision = PortalExportPolicy.ClassifyNavigationOrDownload(
                            hitLink, scope._port, scope._key, currentKey, hasUserGesture: true, isNewWindow: false);
                        if (linkDecision.Category == PortalNavigationOrDownloadCategory.ExternalHttpConfirm)
                        {
                            scope.ConfirmLink(hitLink, hasUserGesture: true);
                            return false;
                        }
                        if (scope.Allows(hitLink, PortalRequestKind.Navigate))
                        {
                            scope.Page.LoadUrl(hitLink);
                            return false;
                        }
                    }
                    else if (gesture && !dialog && scope.Current &&
                        result is { Obj: AView.WebViewTransport transport } &&
                        scope.OpenPopupUrlTrap(transport, result))
                    {
                        return true;
                    }

                    var decision = PortalExportPolicy.ClassifyNavigationOrDownload(
                        null, scope._port, scope._key, currentKey, gesture, isNewWindow: true);
                    scope._owner.Hint(decision.RejectionHint ??
                        "当前页面不支持直接打开新窗口，如需登录或浏览外部页面请在系统浏览器中打开。");
                    return false;
                }

                public override bool OnShowFileChooser(AView? view, IValueCallback? callback, FileChooserParams? options)
                {
                    if (callback == null) return false;
                    scope.Pick(callback, options);
                    return true;
                }
            }
        }
    }
}
