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
using DshMobile.Runtime.Hosting;
using Google.Android.Material.AppBar;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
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

        private void ConfigureDiagnosticEntry(MaterialToolbar toolbar, Bundle? saved)
        {
            if (saved?.GetBoolean("portalWasOpen") == true) Hint("网页已回收，请重新打开。未提交的草稿未恢复。");
        }

        internal void ConfirmDiagnostic()
        {
            if (_surface != null || IsHidden || !IsResumed) return;
            if (!_bridge.BrowserSelected || !_bridge.CanOpenLocalWebUiPortal)
            {
                Hint("本机服务尚未就绪，请稍后再试。");
                return;
            }
            new MaterialAlertDialogBuilder(RequireContext())
                .SetTitle("在当前标签页打开官方 DSH？")!
                    .SetMessage("先保存浏览器草稿、结束任务并关闭浏览器标签页。打开后将撤销旧网页访问。请只使用可信的本机插件，官方组件需要执行动态表达式。关闭或回收页面后未提交的草稿不会恢复。")!
                .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
                .SetNeutralButton("静态资源加速", (_, _) => OpenDiagnostic(true))!
                .SetPositiveButton("打开", (_, _) => OpenDiagnostic(false)).Show();
        }

        private void Hint(string text)
        {
            if (Context is { } context) Toast.MakeText(context, text, ToastLength.Long)?.Show();
        }

        private void OpenDiagnostic(bool accelerate)
        {
            if (_surface != null || !IsResumed || IsHidden || View is not ViewGroup root ||
                _bridge.Runtime.Host is not { WebPrimary: true } host) return;
            var key = host.Web.Key;
            LoopbackPortalProxy? proxy = null;
            try
            {
                if (AView.CurrentWebViewPackage == null) { Hint("系统网页引擎不可用，请使用浏览器。"); return; }
                proxy = _bridge.BeginDiagnosticPortal(key, accelerate);
                if (proxy == null)
                {
                    Hint("请先关闭浏览器标签页，断开远程连接并结束传输，确认本机服务就绪。");
                    return;
                }
                _surface = new Surface(this, proxy, key);
                _surface.Open(root);
            }
            catch (Exception)
            {
                if (proxy != null) _bridge.CloseDiagnosticPortal(proxy);
                DestroySurface();
                Hint("网页初始化失败。请用浏览器重试，或进入运行管理。");
            }
        }

        private void DestroySurface()
        {
            var old = _surface;
            _surface = null;
            old?.Close();
        }

        private void CheckDiagnosticPortal(bool web)
        {
            if (_surface is { } page && (!web || !page.Current)) DestroySurface();
        }

        private void UpdateDiagnosticVisibility(bool hidden)
        {
            if (_surface is not { } page) return;
            if (!page.Current) DestroySurface();
            else if (hidden) page.Page.OnPause();
            else page.Page.OnResume();
        }

        public override void OnSaveInstanceState(Bundle outState)
        {
            if (_surface != null) outState.PutBoolean("portalWasOpen", true);
            base.OnSaveInstanceState(outState);
        }

        public override void OnDestroyView()
        {
            DestroySurface();
            base.OnDestroyView();
        }

        public override void OnLowMemory()
        {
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
            else page.ConfirmClose();
            return true;
        }

        private sealed partial class Surface(ChatsFragment owner, LoopbackPortalProxy proxy, WebGeneration key)
        {
            private readonly ChatsFragment _owner = owner;
            private readonly LoopbackPortalProxy _proxy = proxy;
            private readonly WebGeneration _key = key;
            private readonly CancellationTokenSource _lifetime = new();
            private LinearLayout? _panel;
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

            private static AView Create(Context context)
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
                    settings.JavaScriptEnabled = true;
                    CookieManager.Instance!.SetAcceptThirdPartyCookies(page, false);
                    return page;
                }
                catch { page.Destroy(); throw; }
            }

            public void Open(ViewGroup root)
            {
                var ticket = _proxy.TryIssueLaunchUri() ?? throw new InvalidOperationException();
                _port = ticket.Port;
                _ticket = ticket.AbsoluteUri;
                if (!Allows(_ticket, PortalRequestKind.Launch)) throw new InvalidOperationException();
                var context = _owner.RequireContext();
                Page = Create(context);
                Page.SetWebViewClient(new Client(this));
                Page.SetWebChromeClient(new Chrome(this));
                Page.SetDownloadListener(new Downloads(this));
                _panel = (LinearLayout)LayoutInflater.From(context)!.Inflate(ResourceConstant.Layout.portal_panel, root, false)!;
                var close = _panel.FindViewById<MaterialButton>(ResourceConstant.Id.portal_panel_close)!;
                close.Click += (_, _) => ConfirmClose();
                _panel.AddView(Page, new LinearLayout.LayoutParams(-1, 0, 1f));
                Page.LayoutChange += (_, e) =>
                {
                    if (e.Right != e.OldRight || e.Bottom != e.OldBottom) Mark("layout");
                };
                for (var i = 0; i < root.ChildCount; i++) root.GetChildAt(i)!.Visibility = ViewStates.Gone;
                root.AddView(_panel);
                Mark("navigate");
                Page.LoadUrl(_ticket);
                Page.PostDelayed(() =>
                {
                    if (Current && !_landed) Fail("网页加载超时。请检查服务，或改用浏览器。");
                }, 25000);
            }

            public void ConfirmClose()
            {
                if (!Current) { if (ReferenceEquals(_owner._surface, this)) _owner.DestroySurface(); return; }
                new MaterialAlertDialogBuilder(_owner.RequireContext()).SetTitle("关闭官方页面？")!
                    .SetMessage("未提交的草稿将丢失。DSH 继续运行，可从原生入口重新打开或停止。")!
                    .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
                    .SetPositiveButton("关闭", (_, _) =>
                    {
                        if (ReferenceEquals(_owner._surface, this)) _owner.DestroySurface();
                    }).Show();
            }

            public void Close()
            {
                _lifetime.Cancel();
                CancelFiles();
                _owner._bridge.CloseDiagnosticPortal(_proxy);
                if (_panel?.Parent is ViewGroup root)
                {
                    root.RemoveView(_panel);
                    for (var i = 0; i < root.ChildCount; i++) root.GetChildAt(i)!.Visibility = ViewStates.Visible;
                }
                if (Page != null)
                {
                    _panel?.RemoveView(Page);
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
                _owner.DestroySurface();
                _owner.Hint(message);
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
                    if (scope.Current && scope.Allows(url, PortalRequestKind.Navigate)) scope.Mark("commit");
                }

                public override void OnPageFinished(AView? view, string? url)
                {
                    if (!scope.Allows(url, PortalRequestKind.Navigate) || scope._landed ||
                        scope._owner._bridge.Runtime.Host?.Web.Authenticated != true) return;
                    scope._ticket = null;
                    scope._landed = true;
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
