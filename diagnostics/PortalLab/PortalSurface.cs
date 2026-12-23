#if !DEBUG || !DSH_PORTAL_LAB
#error The local portal may only be linked into the isolated diagnostic application.
#endif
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
                        DiagnosticAssets = accelerate ? Layout : null,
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

namespace DshMobile.App.Chats
{
    public sealed partial class ChatsFragment
    {
        private const string RecycledNotice = "对话页面已回收，未提交的草稿未恢复。";

        private Surface? _surface;
        private readonly PortalRecoveryTracker _recovery = new();
        private FrameLayout? _chatRoot;
        private View? _nativeChats;
        private View _status = null!;
        private TextView _message = null!;
        private View _wait = null!;
        private (DshHost Host, WebGeneration Key)? _failed;
        private AView? _prepared;
        private bool _prepareAttempted;
        private bool _firstFrame;
        private bool _queued;
        private bool _paused;

        private View CreateChatRoot(LayoutInflater inflater, ViewGroup? container, Bundle? saved)
        {
            var root = (FrameLayout)inflater.Inflate(ResourceConstant.Layout.portal_panel, container, false)!;
            _chatRoot = root;
            _firstFrame = false;
            // Only speculative engine creation waits for the first draw. A ready page never waits on it.
            root.PostOnAnimation(new Java.Lang.Runnable(() => root.Post(() =>
            {
                if (!ReferenceEquals(_chatRoot, root) || !root.IsAttachedToWindow) return;
                _firstFrame = root.IsLaidOut;
                EnsureChatVisible();
            })));
            _status = root.FindViewById(ResourceConstant.Id.portal_status)!;
            _message = root.FindViewById<TextView>(ResourceConstant.Id.portal_message)!;
            _wait = root.FindViewById(ResourceConstant.Id.portal_wait)!;
            if (saved?.GetBoolean("portalWasOpen") == true)
            {
                Hint(RecycledNotice);
                _recovery.MarkRecycled();
            }
            if (!_bridge.BrowserSelected) RenderChatRoot(false);
            return root;
        }

        private void Hint(string text)
        {
            if (Context is { } context) Toast.MakeText(context, text, ToastLength.Long)?.Show();
        }

        private void SyncImmersiveChrome(bool ready)
        {
            (Activity as MainActivity)?.SetImmersiveWebReady(ready);
        }

        private void Status(string text, bool waiting = false)
        {
            SyncImmersiveChrome(false);
            if (_recovery.RecycledDraftNoticePending && !text.Contains(RecycledNotice, StringComparison.Ordinal))
                text += RecycledNotice;
            _status.Visibility = ViewStates.Visible;
            _wait.Visibility = waiting ? ViewStates.Visible : ViewStates.Gone;
            if (_message.Text != text) _message.Text = text;
        }

        // Native lists and their adapters are not needed until the user actually selects native mode.
        private bool RenderChatRoot(bool web)
        {
            if (_chatRoot is not { } root) return true;
            if (!web)
            {
                SyncImmersiveChrome(false);
                ReleaseChat("mode");
                _status.Visibility = ViewStates.Gone;
                if (_nativeChats == null)
                {
                    _nativeChats = CreateNativeChats(LayoutInflater.From(RequireContext())!, root);
                    root.AddView(_nativeChats);
                }
                _nativeChats.Visibility = ViewStates.Visible;
                return false;
            }
            if (_nativeChats != null) _nativeChats.Visibility = ViewStates.Gone;
            if (RetainSurface()) return true;
            EnsureChatVisible();
            return true;
        }

