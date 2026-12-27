#region

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

#endregion

namespace DshMobile.Runtime.Tests.Quality;

/// <summary>
///     ADR-0055 永久 CI 门禁：
///     全仓源码中仅允许受限 Portal 白名单（PortalSurface.cs / PortalFiles.cs）持有原生 WebView 容器；
///     其余源码、布局 XML、Manifest、项目依赖与 APK 产物中禁止业务 WebView、危险桥接及已移除的 WebUI 宿主栈。
/// </summary>
public sealed partial class NoBusinessWebViewGateTests
{
    public const string VerifyApkPathEnvVar = "DSHM_VERIFY_APK_PATH";

    private const string PortalSnapshotProviderAttribute =
        "[ContentProvider([\"${applicationId}.portal.snapshot\"], Exported = false, GrantUriPermissions = false)]";

    /// <summary>全仓（含 Portal/）永久禁止出现的旧 WebUI 宿主栈与危险桥接 API。</summary>
    private static readonly string[] GlobalForbiddenCodeTokens =
    [
        "AddJavascriptInterface",
        "EvaluateJavascript",
        "DshWebActivity",
        "CSharpWebUiController",
        "activity_web",
        "WebUiPolicy",
        "DshOriginPolicy",
        "WaitingForWebUi",
        "HomeAction.OpenDsh",
        "HomeFragment",
        "fragment_home",
        "home_open_native_chat",
        "nav_home",
        "Xamarin.AndroidX.WebKit"
    ];

    /// <summary>除受限门户目录以外，其余所有 <c>src/**/*.cs</c> 禁止出现的 WebView 类型绑定。</summary>
    private static readonly string[] NonPortalForbiddenCodeTokens =
    [
        "Android.Webkit.WebView",
        "WebViewClient",
        "WebChromeClient"
    ];

    /// <summary>受限门户源码中额外禁止的未授权 WebView 辅助类型。</summary>
    private static readonly string[] PortalForbiddenHelperTokens =
    [
        "EmbeddedWebViewHelper"
    ];

    /// <summary>受限门户必须锁定生效的全部 8 项 WebView 安全设置。</summary>
    private static readonly string[] RequiredRestrictedPortalTokens =
    [
        "SetWebContentsDebuggingEnabled(false)",
        "SetAcceptThirdPartyCookies(page,false)",
        "AllowFileAccess=false",
        "AllowContentAccess=false",
        "AllowFileAccessFromFileURLs=false",
        "AllowUniversalAccessFromFileURLs=false",
        "MixedContentMode=MixedContentHandling.NeverAllow",
        "JavaScriptCanOpenWindowsAutomatically=false"
    ];

    private static readonly string[] ForbiddenXmlTokens =
    [
        "<WebView",
        "android.webkit.WebView",
        "DshWebActivity",
        "activity_web",
        "home_open_native_chat",
        "nav_home"
    ];

    private static readonly string[] ForbiddenApkPathTokens =
    [
        "activity_web",
        "fragment_home",
        "dshwebactivity",
        "webview",
        "webkit"
    ];

    /// <summary>APK 二进制资源允许正常的 portal_panel / PortalSnapshotProvider / .portal.snapshot。</summary>
    private static readonly string[] ForbiddenApkBinaryResourceTokens =
    [
        "DshWebActivity",
        "CSharpWebUiController",
        "activity_web",
        "WebUiPolicy",
        "DshOriginPolicy",
        "HomeFragment",
        "fragment_home",
        "WaitingForWebUi",
        "home_open_native_chat",
        "nav_home",
        "Xamarin.AndroidX.WebKit",
        "<WebView",
        "android.webkit.WebView"
    ];

    /// <summary>
    ///     APK DEX 字符串扫描：保留对业务桥接与旧宿主栈的拦截；
    ///     放行真实 APK 编译必然包含的合法类型与平台绑定调用字符串。
    /// </summary>
    private static readonly string[] ForbiddenApkDexTokens =
    [
        "addJavascriptInterface",
        "evaluateJavascript",
        "DshWebActivity",
        "CSharpWebUiController",
        "activity_web",
        "WebUiPolicy",
        "DshOriginPolicy",
        "HomeFragment",
        "fragment_home",
        "WaitingForWebUi",
        "HomeAction.OpenDsh",
        "Xamarin.AndroidX.WebKit"
    ];

    [GeneratedRegex(@"<!--[\s\S]*?-->", RegexOptions.Compiled)]
    private static partial Regex XmlCommentRegex();

