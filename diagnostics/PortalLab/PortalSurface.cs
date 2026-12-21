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
using DshMobile.Runtime.Hosting;
using AView = Android.Webkit.WebView;

namespace DshMobile.App.Bridge
{
    public sealed partial class BridgeHost
    {
        private readonly Lock _diagnosticGate = new();
        private LoopbackPortalProxy? _diagnosticPortal;

        internal LoopbackPortalProxy? BeginDiagnosticPortal(WebGeneration key, bool accelerate)
        {
            var host = Runtime.Host;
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
                            $"portal-lab transfer={kind} elapsed_ms={ms}")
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
        private Surface? _surface;
        private FrameLayout? _chatRoot;
        private View? _nativeChats;
        private View _status = null!;
        private TextView _message = null!;
        private View _wait = null!;
        private WebGeneration? _failed;
        private AView? _prepared;
        private bool _prepareAttempted;
        private bool _queued;
        private bool _paused;

        private View CreateChatRoot(LayoutInflater inflater, ViewGroup? container, Bundle? saved)
        {
            var root = (FrameLayout)inflater.Inflate(ResourceConstant.Layout.portal_panel, container, false)!;
            _chatRoot = root;
            _status = root.FindViewById(ResourceConstant.Id.portal_status)!;
            _message = root.FindViewById<TextView>(ResourceConstant.Id.portal_message)!;
            _wait = root.FindViewById(ResourceConstant.Id.portal_wait)!;
            if (saved?.GetBoolean("portalWasOpen") == true)
                Hint("对话页面已回收，未提交的草稿未恢复。");
            if (!_bridge.BrowserSelected) RenderChatRoot(false);
            return root;
        }

        private void Hint(string text)
        {
            if (Context is { } context) Toast.MakeText(context, text, ToastLength.Long)?.Show();
        }