        internal void EnsureChatVisible()
        {
            if (_queued || _surface != null || !_started || !IsResumed || IsHidden ||
                _chatRoot is not { } root || !_bridge.BrowserSelected) return;
            // Coalesce status changes and leave the current layout transaction before allocating the engine.
            _queued = true;
            root.Post(() =>
            {
                if (!ReferenceEquals(root, _chatRoot)) return;
                _queued = false;
                if (_surface != null || !_started || !IsResumed || IsHidden || !_bridge.BrowserSelected) return;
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
                    // Prepare one blank engine during a real startup. No ticket, URL or network request yet.
                    if (_firstFrame && !_prepareAttempted && _bridge.Runtime.HostOwnsProcesses)
                    {
                        _prepareAttempted = true;
                        try
                        {
                            if (!_bridge.CanPrepareBlankEngine()) return;
                            // Let Android measure and attach the empty engine behind the status layer.
                            _prepared = Surface.Create(RequireContext());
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
            if (_failed == (host, key)) return; // No retry loop on renderer or authentication failure.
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
            old?.Close(reason);
        }

        private void UpdateDiagnosticVisibility(bool hidden)
        {
            if (hidden) DropPrepared();
            if (_surface is not { } page) return;
            if (RetainSurface() && hidden != _paused)
            {
                _paused = hidden;
                if (hidden) page.Page.OnPause();
                else page.Page.OnResume();
            }
        }

        public override void OnResume()
        {
            base.OnResume();
            UpdateDiagnosticVisibility(IsHidden);
            EnsureChatVisible();
        }

        public override void OnPause()
        {
            UpdateDiagnosticVisibility(true);
            base.OnPause();
        }

        public override void OnSaveInstanceState(Bundle outState)
        {
            if (_surface != null) outState.PutBoolean("portalWasOpen", true);
            base.OnSaveInstanceState(outState);
        }

        public override void OnDestroyView()
        {
            ReleaseChat("view");
            _queued = false;
            _chatRoot = null;
            _nativeChats = null;
            _status = _message = null!;
            _wait = null!;
            base.OnDestroyView();
        }

        public override void OnLowMemory()
        {
            DropPrepared();
            if (_surface != null && IsHidden)
            {
                _recovery.MarkRecycled();
                DestroySurface("memory");
            }
            base.OnLowMemory();
        }

        public bool OnBack()
        {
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

        private sealed partial class Surface(ChatsFragment owner, DshHost host, LoopbackPortalProxy proxy, WebGeneration key)
        {
            private static long _sequence;
            private readonly long _id = Interlocked.Increment(ref _sequence);
            private readonly DshHost _host = host;
            private bool _held;
            private readonly HashSet<string> _signals = [];
            private readonly ChatsFragment _owner = owner;
            private readonly LoopbackPortalProxy _proxy = proxy;
            private readonly WebGeneration _key = key;
            private readonly CancellationTokenSource _lifetime = new();
            private int _port;
            private string? _ticket;
            private bool _landed;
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

            public static AView Create(Context context)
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
                    settings.SetSupportMultipleWindows(true); // intercept target=_blank and reject
                    settings.SetGeolocationEnabled(false);
                    settings.SafeBrowsingEnabled = true;
                    settings.MediaPlaybackRequiresUserGesture = true;
                    settings.DomStorageEnabled = true;
                    settings.UseWideViewPort = true;
                    settings.LoadWithOverviewMode = false;
                    settings.JavaScriptEnabled = true;
                    CookieManager.Instance?.SetAcceptThirdPartyCookies(page, false);
                    return page;
                }
                catch { page.Destroy(); throw; }
            }

            public void Open(FrameLayout root)
            {
                var ticket = _proxy.TryIssueLaunchUri() ?? throw new InvalidOperationException();
                _port = ticket.Port;
                _ticket = ticket.AbsoluteUri;
                if (!Allows(_ticket, PortalRequestKind.Launch)) throw new InvalidOperationException();
                Page = _owner._prepared ?? Create(_owner.RequireContext());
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
                    if (scope._landed)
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
                    scope._owner.SyncImmersiveChrome(scope.IsImmersiveReady);
                    scope.Mark("commit");
                }

                public override void OnPageFinished(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate) || scope._landed ||
                        scope._owner._bridge.Runtime.Host?.Web.Authenticated != true) return;
                    scope._ticket = null;
                    scope._landed = true;
                    scope._owner._status.Visibility = ViewStates.Gone;
                    scope._owner.SyncImmersiveChrome(scope.IsImmersiveReady);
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
                    // Never emit console text, URLs, account data or script arguments.
                    var text = message?.Message() ?? "";
                    // Untrusted diagnostic hints only. No signal can authorize or drive an action.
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
                    // 绝不创建第二窗口或放行 window.open() 任意弹窗。
                    var currentKey = scope._owner._bridge.Runtime.Host?.Web.Key ?? default;
                    if (gesture && !dialog && view?.GetHitTestResult() is { } hit &&
                        hit.Type is HitTestResult.SrcAnchorType or HitTestResult.SrcImageAnchorType &&
                        !string.IsNullOrEmpty(hit.Extra))
                    {
                        var linkDecision = PortalExportPolicy.ClassifyNavigationOrDownload(
                            hit.Extra, scope._port, scope._key, currentKey, hasUserGesture: true, isNewWindow: false);
                        if (linkDecision.Category == PortalNavigationOrDownloadCategory.ExternalHttpConfirm)
                        {
                            scope.ConfirmLink(hit.Extra, hasUserGesture: true);
                            return false;
                        }
                    }

                    var decision = PortalExportPolicy.ClassifyNavigationOrDownload(
                        null, scope._port, scope._key, currentKey, gesture, isNewWindow: true);
                    scope._owner.Hint(decision.RejectionHint ?? "诊断页面不支持新窗口。");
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