    [Fact]
    public void InlineChat_AutomaticEntryNeverStartsTheServiceOrOpensABrowser()
    {
        var repo = RepoLocator.FindRepoRoot();
        var androidRoot = Path.Combine(repo, "src", "DshMobile.Android");
        var layout = File.ReadAllText(Path.Combine(androidRoot, "Resources", "layout", "portal_panel.xml"));
        var activityMainLayout = File.ReadAllText(Path.Combine(androidRoot, "Resources", "layout", "activity_main.xml"));
        var launchOverlayLayout = File.ReadAllText(Path.Combine(androidRoot, "Resources", "layout", "view_launch_overlay.xml"));
        var surface = File.ReadAllText(Path.Combine(androidRoot, "Portal", "PortalSurface.cs"));
        var mainActivity = File.ReadAllText(Path.Combine(androidRoot, "MainActivity.cs"));
        var project = File.ReadAllText(Path.Combine(androidRoot, "DshMobile.Android.csproj"));

        Assert.DoesNotContain("portal_panel_close", layout);
        Assert.DoesNotContain("MaterialButton", layout);
        Assert.DoesNotContain("<WebView", layout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<android.webkit.WebView", layout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<WebView", activityMainLayout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<android.webkit.WebView", activityMainLayout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<WebView", launchOverlayLayout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<android.webkit.WebView", launchOverlayLayout, StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain("ConfirmDiagnostic", surface);
        Assert.DoesNotContain("ConfirmClose", surface);
        Assert.DoesNotContain("RunStartAsync", surface);
        Assert.Contains("InitPortalHost(_portalHost, savedInstanceState);", mainActivity);
        Assert.Contains("if (HandleDocument(requestCode, (Result)resultCode, data)) return;", mainActivity);
        Assert.Contains("if (owner.OnPortalBack())", mainActivity);

        // 生命周期关键分支必须保留，确保自动入口不会启动服务或打开外部浏览器。
        Assert.Contains("if (RetainSurface()) return true;", surface);
        var retain = mainActivity.IndexOf("RetainSurface()) return;", StringComparison.Ordinal);
        var reconcile = mainActivity.IndexOf("_portalEntry.Reconcile(", StringComparison.Ordinal);
        Assert.True(retain >= 0 && retain < reconcile, "Check the mounted page before dropping a launch request.");
        Assert.Contains("if (!page.IsHeld && _immersiveWebReady != page.IsImmersiveReady)", surface);
        Assert.Contains("_paused = false;\n            old?.Close(reason);", surface.ReplaceLineEndings("\n"));
        Assert.Contains("ReferenceEquals(bridge.Runtime.Host, _host)", surface);
        Assert.Contains("_host.Web.PageState(_key, _landed)", surface);
        Assert.Contains("_host.Web.Key == _key && _owner._bridge.CanOpenLocalWebUiPortal", surface);
        Assert.Contains("!_portalStarted || !_portalResumed", surface);
        Assert.Contains("!_bridge.CanOpenLocalWebUiPortal", surface);
        Assert.Contains("if (_failed == (host, key)) return;", surface);
        Assert.Contains("root.AddView(Page, 0, new FrameLayout.LayoutParams(-1, -1))", surface);
        Assert.Contains("EnsureChatVisible();", surface);
        Assert.Contains("!Current() || !BrowserSelected", surface);
        Assert.Contains("CloseDiagnosticPortal(_proxy)", surface);

        // 旧 PortalLab 的隔离构建开关与依赖已废弃，项目文件不得再引用。
        foreach (var removed in new[]
                 {
                     "Xamarin.AndroidX.WebKit",
                     "DshPortalLab",
                     "DSH_PORTAL_LAB",
                     "diagnostics/PortalLab",
                     "CheckPortalLab",
                     "_PortalLabAllowed"
                 })
            Assert.DoesNotContain(removed, project, StringComparison.Ordinal);
    }

    [Fact]
    public void RestrictedPortal_IsTheOnlyWebViewFactory()
    {
        var root = RepoLocator.FindRepoRoot();
        var androidRoot = Path.Combine(root, "src", "DshMobile.Android");
        var portalDirectory = Path.Combine(androidRoot, "Portal");
        var project = File.ReadAllText(Path.Combine(androidRoot, "DshMobile.Android.csproj"));

        // 旧 PortalLab 的隔离构建开关与依赖已废弃，项目文件不得再引用。
        foreach (var removed in new[]
                 {
                     "Xamarin.AndroidX.WebKit",
                     "DshPortalLab",
                     "DSH_PORTAL_LAB",
                     "diagnostics/PortalLab",
                     "CheckPortalLab",
                     "_PortalLabAllowed"
                 })
            Assert.DoesNotContain(removed, project, StringComparison.Ordinal);

        // 受限门户目录只允许存在 PortalSurface.cs 与 PortalFiles.cs 两个源码文件。
        var sources = Directory.GetFiles(portalDirectory, "*.cs", SearchOption.AllDirectories)
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(2, sources.Length);
        Assert.Equal
        (
         new[] { "PortalFiles.cs", "PortalSurface.cs" },
         sources.Select(file => Path.GetFileName(file)!).OrderBy(name => name, StringComparer.Ordinal).ToArray()
        );

        // 迁正后的受限门户源码不再携带 PortalLab 的调试条件编译开关。
        foreach (var file in sources)
            Assert.DoesNotContain("#if !DEBUG || !DSH_PORTAL_LAB", File.ReadAllText(file), StringComparison.Ordinal);

        var surfaceSource = File.ReadAllText(Path.Combine(portalDirectory, "PortalSurface.cs"));
        var filesSource = File.ReadAllText(Path.Combine(portalDirectory, "PortalFiles.cs"));
        var combinedSource = surfaceSource + "\n" + filesSource;
        var layout = File.ReadAllText(Path.Combine(androidRoot, "Resources", "layout", "portal_panel.xml"));

        // 受限 Snapshot ContentProvider 必须声明为不导出且不授予 URI 权限。
        Assert.Contains(PortalSnapshotProviderAttribute, filesSource);
        Assert.Contains("public sealed class PortalSnapshotProvider : ContentProvider", filesSource);

        Assert.DoesNotContain("<WebView", layout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<android.webkit.WebView", layout, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("portal_panel_close", layout);
        Assert.DoesNotContain("MaterialButton", layout);
        Assert.Empty(FindXmlViolations(layout));
        Assert.True(ValidRestrictedPortal(combinedSource, layout));

        // 任意安全设置破坏或旧宿主类残留都必须被受限门户校验拦截。
        foreach (var defect in new[]
                 {
                     "new AView(context)",
                     "new WebView(context)",
                     "new Android.Webkit.WebView(context)",
                     "AddJavascriptInterface(x)",
                     "EvaluateJavascript(js)",
                     "DshWebActivity",
                     "CSharpWebUiController",
                     "EmbeddedWebViewHelper",
                     "SetWebContentsDebuggingEnabled(true)",
                     "AllowFileAccess = true",
                     "AllowContentAccess = true",
                     "AllowFileAccessFromFileURLs = true",
                     "AllowUniversalAccessFromFileURLs = true",
                     "SetAcceptThirdPartyCookies(page, true)",
                     "MixedContentMode = MixedContentHandling.AlwaysAllow",
                     "JavaScriptCanOpenWindowsAutomatically = true"
                 })
        {
            Assert.False(ValidRestrictedPortal(combinedSource + "\n" + defect, layout), defect);
            Assert.NotEmpty(FindPortalSourceViolations(combinedSource + "\n" + defect));
        }

        Assert.False(ValidRestrictedPortal(combinedSource, layout + "<android.webkit.WebView/>"));
        Assert.False(ValidRestrictedPortal(combinedSource, layout + "<WebView/>"));
        Assert.False(ValidRestrictedPortal(combinedSource, layout + "<Button android:id=\"@+id/portal_panel_close\"/>"));
        Assert.False(ValidRestrictedPortal(combinedSource, layout + "<com.google.android.material.button.MaterialButton/>"));
    }

    private static bool ValidRestrictedPortal(string source, string layout)
    {
        var codeOnly = StripCSharpComments(source);
        var compact = Compact(codeOnly);
        var xml = XmlCommentRegex().Replace(layout, string.Empty);
        var validLayout =
            !xml.Contains("<WebView", StringComparison.OrdinalIgnoreCase) &&
            !xml.Contains("<android.webkit.WebView", StringComparison.OrdinalIgnoreCase) &&
            !xml.Contains("portal_panel_close", StringComparison.Ordinal) &&
            !xml.Contains("MaterialButton", StringComparison.Ordinal) &&
            FindXmlViolations(layout).Count == 0;
        if (!validLayout) return false;
        if (FindPortalSourceViolations(source).Count != 0) return false;
        if (CountWebViewConstructors(codeOnly) != 1) return false;
        if (!compact.Contains("newAView(context)", StringComparison.Ordinal)) return false;
        foreach (var token in RequiredRestrictedPortalTokens)
            if (!compact.Contains(token, StringComparison.Ordinal))
                return false;
        return true;
    }

    private static int CountWebViewConstructors(string codeWithoutComments)
        => Regex.Matches
        (
         Compact(codeWithoutComments),
         @"new(?:AView|(?:Android\.Webkit\.)?WebView)\("
        ).Count;

    private static string Compact(string value) => string.Concat(value.Where(c => !char.IsWhiteSpace(c)));

    internal static IReadOnlyList<string> FindSourceViolations(string rawSource)
    {
        var violations = new List<string>();
        var codeOnly = StripCSharpComments(rawSource);

        // 全仓（含 Portal/）永久禁止的旧宿主栈与危险桥接 API。
        foreach (var token in GlobalForbiddenCodeTokens)
            if (codeOnly.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"source contains forbidden token '{token}'");

        // 非 Portal 源码禁止引用的 WebView 类型绑定。
        foreach (var token in NonPortalForbiddenCodeTokens)
            if (codeOnly.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"source contains forbidden token '{token}'");

        if (codeOnly.Contains("SetWebContentsDebuggingEnabled", StringComparison.OrdinalIgnoreCase))
            violations.Add("source contains forbidden toggle 'SetWebContentsDebuggingEnabled'");

        if (Regex.IsMatch(codeOnly, @"\bnew\s+AView\s*\("))
            violations.Add("source contains forbidden WebView constructor 'AView'");

        // 仅剥离注释后检查裸 WebView 类名，允许注释中出现「绝不内嵌 WebView」等说明文字。
        if (codeOnly.Contains("WebView", StringComparison.Ordinal))
            violations.Add("source contains forbidden bare token 'WebView'");

        // CookieManager / WebStorage / WebSettings 等 WebView 配置 API 一律禁止。
        foreach (var forbidden in new[] { "CookieManager", "WebStorage", "WebSettings" })
            if (codeOnly.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                violations.Add($"source contains forbidden 'Android.Webkit' API '{forbidden}'");

        // 若文件引入了 Android.Webkit，只允许用于 MimeTypeMap（SAF/Direct 媒体类型解析）。
        if (codeOnly.Contains("Android.Webkit", StringComparison.Ordinal) &&
            !codeOnly.Contains("MimeTypeMap", StringComparison.Ordinal))
            violations.Add("source uses 'Android.Webkit' without 'MimeTypeMap'");

        return violations;
    }

    /// <summary>
    ///     Portal/ 源码仅允许受限原生 WebView 绑定，仍严格禁止 JS 桥、脚本求值、调试开关、
    ///     放宽文件/内容访问、第三方 Cookie、弱化混合内容策略、允许脚本弹窗与旧宿主栈类名。
    /// </summary>
    internal static IReadOnlyList<string> FindPortalSourceViolations(string rawSource)
    {
        var violations = new List<string>();
        var codeOnly = StripCSharpComments(rawSource);

        foreach (var token in GlobalForbiddenCodeTokens)
            if (codeOnly.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"portal source contains forbidden token '{token}'");

        foreach (var token in PortalForbiddenHelperTokens)
            if (codeOnly.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"portal source contains forbidden helper '{token}'");

        if (Regex.IsMatch(codeOnly, @"SetWebContentsDebuggingEnabled\s*\((?!\s*false\s*\))", RegexOptions.IgnoreCase))
            violations.Add("portal source enables 'SetWebContentsDebuggingEnabled'");

        foreach (var property in new[] { "AllowFileAccess", "AllowContentAccess", "AllowFileAccessFromFileURLs", "AllowUniversalAccessFromFileURLs" })
            if (Regex.IsMatch(codeOnly, property + @"\s*=\s*true\b", RegexOptions.IgnoreCase))
                violations.Add($"portal source enables '{property}'");

        if (Regex.IsMatch(codeOnly, @"SetAcceptThirdPartyCookies\s*\(\s*[^,]+,\s*true\s*\)", RegexOptions.IgnoreCase))
            violations.Add("portal source enables third-party cookies");

        if (codeOnly.Contains("MixedContentMode", StringComparison.Ordinal))
        {
            var mixedContentMatches = Regex.Matches(codeOnly, @"MixedContentMode\s*=\s*([^;,\r\n]+)");
            if (mixedContentMatches.Count == 0)
                violations.Add("portal source does not enforce MixedContentHandling.NeverAllow");
            foreach (Match match in mixedContentMatches)
                if (!string.Equals(match.Groups[1].Value.Trim(), "MixedContentHandling.NeverAllow", StringComparison.Ordinal))
                    violations.Add("portal source does not enforce MixedContentHandling.NeverAllow");
        }

        if (Regex.IsMatch(codeOnly, @"JavaScriptCanOpenWindowsAutomatically\s*=\s*true\b", RegexOptions.IgnoreCase))
            violations.Add("portal source enables 'JavaScriptCanOpenWindowsAutomatically'");

        // 仅允许受限的 new AView(context)；其他 WebView 构造类型一律禁止。
        if (Regex.IsMatch(codeOnly, @"\bnew\s+(?:Android\.Webkit\.)?WebView\s*\("))
            violations.Add("portal source constructs a non-AView WebView");

        if (CountWebViewConstructors(codeOnly) > 1)
            violations.Add("portal source contains more than one WebView construction");

        return violations;
    }

    internal static IReadOnlyList<string> FindXmlViolations(string rawXml)
    {
        var violations = new List<string>();
        var xmlNoComments = XmlCommentRegex().Replace(rawXml, string.Empty);
        foreach (var token in ForbiddenXmlTokens)
            if (xmlNoComments.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"XML contains forbidden token '{token}'");
        if (xmlNoComments.Contains("WebView", StringComparison.Ordinal))
            violations.Add("XML contains forbidden bare token 'WebView'");
        return violations;
    }

    [Fact]
    public void SourceProjects_HaveZeroBusinessWebViewReferences()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        var srcRoot = Path.Combine(repoRoot, "src");
        var portalDirectory = Path.GetFullPath(Path.Combine(srcRoot, "DshMobile.Android", "Portal"));
        var portalSurfacePath = Path.GetFullPath(Path.Combine(portalDirectory, "PortalSurface.cs"));
        var portalFilesPath = Path.GetFullPath(Path.Combine(portalDirectory, "PortalFiles.cs"));

        var constructorCount = 0;
        var constructorLocations = new List<string>();

        foreach (var file in Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildArtifact(file)) continue;

            var fullPath = Path.GetFullPath(file);
            var rawSource = File.ReadAllText(file);
            var isRestrictedPortalFile =
                string.Equals(fullPath, portalSurfacePath, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fullPath, portalFilesPath, StringComparison.OrdinalIgnoreCase);

            var violations = isRestrictedPortalFile
                ? FindPortalSourceViolations(rawSource)
                : FindSourceViolations(rawSource);
            Assert.True(violations.Count == 0, file + ": " + string.Join("; ", violations));

            var constructors = CountWebViewConstructors(StripCSharpComments(rawSource));
            if (constructors == 0) continue;
            constructorCount += constructors;
            constructorLocations.Add(fullPath);
        }

        Assert.Equal(1, constructorCount);
        Assert.Single(constructorLocations);
        Assert.True
        (
         string.Equals(constructorLocations[0], portalSurfacePath, StringComparison.OrdinalIgnoreCase),
         $"全仓唯一 WebView 构造点必须位于 PortalSurface.cs，实际位于：{constructorLocations[0]}"
        );
    }

    [Fact]
    public void AndroidXmlManifestAndProjects_HaveZeroBusinessWebView()
    {
        var repoRoot = RepoLocator.FindRepoRoot();
        var srcRoot = Path.Combine(repoRoot, "src");

        foreach (var csproj in Directory.EnumerateFiles(srcRoot, "*.csproj", SearchOption.AllDirectories))
        {
            if (IsBuildArtifact(csproj)) continue;
            var content = File.ReadAllText(csproj);
            foreach (var removed in new[]
                     {
                         "Xamarin.AndroidX.WebKit",
                         "DshPortalLab",
                         "DSH_PORTAL_LAB",
                         "diagnostics/PortalLab"
                     })
                Assert.DoesNotContain(removed, content, StringComparison.Ordinal);
        }

        var androidRoot = Path.Combine(srcRoot, "DshMobile.Android");
        var manifestPath = Path.Combine(androidRoot, "AndroidManifest.xml");
        var manifestViolations = FindXmlViolations(File.ReadAllText(manifestPath));
        Assert.True(manifestViolations.Count == 0, "AndroidManifest.xml: " + string.Join("; ", manifestViolations));

        var resDir = Path.Combine(androidRoot, "Resources");
        foreach (var xml in Directory.EnumerateFiles(resDir, "*.xml", SearchOption.AllDirectories))
        {
            if (IsBuildArtifact(xml)) continue;
            var violations = FindXmlViolations(File.ReadAllText(xml));
            Assert.True(violations.Count == 0, xml + ": " + string.Join("; ", violations));
        }

        Assert.False(File.Exists(Path.Combine(androidRoot, "DshWebActivity.cs")));
        Assert.False(File.Exists(Path.Combine(androidRoot, "WebUi", "CSharpWebUiController.cs")));
        Assert.False(File.Exists(Path.Combine(androidRoot, "Resources", "layout", "activity_web.xml")));
        Assert.False(File.Exists(Path.Combine(androidRoot, "Home", "HomeFragment.cs")));
        Assert.False(File.Exists(Path.Combine(androidRoot, "Resources", "layout", "fragment_home.xml")));
        Assert.False(Directory.Exists(Path.Combine(repoRoot, "diagnostics", "PortalLab")));
    }

    [Fact]
    public void ApkArtifactVerifier_AcceptsCleanPlatformBindings_AndRejectsStaleOrBusinessWebView()
    {
        var tempDir = Directory.CreateTempSubdirectory("dshm_apk_gate_");
        try
        {
            // 干净合成 APK 包含受限门户正常产物与标准平台 webkit 绑定，应返回零违规。
            var cleanApk = Path.Combine(tempDir.FullName, "clean.apk");
            WriteSyntheticApk
                (
                 cleanApk,
                 [
                     ("classes.dex", BuildMinimalDex
                          (
                           "Lio/github/maiji1990/dshmobile/MainActivity;",
                           "PortalSnapshotProvider",
                           "MainActivity+Surface",
                           "MainActivity_Surface",
                           "Landroid/webkit/MimeTypeMap;",
                           "Landroid/webkit/WebView;",
                           "Landroid/webkit/WebViewClient;",
                           "Landroid/webkit/WebChromeClient;",
                           "Landroid/webkit/CookieManager;",
                           "Landroid/webkit/WebStorage;",
                           "Landroid/webkit/WebSettings;",
                           "Landroid/webkit/DownloadListener;",
                           "android.webkit.",
                           "setWebContentsDebuggingEnabled"
                          )),
                     ("classes2.dex", BuildMinimalDex
                          (
                           "Android.Webkit.WebView+IFindListenerImplementor, Mono.Android",
                           "Android.Webkit.WebViewClient, Mono.Android",
                           "Lmono/android/webkit/WebView_FindListenerImplementor;",
                           "WebView_FindListenerImplementor.java",
                           "WebView_PictureListenerImplementor.java",
                           "n_onFindResultReceived:(IIZ)V:GetOnFindResultReceived_IIZHandler:Android.Webkit.WebView+IFindListenerInvoker, Mono.Android, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null\n",
                           string.Join
                           (
                            "\n",
                            "n_onConsoleMessage:(Landroid/webkit/ConsoleMessage;)Z:GetOnConsoleMessage_Landroid_webkit_ConsoleMessage_Handler",
                            "n_onPermissionRequest:(Landroid/webkit/PermissionRequest;)V:GetOnPermissionRequest_Landroid_webkit_PermissionRequest_Handler",
                            "n_onCreateWindow:(Landroid/webkit/WebView;ZZLandroid/os/Message;)Z:GetOnCreateWindow_Landroid_webkit_WebView_ZZLandroid_os_Message_Handler",
                            "n_onShowFileChooser:(Landroid/webkit/WebView;Landroid/webkit/ValueCallback;Landroid/webkit/WebChromeClient$FileChooserParams;)Z:GetOnShowFileChooser_Landroid_webkit_WebView_Landroid_webkit_ValueCallback_Landroid_webkit_WebChromeClient_FileChooserParams_Handler"
                           ),
                           string.Join
                           (
                            "\n",
                            "n_onPageStarted:(Landroid/webkit/WebView;Ljava/lang/String;Landroid/graphics/Bitmap;)V:GetOnPageStarted_Landroid_webkit_WebView_Ljava_lang_String_Landroid_graphics_Bitmap_Handler",
                            "n_shouldInterceptRequest:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;)Landroid/webkit/WebResourceResponse;:GetShouldInterceptRequest_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Handler",
                            "n_shouldOverrideUrlLoading:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;)Z:GetShouldOverrideUrlLoading_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Handler",
                            "n_onPageCommitVisible:(Landroid/webkit/WebView;Ljava/lang/String;)V:GetOnPageCommitVisible_Landroid_webkit_WebView_Ljava_lang_String_Handler",
                            "n_onPageFinished:(Landroid/webkit/WebView;Ljava/lang/String;)V:GetOnPageFinished_Landroid_webkit_WebView_Ljava_lang_String_Handler",
                            "n_onReceivedSslError:(Landroid/webkit/WebView;Landroid/webkit/SslErrorHandler;Landroid/net/http/SslError;)V:GetOnReceivedSslError_Landroid_webkit_WebView_Landroid_webkit_SslErrorHandler_Landroid_net_http_SslError_Handler",
                            "n_onReceivedError:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;Landroid/webkit/WebResourceError;)V:GetOnReceivedError_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Landroid_webkit_WebResourceError_Handler",
                            "n_onReceivedHttpError:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;Landroid/webkit/WebResourceResponse;)V:GetOnReceivedHttpError_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Landroid_webkit_WebResourceResponse_Handler",
                            "n_onRenderProcessGone:(Landroid/webkit/WebView;Landroid/webkit/RenderProcessGoneDetail;)Z:GetOnRenderProcessGone_Landroid_webkit_WebView_Landroid_webkit_RenderProcessGoneDetail_Handler"
                           )
                          ))
                 ],
                 Encoding.UTF8.GetBytes("MainActivity"),
                 Encoding.UTF8.GetBytes("portal_panel\u0000PortalSnapshotProvider\u0000.portal.snapshot"),
                 [("res/layout/portal_panel.xml", "<FrameLayout/>"u8.ToArray())]
                );

            Assert.Empty(FindApkViolations(cleanApk));

            // 残留已删除宿主类型或未授权自定义 WebView 类型的 APK 必须被拦截。
            var staleDexApk = Path.Combine(tempDir.FullName, "stale-dex.apk");
            WriteSyntheticApk
                (
                 staleDexApk,
                 [
                     ("classes.dex", BuildMinimalDex
                          (
                           "Lcrc64deadbeef/DshWebActivity;",
                           "Lcrc64deadbeef/CSharpWebUiController;",
                           "Lio/github/maiji1990/dshmobile/EmbeddedWebViewHelper;",
                           "Lcrc64deadbeef/CustomWebView;"
                          ))
                 ],
                 Encoding.UTF8.GetBytes("MainActivity"),
                 []
                );

            var staleViolations = FindApkViolations(staleDexApk);
            Assert.Contains(staleViolations, v => v.Contains("DshWebActivity", StringComparison.Ordinal));
            Assert.Contains(staleViolations, v => v.Contains("CSharpWebUiController", StringComparison.Ordinal));
            Assert.Contains(staleViolations, v => v.Contains("EmbeddedWebViewHelper", StringComparison.Ordinal));
            Assert.Contains(staleViolations, v => v.Contains("CustomWebView", StringComparison.Ordinal));

            // Manifest UTF-16LE 中的业务 WebView 与旧布局条目也必须被拦截。
            var customWebViewApk = Path.Combine(tempDir.FullName, "custom-webview.apk");
            WriteSyntheticApk
                (
                 customWebViewApk,
                 [("classes.dex", BuildMinimalDex("Lio/github/maiji1990/dshmobile/EmbeddedWebViewHelper;"))],
                 Encoding.Unicode.GetBytes("android.webkit.WebView"),
                 [],
                 [("res/layout/activity_web.xml", "<LinearLayout/>"u8.ToArray())]
                );

            var customViolations = FindApkViolations(customWebViewApk);
            Assert.Contains(customViolations, v => v.Contains("EmbeddedWebViewHelper", StringComparison.Ordinal));
            Assert.Contains
            (
             customViolations,
             v => v.Contains("AndroidManifest.xml", StringComparison.Ordinal) &&
                  v.Contains("android.webkit.WebView", StringComparison.Ordinal)
            );
            Assert.Contains(customViolations, v => v.Contains("activity_web", StringComparison.Ordinal));

            // 未授权的 n_* JCW 回调必须被严格拦截；合法与未授权混排的多行字符串也不得宽泛放行。
            const string unauthorizedJcwLine =
                "n_onJsAlert:(Landroid/webkit/WebView;Ljava/lang/String;Ljava/lang/String;Landroid/webkit/JsResult;)Z:GetOnJsAlert_Handler";
            const string allowedChromeConsoleLine =
                "n_onConsoleMessage:(Landroid/webkit/ConsoleMessage;)Z:GetOnConsoleMessage_Landroid_webkit_ConsoleMessage_Handler";

            var unauthorizedJcwApk = Path.Combine(tempDir.FullName, "unauthorized-jcw.apk");
            WriteSyntheticApk
                (
                 unauthorizedJcwApk,
                 [("classes.dex", BuildMinimalDex(unauthorizedJcwLine))],
                 Encoding.UTF8.GetBytes("MainActivity"),
                 Encoding.UTF8.GetBytes("portal_panel\u0000PortalSnapshotProvider\u0000.portal.snapshot"),
                 []
                );

            var unauthorizedJcwViolations = FindApkViolations(unauthorizedJcwApk);
            Assert.Contains
                (unauthorizedJcwViolations,
                 v => v.Contains("unapproved WebView/WebKit string", StringComparison.Ordinal) &&
                      v.Contains("n_onJsAlert", StringComparison.Ordinal));

            var mixedJcwApk = Path.Combine(tempDir.FullName, "mixed-jcw.apk");
            WriteSyntheticApk
                (
                 mixedJcwApk,
                 [("classes.dex", BuildMinimalDex(allowedChromeConsoleLine + "\n" + unauthorizedJcwLine))],
                 Encoding.UTF8.GetBytes("MainActivity"),
                 Encoding.UTF8.GetBytes("portal_panel\u0000PortalSnapshotProvider\u0000.portal.snapshot"),
                 []
                );

            var mixedJcwViolations = FindApkViolations(mixedJcwApk);
            Assert.Contains
                (mixedJcwViolations,
                 v => v.Contains("unapproved WebView/WebKit string", StringComparison.Ordinal) &&
                      v.Contains("n_onJsAlert", StringComparison.Ordinal));
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Fact]
    public void GateNegativeSamples_RejectAllFiveViolationCategoriesAndForgedApk()
    {
        var repo = RepoLocator.FindRepoRoot();
        var portalDirectory = Path.Combine(repo, "src", "DshMobile.Android", "Portal");
        var portalSource = File.ReadAllText(Path.Combine(portalDirectory, "PortalSurface.cs")) + "\n" +
            File.ReadAllText(Path.Combine(portalDirectory, "PortalFiles.cs"));
        var portalLayout = File.ReadAllText(Path.Combine(repo, "src", "DshMobile.Android", "Resources", "layout", "portal_panel.xml"));
        Assert.True(ValidRestrictedPortal(portalSource, portalLayout));

        // ① 第二创建点：任何新增的 WebView 实例化都必须被拦截。
        foreach (var secondConstructor in new[]
                 {
                     "new AView(context);",
                     "new Android.Webkit.WebView(context);",
                     "new WebView(context);"
                 })
        {
            Assert.False(ValidRestrictedPortal(portalSource + "\n" + secondConstructor, portalLayout), secondConstructor);
            Assert.NotEmpty(FindPortalSourceViolations(portalSource + "\n" + secondConstructor));
            Assert.NotEmpty(FindSourceViolations(secondConstructor));
        }

        // ② 危险桥接：JS 桥与脚本求值 API（含大小写变体）。
        foreach (var bridge in new[]
                 {
                     "page.AddJavascriptInterface(x, \"b\");",
                     "page.addJavascriptInterface(x, \"b\");",
                     "page.EvaluateJavascript(\"1\", null);",
                     "page.evaluateJavascript(\"1\", null);"
                 })
        {
            Assert.False(ValidRestrictedPortal(portalSource + "\n" + bridge, portalLayout), bridge);
            Assert.NotEmpty(FindPortalSourceViolations(portalSource + "\n" + bridge));
            Assert.NotEmpty(FindSourceViolations(bridge));
        }

        // ③ 调试开关与不安全 WebSettings 配置。
        foreach (var unsafeSetting in new[]
                 {
                     "AView.SetWebContentsDebuggingEnabled(true);",
                     "settings.AllowFileAccess = true;",
                     "settings.AllowContentAccess = true;",
                     "settings.AllowFileAccessFromFileURLs = true;",
                     "settings.AllowUniversalAccessFromFileURLs = true;",
                     "settings.MixedContentMode = MixedContentHandling.AlwaysAllow;",
                     "settings.JavaScriptCanOpenWindowsAutomatically = true;",
                     "CookieManager.Instance?.SetAcceptThirdPartyCookies(page, true);"
                 })
        {
            Assert.False(ValidRestrictedPortal(portalSource + "\n" + unsafeSetting, portalLayout), unsafeSetting);
            Assert.NotEmpty(FindPortalSourceViolations(portalSource + "\n" + unsafeSetting));
        }
        Assert.NotEmpty(FindSourceViolations("WebView.SetWebContentsDebuggingEnabled(true);"));

        // ④ 旧宿主类、废弃依赖与项目配置。
        foreach (var legacy in new[]
                 {
                     "class DshWebActivity {}",
                     "class CSharpWebUiController {}",
                     "using Xamarin.AndroidX.WebKit;",
                     "class EmbeddedWebViewHelper {}"
                 })
        {
            Assert.NotEmpty(FindSourceViolations(legacy));
            Assert.NotEmpty(FindPortalSourceViolations(portalSource + "\n" + legacy));
            Assert.False(ValidRestrictedPortal(portalSource + "\n" + legacy, portalLayout), legacy);
        }

        var project = File.ReadAllText(Path.Combine(repo, "src", "DshMobile.Android", "DshMobile.Android.csproj"));
        foreach (var removed in new[] { "Xamarin.AndroidX.WebKit", "DshPortalLab", "DSH_PORTAL_LAB", "diagnostics/PortalLab" })
            Assert.DoesNotContain(removed, project, StringComparison.Ordinal);

        // ⑤ 无授权布局与合成违规 APK。
        Assert.NotEmpty(FindXmlViolations("<FrameLayout><WebView/></FrameLayout>"));
        Assert.NotEmpty(FindXmlViolations("<android.webkit.WebView/>"));
        Assert.NotEmpty(FindXmlViolations("<WebView/>"));
        Assert.NotEmpty(FindXmlViolations("<include layout=\"@layout/activity_web\"/>"));
        Assert.False(ValidRestrictedPortal(portalSource, portalLayout + "<WebView/>"));
        Assert.False(ValidRestrictedPortal(portalSource, portalLayout + "<android.webkit.WebView/>"));

        var tempDir = Directory.CreateTempSubdirectory("dshm_apk_gate_negative_");
        try
        {
            var forgedApk = Path.Combine(tempDir.FullName, "forged.apk");
            WriteSyntheticApk
                (
                 forgedApk,
                 [
                     ("classes.dex", BuildMinimalDex
                          (
                           "PortalSnapshotProvider",
                           "MainActivity+Surface",
                           "addJavascriptInterface",
                           "evaluateJavascript",
                           "DshWebActivity",
                           "CSharpWebUiController",
                           "Lio/github/maiji1990/dshmobile/EmbeddedWebViewHelper;"
                          ))
                 ],
                 Encoding.UTF8.GetBytes("<WebView"),
                 Encoding.UTF8.GetBytes("portal_panel"),
                 [
                     ("res/layout/portal_panel.xml", "<FrameLayout><WebView/></FrameLayout>"u8.ToArray()),
                     ("res/layout/activity_web.xml", "<LinearLayout/>"u8.ToArray())
                 ]
                );

            var violations = FindApkViolations(forgedApk);
            Assert.Contains(violations, v => v.Contains("addJavascriptInterface", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("evaluateJavascript", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("EmbeddedWebViewHelper", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("DshWebActivity", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("<WebView", StringComparison.Ordinal));
            Assert.Contains(violations, v => v.Contains("activity_web", StringComparison.Ordinal));

            // 正常门户产物在违规 APK 中也不应被误报。
            Assert.DoesNotContain(violations, v => v.Contains("resources.arsc", StringComparison.Ordinal));
            Assert.DoesNotContain(violations, v => v.Contains("PortalSnapshotProvider", StringComparison.Ordinal));
        }
        finally
        {
            tempDir.Delete(true);
        }
    }

    [Fact]
    public void BuiltReleaseApk_WhenVerifyPathSpecified_HasZeroBusinessWebView()
    {
        var apkPath = Environment.GetEnvironmentVariable(VerifyApkPathEnvVar);
        if (string.IsNullOrWhiteSpace(apkPath))
            // 未显式指定待验 APK 时跳过产物扫描（由净构建脚本与 CI 在构建后注入 DSHM_VERIFY_APK_PATH 强制执行）。
            return;

        Assert.True(File.Exists(apkPath), $"Specified APK does not exist: {apkPath}");
        if (Environment.GetEnvironmentVariable("DSHM_VERIFY_APK_SHA256") is { Length: > 0 } hash)
        {
            using var input = File.OpenRead(apkPath);
            Assert.Equal(hash, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input)));
        }
        var violations = FindApkViolations(apkPath);
        Assert.True
            (
             violations.Count == 0,
             $"APK artifact contains business WebView or removed legacy references ({apkPath}):{Environment.NewLine}" +
             string.Join(Environment.NewLine, violations)
            );
    }

    internal static IReadOnlyList<string> FindApkViolations(string apkPath)
    {
        var violations = new List<string>();
        using var zip = ZipFile.OpenRead(apkPath);

        var hasManifest = false;
        var dexCount = 0;

        foreach (var entry in zip.Entries)
        {
            var fullName = entry.FullName;

            foreach (var token in ForbiddenApkPathTokens)
                if (fullName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    violations.Add($"ZIP entry path contains forbidden token '{token}': {fullName}");

            if (string.Equals(fullName, "AndroidManifest.xml", StringComparison.Ordinal))
            {
                hasManifest = true;
                ScanXmlEntry(entry, violations);
            }
            else if (string.Equals(fullName, "resources.arsc", StringComparison.Ordinal))
            {
                ScanBinaryResourceEntry(entry, violations);
            }
            else if (fullName.StartsWith("res/", StringComparison.Ordinal) &&
                     fullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            {
                ScanXmlEntry(entry, violations);
            }
            else if (fullName.StartsWith("classes", StringComparison.Ordinal) &&
                     fullName.EndsWith(".dex", StringComparison.Ordinal) &&
                     !fullName.Contains('/', StringComparison.Ordinal))
            {
                dexCount++;
                ScanDexEntry(entry, violations);
            }
        }

        if (!hasManifest) violations.Add("APK missing AndroidManifest.xml");
        if (dexCount == 0) violations.Add("APK contains no classes*.dex entries");

        return violations;
    }

    private static void ScanBinaryResourceEntry(ZipArchiveEntry entry, List<string> violations)
    {
        var bytes = ReadEntryBytes(entry);
        var ascii = Encoding.ASCII.GetString(bytes);
        var utf16 = Encoding.Unicode.GetString(bytes);

        foreach (var token in ForbiddenApkBinaryResourceTokens)
            if (ascii.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                utf16.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"{entry.FullName} contains forbidden token '{token}'");
    }

    private static void ScanXmlEntry(ZipArchiveEntry entry, List<string> violations)
    {
        var bytes = ReadEntryBytes(entry);
        var utf8 = Encoding.UTF8.GetString(bytes);
        var utf16 = Encoding.Unicode.GetString(bytes);
        var tokens = new HashSet<string>(ForbiddenXmlTokens, StringComparer.OrdinalIgnoreCase);
        foreach (var token in ForbiddenApkBinaryResourceTokens) tokens.Add(token);

        foreach (var token in tokens)
            if (utf8.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                utf16.Contains(token, StringComparison.OrdinalIgnoreCase))
                violations.Add($"{entry.FullName} contains forbidden XML token '{token}'");
    }

    private static void ScanDexEntry(ZipArchiveEntry entry, List<string> violations)
    {
        var dex = ReadEntryBytes(entry);
        if (dex.Length < 0x70 ||
            dex[0] != (byte)'d' ||
            dex[1] != (byte)'e' ||
            dex[2] != (byte)'x' ||
            dex[3] != (byte)'\n')
        {
            violations.Add($"{entry.FullName} does not start with a valid DEX header");
            return;
        }

        var stringCount = BinaryPrimitives.ReadUInt32LittleEndian(dex.AsSpan(56, 4));
        var stringTableOff = BinaryPrimitives.ReadUInt32LittleEndian(dex.AsSpan(60, 4));
        var tableEnd = stringTableOff + stringCount * 4L;
        if (stringTableOff < 0x70 || tableEnd > dex.Length)
        {
            violations.Add($"{entry.FullName} has out-of-range string_ids table ({stringTableOff}..{tableEnd})");
            return;
        }

        for (uint i = 0; i < stringCount; i++)
        {
            var itemOff = BinaryPrimitives.ReadUInt32LittleEndian(dex.AsSpan((int)(stringTableOff + i * 4), 4));
            if (itemOff >= dex.Length)
            {
                violations.Add($"{entry.FullName} string_id[{i}] offset {itemOff} out of bounds");
                return;
            }

            var pos = (int)itemOff;
            while (pos < dex.Length && (dex[pos++] & 0x80) != 0)
            {
            }

            if (pos >= dex.Length) continue;

            var end = Array.IndexOf(dex, (byte)0, pos);
            if (end <= pos) continue;

            var str = Encoding.UTF8.GetString(dex, pos, end - pos);

            var hitForbidden = false;
            foreach (var token in ForbiddenApkDexTokens)
                if (str.Contains(token, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add
                        ($"{entry.FullName} contains forbidden business/legacy token '{token}': {str.TrimEnd()}");
                    hitForbidden = true;
                }

            if (!hitForbidden &&
                (str.Contains("WebView", StringComparison.OrdinalIgnoreCase) ||
                 str.Contains("WebKit", StringComparison.OrdinalIgnoreCase)) &&
                !IsAllowedPlatformWebKitDexString(str))
                violations.Add($"{entry.FullName} contains unapproved WebView/WebKit string: {str.TrimEnd()}");
        }
    }

    /// <summary>
    ///     受限门户 <c>PortalSurface</c> 授权 JCW 回调签名白名单（严格精确匹配）：
    ///     <c>WebChromeClient</c> 4 条 + <c>WebViewClient</c> 9 条，绝不放行其他 <c>n_*</c> 签名。
    /// </summary>
    private static readonly HashSet<string> AllowedRestrictedPortalJcwMethodRegistrations =
        new(StringComparer.Ordinal)
        {
            "n_onConsoleMessage:(Landroid/webkit/ConsoleMessage;)Z:GetOnConsoleMessage_Landroid_webkit_ConsoleMessage_Handler",
            "n_onPermissionRequest:(Landroid/webkit/PermissionRequest;)V:GetOnPermissionRequest_Landroid_webkit_PermissionRequest_Handler",
            "n_onCreateWindow:(Landroid/webkit/WebView;ZZLandroid/os/Message;)Z:GetOnCreateWindow_Landroid_webkit_WebView_ZZLandroid_os_Message_Handler",
            "n_onShowFileChooser:(Landroid/webkit/WebView;Landroid/webkit/ValueCallback;Landroid/webkit/WebChromeClient$FileChooserParams;)Z:GetOnShowFileChooser_Landroid_webkit_WebView_Landroid_webkit_ValueCallback_Landroid_webkit_WebChromeClient_FileChooserParams_Handler",
            "n_onPageStarted:(Landroid/webkit/WebView;Ljava/lang/String;Landroid/graphics/Bitmap;)V:GetOnPageStarted_Landroid_webkit_WebView_Ljava_lang_String_Landroid_graphics_Bitmap_Handler",
            "n_shouldInterceptRequest:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;)Landroid/webkit/WebResourceResponse;:GetShouldInterceptRequest_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Handler",
            "n_shouldOverrideUrlLoading:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;)Z:GetShouldOverrideUrlLoading_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Handler",
            "n_onPageCommitVisible:(Landroid/webkit/WebView;Ljava/lang/String;)V:GetOnPageCommitVisible_Landroid_webkit_WebView_Ljava_lang_String_Handler",
            "n_onPageFinished:(Landroid/webkit/WebView;Ljava/lang/String;)V:GetOnPageFinished_Landroid_webkit_WebView_Ljava_lang_String_Handler",
            "n_onReceivedSslError:(Landroid/webkit/WebView;Landroid/webkit/SslErrorHandler;Landroid/net/http/SslError;)V:GetOnReceivedSslError_Landroid_webkit_WebView_Landroid_webkit_SslErrorHandler_Landroid_net_http_SslError_Handler",
            "n_onReceivedError:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;Landroid/webkit/WebResourceError;)V:GetOnReceivedError_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Landroid_webkit_WebResourceError_Handler",
            "n_onReceivedHttpError:(Landroid/webkit/WebView;Landroid/webkit/WebResourceRequest;Landroid/webkit/WebResourceResponse;)V:GetOnReceivedHttpError_Landroid_webkit_WebView_Landroid_webkit_WebResourceRequest_Landroid_webkit_WebResourceResponse_Handler",
            "n_onRenderProcessGone:(Landroid/webkit/WebView;Landroid/webkit/RenderProcessGoneDetail;)Z:GetOnRenderProcessGone_Landroid_webkit_WebView_Landroid_webkit_RenderProcessGoneDetail_Handler"
        };

    private static bool IsAllowedPlatformWebKitDexString(string value)
    {
        var text = value.TrimEnd('\r', '\n');

        // 受限门户授权 JCW 回调签名：按 \n 拆分后，至少 1 行且每一行都必须精确命中白名单。
        var lines = text
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length > 0 && lines.All(AllowedRestrictedPortalJcwMethodRegistrations.Contains))
            return true;

        // 受限门户唯一代理类（PortalSurface 的编译产物）允许出现在 dex 中。
        if (text.Contains("MainActivity_Surface", StringComparison.Ordinal) ||
            text.Contains("MainActivity+Surface", StringComparison.Ordinal))
            return true;

        // 标准 Android 平台 webkit 绑定命名空间。
        if (text.StartsWith("android.webkit.", StringComparison.Ordinal) ||
            text.StartsWith("Landroid/webkit/", StringComparison.Ordinal))
            return true;

        // Mono.Android 自动生成的 webkit 接口实现代理与 Java 占位文件。
        if (text.StartsWith("Lmono/android/webkit/", StringComparison.Ordinal) &&
            text.EndsWith("Implementor;", StringComparison.Ordinal))
            return true;

        if (text.StartsWith("WebView_", StringComparison.Ordinal) &&
            text.EndsWith("Implementor.java", StringComparison.Ordinal))
            return true;

        // Mono.Android 程序集限定的平台绑定签名。
        if (text.Contains(", Mono.Android", StringComparison.Ordinal))
            return true;

        // 其余任何未授权自定义类型（如 EmbeddedWebViewHelper、crc64 CustomWebView 等）一律拒绝。
        return false;
    }

    private static byte[] ReadEntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }

    private static void WriteSyntheticApk
    (
        string path,
        (string Name, byte[] Data)[] dexEntries,
        byte[] manifestBytes,
        byte[] resourcesBytes,
        (string Name, byte[] Data)[]? extraEntries = null
    )
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        WriteZipEntry(zip, "AndroidManifest.xml", manifestBytes);
        WriteZipEntry(zip, "resources.arsc", resourcesBytes);
        foreach (var (name, data) in dexEntries) WriteZipEntry(zip, name, data);
        if (extraEntries is not null)
            foreach (var (name, data) in extraEntries)
                WriteZipEntry(zip, name, data);
    }

    private static void WriteZipEntry(ZipArchive zip, string name, byte[] data)
    {
        var entry = zip.CreateEntry(name);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    private static byte[] BuildMinimalDex(params string[] strings)
    {
        const int headerSize = 0x70;
        using var ms = new MemoryStream();
        ms.Write(new byte[headerSize]);

        var tablePos = (int)ms.Position;
        ms.Write(new byte[strings.Length * 4]);

        var offsets = new int[strings.Length];
        for (var i = 0; i < strings.Length; i++)
        {
            offsets[i] = (int)ms.Position;
            var utf8 = Encoding.UTF8.GetBytes(strings[i]);
            WriteUleb128(ms, (uint)strings[i].Length);
            ms.Write(utf8, 0, utf8.Length);
            ms.WriteByte(0);
        }

        var buffer = ms.ToArray();
        "dex\n035\0"u8.CopyTo(buffer.AsSpan(0, 8));
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(32, 4), buffer.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(36, 4), headerSize);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40, 4), 0x12345678);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(56, 4), strings.Length);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(60, 4), tablePos);

        for (var i = 0; i < strings.Length; i++)
            BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(tablePos + i * 4, 4), offsets[i]);