        private void Status(string text, bool waiting = false)
        {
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
                ReleaseChat();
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
            if (_surface is { Current: true }) return true;
            DestroySurface();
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
                    if (!_prepareAttempted && _bridge.Runtime.HostOwnsProcesses)
                    {
                        _prepareAttempted = true;
                        try { _prepared = Surface.Create(RequireContext()); }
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
            if (_failed == key) return; // No retry loop on renderer or authentication failure.
            if (_bridge.IsBusy) { Status("正在连接本机 DSH…", true); return; }
            LoopbackPortalProxy? proxy = null;
            try
            {
                proxy = _bridge.BeginDiagnosticPortal(key, accelerate: false);
                if (proxy == null)
                {
                    DropPrepared();
                    Status("请先关闭外部浏览器中的 DSH 标签页并结束传输，再切回对话。");
                    return;
                }
                Status("正在加载对话…", true);
                _surface = new Surface(this, proxy, key);
                _paused = false;
                _surface.Open(root);
            }
            catch (Exception)
            {
                if (proxy != null) _bridge.CloseDiagnosticPortal(proxy);
                Failed(key, "无法加载官方对话，请在设置中重新加载或使用浏览器。");
            }
        }

        private void Failed(WebGeneration key, string message)
        {
            _failed = key;
            DestroySurface();
            DropPrepared();
            Status(message);
        }

        private void DropPrepared()
        {
            var page = _prepared;
            _prepared = null;
            page?.Destroy();
        }

        internal void ReleaseChat()
        {
            _failed = null;
            _prepareAttempted = false;
            DestroySurface();
            DropPrepared();
        }

        private void DestroySurface()
        {
            var old = _surface;
            _surface = null;
            old?.Close();
        }

        private void UpdateDiagnosticVisibility(bool hidden)
        {
            if (hidden) DropPrepared();
            if (_surface is not { } page) return;
            if (!page.Current) DestroySurface();
            else if (hidden != _paused)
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
            ReleaseChat();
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
            if (_surface != null && IsHidden) DestroySurface();
            base.OnLowMemory();
        }

        public bool OnBack()
        {
            if (_surface is not { } page) return false;
            if (page.Current && page.Page.CanGoBack() && page.Page.CopyBackForwardList() is { } history &&
                history.CurrentIndex > 0 &&
                page.Allows(history.GetItemAtIndex(history.CurrentIndex - 1)?.Url, PortalRequestKind.Navigate))
                page.Page.GoBack();
            else return false;
            return true;
        }

        private sealed partial class Surface(ChatsFragment owner, LoopbackPortalProxy proxy, WebGeneration key)
        {
            private readonly ChatsFragment _owner = owner;
            private readonly LoopbackPortalProxy _proxy = proxy;
            private readonly WebGeneration _key = key;
            private readonly CancellationTokenSource _lifetime = new();
            private int _port;
            private string? _ticket;
            private bool _landed;
            private bool _rendererGone;
            private readonly long _startedAt = Android.OS.SystemClock.ElapsedRealtime();
            private void Mark(string stage)
            {
                if (!Current) return;
                var elapsed = Android.OS.SystemClock.ElapsedRealtime() - _startedAt;
                Android.Util.Log.Info("DshMobile", $"portal-lab stage={stage} elapsed_ms={elapsed} width={Page.Width} height={Page.Height}");
            }
            public AView Page { get; private set; } = null!;
            public bool Current => ReferenceEquals(_owner._surface, this) &&
                _owner._bridge.OwnsDiagnosticPortal(_proxy) &&
                _owner._bridge.Runtime.Host is { WebPrimary: true, Web.CanIssue: true } live &&
                live.Web.Key == _key && !CsRemoteConnection.Current;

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
                    CookieManager.Instance!.SetAcceptThirdPartyCookies(page, false);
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
                root.AddView(Page, 0, new FrameLayout.LayoutParams(-1, -1));
                Page.LayoutChange += (_, e) =>
                {
                    if (e.Right != e.OldRight || e.Bottom != e.OldBottom) Mark("layout");
                };
                Mark("navigate");
                Page.LoadUrl(_ticket);
                Page.PostDelayed(() =>
                {
                    if (Current && !_landed) Fail("网页加载超时。请检查服务，或改用浏览器。");
                }, 25000);
            }


            public void Close()
            {
                _lifetime.Cancel();
                CancelFiles();
                _owner._bridge.CloseDiagnosticPortal(_proxy);
                if (Page != null)
                {
                    (Page.Parent as ViewGroup)?.RemoveView(Page);
                    if (!_rendererGone) Page.StopLoading();
                    Page.Destroy();
                    WebStorage.Instance?.DeleteOrigin($"http://127.0.0.1:{_port}");
                    CookieManager.Instance?.SetCookie($"http://127.0.0.1:{_port}/",
                        "__dshmobile_portal=; Max-Age=0; Path=/; HttpOnly; SameSite=Strict");
                }
                _lifetime.Dispose();
            }

            private void Fail(string message)
            {
                if (!ReferenceEquals(_owner._surface, this)) return;
                _owner.Failed(_key, message);
            }

            private sealed class Client(Surface scope) : WebViewClient
            {
                public override void OnPageStarted(AView? view, string? url, Android.Graphics.Bitmap? icon)
                {
                    if (scope._landed) scope.Fail("原页面已离开。请重新打开，以免把文件交给其他页面。");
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
                    if (raw != null && !request.IsRedirect && request.HasGesture)
                        scope.ConfirmLink(raw);
                    return true;
                }

                public override void OnPageCommitVisible(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate)) return;
                    scope._owner._status.Visibility = ViewStates.Gone;
                    scope.Mark("commit");
                }

                public override void OnPageFinished(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate) || scope._landed ||
                        scope._owner._bridge.Runtime.Host?.Web.Authenticated != true) return;
                    scope._ticket = null;
                    scope._landed = true;
                    scope._owner._status.Visibility = ViewStates.Gone;
                    scope.Mark("document");
                    view?.ClearHistory();
                }

                public override void OnReceivedSslError(AView? view, SslErrorHandler? handler, Android.Net.Http.SslError? error)
                    => handler?.Cancel();

                public override void OnReceivedError(AView? view, IWebResourceRequest? request, WebResourceError? error)
                {
                    if (request?.IsForMainFrame == true) scope.Fail("网页连接失败。请返回运行管理检查服务。");
                }

                public override void OnReceivedHttpError(AView? view, IWebResourceRequest? request, WebResourceResponse? error)
                {
                    if (request?.IsForMainFrame == true) scope.Fail("网页认证或加载失败，请重新打开。");
                }

                public override bool OnRenderProcessGone(AView? view, RenderProcessGoneDetail? detail)
                {
                    scope._rendererGone = true;
                    scope.Fail("网页进程已退出。未提交的草稿未恢复，请重新打开。");
                    return true;
                }
            }

            private sealed class Chrome(Surface scope) : WebChromeClient
            {
                public override bool OnConsoleMessage(ConsoleMessage? message)
                {
                    // Never emit console text, URLs, account data or script arguments.
                    var text = message?.Message() ?? "";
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
                    scope._owner.Hint("诊断页面不支持新窗口。");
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