        return buffer;
    }

    private static void WriteUleb128(Stream stream, uint value)
    {
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0) b |= 0x80;
            stream.WriteByte(b);
        }
        while (value != 0);
    }

    private static bool IsBuildArtifact(string path)
    {
        var segments = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any
            (s => string.Equals(s, "bin", StringComparison.OrdinalIgnoreCase)
               || string.Equals(s, "obj", StringComparison.OrdinalIgnoreCase)
            );
    }

    private static string StripCSharpComments(string source)
    {
        var builder = new StringBuilder(source.Length);
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/')) i++;
                i += 2;
                continue;
            }
            if (c == '@' && i + 1 < source.Length && source[i + 1] == '"')
            {
                i = CopyVerbatimString(source, i, 2, builder);
                continue;
            }
            if (c == '$' && i + 2 < source.Length && source[i + 1] == '@' && source[i + 2] == '"')
            {
                i = CopyVerbatimString(source, i, 3, builder);
                continue;
            }
            if (c == '@' && i + 2 < source.Length && source[i + 1] == '$' && source[i + 2] == '"')
            {
                i = CopyVerbatimString(source, i, 3, builder);
                continue;
            }
            if (c == '$' && i + 1 < source.Length && source[i + 1] == '"')
            {
                i = CopyQuotedString(source, i, 2, builder);
                continue;
            }
            if (c == '"')
            {
                i = CopyQuotedString(source, i, 1, builder);
                continue;
            }
            if (c == '\'')
            {
                i = CopyQuotedString(source, i, 1, builder);
                continue;
            }
            builder.Append(c);
            i++;
        }
        return builder.ToString();
    }

    private static int CopyQuotedString(string source, int index, int prefixLength, StringBuilder builder)
    {
        for (var p = 0; p < prefixLength; p++) builder.Append(source[index + p]);
        var i = index + prefixLength;
        while (i < source.Length)
        {
            var ch = source[i++];
            builder.Append(ch);
            if (ch == '\\' && i < source.Length)
            {
                builder.Append(source[i++]);
                continue;
            }
            if (ch == '"' || ch == '\'') break;
        }
        return i;
    }

    private static int CopyVerbatimString(string source, int index, int prefixLength, StringBuilder builder)
    {
        for (var p = 0; p < prefixLength; p++) builder.Append(source[index + p]);
        var i = index + prefixLength;
        while (i < source.Length)
        {
            var ch = source[i++];
            builder.Append(ch);
            if (ch == '"')
            {
                if (i < source.Length && source[i] == '"')
                {
                    builder.Append(source[i++]);
                    continue;
                }
                break;
            }
        }
        return i;
    }
}
