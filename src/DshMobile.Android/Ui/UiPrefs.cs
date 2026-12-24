#region

using Android.Content;
using Android.Content.PM;
using Android.OS;
using AndroidX.AppCompat.App;
using DshMobile.App.Terminal;
using DshMobile.Application.Runtime;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.App.Ui;

/// <summary>
///     UI-only preferences (ADR-0021). Developer options (diagnostics, probes, PTY self-test, log, Relay surface
///     preference)
///     are hidden until the user taps the version row seven times, like Android's own developer options. Nothing here
///     changes a permission or a security gate.
/// </summary>
public static class UiPrefs
{
    private const string File = "dshmobile-ui";
    private const string DeveloperKey = "developer_options";
    private const string TouchKey = "web_plugin_touch_v1";

    internal static bool WebTouch(Context context) =>
        context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(TouchKey, false);

    internal static void SetWebTouch(Context context, bool enabled) =>
        context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!.PutBoolean(TouchKey, enabled)!.Apply();

    /// <summary>Taps on the version row that turn developer options on.</summary>
    public const int DeveloperTaps = 7;

    private const string TerminalClipboardKey = "terminal_clipboard_enabled";

    private const string TerminalTextSizeKey = "terminal_text_size_sp";

    private const string TerminalThemeKey = "terminal_theme";

    private const string TerminalKeysVisibleKey = "terminal_keys_visible";

    private const string TerminalSemanticHighlightKey = "terminal_semantic_highlight";

    private const string StartupTraceKey = "startup_trace";

    private const string ChannelKey = "update_channel";

    private const string AutoCheckKey = "auto_check_updates";
    private const string LastAutoCheckKey = "last_auto_check_utc_ms";

    private const string EagerWarmupKey = "eager_warmup";

    /// <summary>用户显式停止过 DSH 的持久化标记：进程重启后仍停留在原生启动页，直到用户显式启动或进入。</summary>
    private const string UserStoppedExplicitKey = "dsh_user_stopped_explicit";

    private const string WebInventoryDismissedKey = "web_profile_inventory_dismissed";

    private const string LanAskedKey = "lan_permission_asked";

    private const string DynamicColorKey = "dynamic_color_enabled";

    private const string ThemeModeKey = "theme_mode";

    /// <summary>外观模式：跟随系统。</summary>
    public const string ThemeModeSystem = "system";

    /// <summary>外观模式：始终浅色。</summary>
    public const string ThemeModeLight = "light";

    /// <summary>外观模式：始终深色。</summary>
    public const string ThemeModeDark = "dark";

    /// <summary>
    ///     是否启用「完整 WebUI 与页面插件兼容模式」（ADR-0034，默认关闭）。
    ///     开启并重启 DSH 后宿主以非精简模式启动，释放 <c>modules</c> 与 <c>ui-*</c> 前端模块，
    ///     使 <c>dsh.client</c> 页面修改类插件可通过系统浏览器在本机官方 WebUI 中生效。
    /// </summary>
    private const string FullWebUiCompatKey = "full_webui_compat_enabled";

    /// <summary>对话页插件槽（ADR-0046）的显式开关，默认开启；原生面板转正（ADR-0048）后不再共用该偏好。</summary>
    private const string ChatPluginSlotsKey = "chat_plugin_slots_enabled";

    /// <summary>ADR-0048 前「原生面板（SDUI）」实验开关的旧键，仅用于读取时删除清理，不再参与取值。</summary>
    private const string LegacyExperimentalSduiKey = "exp_plugin_sdui_enabled";

    /// <summary>最近一次在底栏/快捷弹层中选中过的插件包名；仅用于状态胶囊刷新时的优先排序。</summary>
    private const string ChatPluginLastSelectedPackageKey = "chat_plugin_last_selected_pkg";

    /// <summary>ADR-0029: 自动检查通道清单的最小节流间隔（6 小时）。</summary>
    public static readonly TimeSpan AutoCheckInterval = TimeSpan.FromHours(6);

    public static bool DeveloperEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(DeveloperKey, false);
    }

    public static void SetDeveloperEnabled(Context context, bool on)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(DeveloperKey, on);
        editor.Apply();
    }

    /// <summary>Terminal colour theme (ADR-0041 PR-TERM-5): dark (default), light, OLED black.</summary>
    public static TerminalTheme GetTerminalTheme(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetString(TerminalThemeKey, "dark") switch
               {
                   "light" => TerminalTheme.Light,
                   "oled"  => TerminalTheme.Oled,
                   _       => TerminalTheme.Dark
               };
    }

    public static void SetTerminalTheme(Context context, TerminalTheme theme)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutString
            (
             TerminalThemeKey, theme switch
                               {
                                   TerminalTheme.Light => "light",
                                   TerminalTheme.Oled  => "oled",
                                   _                   => "dark"
                               }
            );
        editor.Apply();
    }

    /// <summary>Extra-keys bar visibility (default on).</summary>
    public static bool TerminalKeysVisible(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(TerminalKeysVisibleKey, true);
    }

    public static void SetTerminalKeysVisible(Context context, bool visible)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(TerminalKeysVisibleKey, visible);
        editor.Apply();
    }

    /// <summary>
    ///     Semantic colouring of the command line and command output (ADR-0046, default on). It only changes the read-only
    ///     overlay drawn on top of the screen; the terminal buffer, reflow and selection are unaffected.
    /// </summary>
    public static bool TerminalSemanticHighlight(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean
            (TerminalSemanticHighlightKey, true);
    }

    public static void SetTerminalSemanticHighlight(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(TerminalSemanticHighlightKey, enabled);
        editor.Apply();
    }

    /// <summary>Terminal font size in sp (ADR-0041 PR-TERM-5: 8..24, default 12).</summary>
    public static float TerminalTextSizeSp(Context context)
    {
        return Math.Clamp
            (context.GetSharedPreferences(File, FileCreationMode.Private)!.GetFloat(TerminalTextSizeKey, 12f), 8f, 24f);
    }

    public static void SetTerminalTextSizeSp(Context context, float sizeSp)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutFloat(TerminalTextSizeKey, Math.Clamp(sizeSp, 8f, 24f));
        editor.Apply();
    }

    /// <summary>
    ///     OSC 52 clipboard writes (ADR-0041 N-TERM2-05). On by default; the terminal still requires the activity to be
    ///     visible, so a backgrounded session cannot silently replace the clipboard.
    /// </summary>
    public static bool TerminalClipboardEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(TerminalClipboardKey, true);
    }

    public static void SetTerminalClipboardEnabled(Context context, bool on)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(TerminalClipboardKey, on);
        editor.Apply();
    }

    /// <summary>
    ///     Detailed startup timing (docs/STARTUP_PERF.md). Off unless developer options are on, so a normal install pays
    ///     nothing; read once per start, never cached. There is no separate switch in the UI yet - the key exists so a
    ///     future developer-options row can override it without touching the callers.
    /// </summary>
    public static bool StartupTraceEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean
            (StartupTraceKey, DeveloperEnabled(context));
    }

    public static void SetStartupTraceEnabled(Context context, bool on)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(StartupTraceKey, on);
        editor.Apply();
    }

    /// <summary>
    ///     用户跟随的发布通道（vNext PR-06）：显式保存的 <c>stable</c> / <c>preview</c> 优先；
    ///     未保存或取值非法时按当前应用版本号自动推导（预览/候选版本走 <c>preview</c>，正式版本走 <c>stable</c>）。
    /// </summary>
    public static string UpdateChannel(Context context)
    {
        string? stored = null;
        try
        {
            stored = context.GetSharedPreferences(File, FileCreationMode.Private)!.GetString(ChannelKey, null);
        }
        catch (Java.Lang.ClassCastException)
        {
            // 偏好值被写成非字符串类型时视为未保存，回退到按版本号推导。
            stored = null;
        }

        return ReleaseEndpoints.ResolveEffectiveChannel(stored, TryReadAppVersionName(context));
    }

    /// <summary>
    ///     安全读取当前应用 <c>VersionName</c>：Android 13（API 33）及以上使用新的标志位重载，低版本走旧重载；
    ///     任何常见异常都回退为 <c>null</c>，由调用方按正式版本处理。
    /// </summary>
    private static string? TryReadAppVersionName(Context context)
    {
        try
        {
            var packageManager = context.PackageManager;
            var packageName = context.PackageName;
            if (packageManager is null || string.IsNullOrWhiteSpace(packageName))
                return null;

            var info = OperatingSystem.IsAndroidVersionAtLeast(33)
                           ? packageManager.GetPackageInfo(packageName, PackageManager.PackageInfoFlags.Of(0L))
                           : packageManager.GetPackageInfo(packageName, 0);
            return info?.VersionName;
        }
        catch (PackageManager.NameNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is Java.Lang.Exception or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static void SetUpdateChannel(Context context, string channel)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutString(ChannelKey, channel == "preview" ? "preview" : "stable");
        editor.Apply();
    }

    /// <summary>启动 / 回到前台时是否静默检查签名通道清单（默认开启；只读拉取清单，不自动安装）。</summary>
    public static bool AutoCheckUpdatesEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(AutoCheckKey, true);
    }

    public static void SetAutoCheckUpdatesEnabled(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(AutoCheckKey, enabled);
        editor.Apply();
    }

    public static long LastAutoCheckUtcMs(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetLong(LastAutoCheckKey, 0L);
    }

    public static void SetLastAutoCheckUtcMs(Context context, long utcMs)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutLong(LastAutoCheckKey, utcMs);
        editor.Apply();
    }

    /// <summary>
    ///     5A：回到 App 时是否在后台静默启动 DSH（默认开启）。仍受低电量（≤15% 未充电）、省电模式、
    ///     温控阶梯与“用户按过停止”约束；用户可随时在「更多 → 运行环境」关闭。失败只写操作日志。
    /// </summary>
    public static bool EagerWarmupEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(EagerWarmupKey, true);
    }

    public static void SetEagerWarmupEnabled(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(EagerWarmupKey, enabled);
        editor.Apply();
    }

    /// <summary>
    ///     读取「用户是否显式停止过 DSH」的持久化偏好；键类型损坏时按 <see langword="false" /> 兜底，不阻断冷启动。
    /// </summary>
    public static bool IsUserStoppedExplicit(Context context)
    {
        try
        {
            return context.GetSharedPreferences(File, FileCreationMode.Private)!
                          .GetBoolean(UserStoppedExplicitKey, false);
        }
        catch (Java.Lang.ClassCastException)
        {
            return false;
        }
    }

    /// <summary>写入「用户是否显式停止过 DSH」的持久化偏好。</summary>
    public static void SetUserStoppedExplicit(Context context, bool stopped)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(UserStoppedExplicitKey, stopped);
        editor.Apply();
    }

    /// <summary>PR-05 N-05-05: 仅记录用户是否已关闭只读升级迁移横幅（布尔偏好，不含任何路径或凭据内容）。</summary>
    public static bool WebInventoryDismissed(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean
            (WebInventoryDismissedKey, false);
    }

    public static void SetWebInventoryDismissed(Context context, bool dismissed)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(WebInventoryDismissedKey, dismissed);
        editor.Apply();
    }

    /// <summary>ADR-0031 电源约束：低电量（≤15% 且未充电）或省电模式下不预热，把决定交给用户。</summary>
    public static (bool LowBattery, bool PowerSave) WarmupPower(Context context)
    {
        var power = (PowerManager?)context.GetSystemService(Context.PowerService);
        var battery = (BatteryManager?)context.GetSystemService(Context.BatteryService);
        var capacity = battery?.GetIntProperty((int)BatteryProperty.Capacity) ?? 100;
        var charging = battery?.IsCharging ?? true;
        return (capacity <= 15 && !charging, power?.IsPowerSaveMode ?? false);
    }

    public static bool ShouldAutoCheckUpdates(Context context, DateTimeOffset nowUtc)
    {
        if (!AutoCheckUpdatesEnabled(context)) return false;
        var lastMs = LastAutoCheckUtcMs(context);
        return nowUtc.ToUnixTimeMilliseconds() - lastMs >= (long)AutoCheckInterval.TotalMilliseconds;
    }

    /// <summary>
    ///     ADR-0032: the LAN permission is offered once, on the first DSH start. Afterwards the prompt does not reappear on
    ///     every start - the "更多 → 局域网访问" row is the explicit way back (a system dialog the user keeps dismissing is
    ///     not a feature).
    /// </summary>
    public static bool LanPermissionAsked(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(LanAskedKey, false);
    }

    public static void SetLanPermissionAsked(Context context, bool asked)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(LanAskedKey, asked);
        editor.Apply();
    }

    /// <summary>
    ///     是否启用 Material You 壁纸动态取色。默认关闭，避免医院灰绿等壁纸把品牌色盘染成不可控色调；
    ///     关闭时始终使用 colors.xml 中的 Graphite 中性品牌色盘。
    /// </summary>
    public static bool DynamicColorEnabled(Context context)
    {
        return context.GetSharedPreferences(File, FileCreationMode.Private)!.GetBoolean(DynamicColorKey, false);
    }

    public static void SetDynamicColorEnabled(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(DynamicColorKey, enabled);
        editor.Apply();
    }

    /// <summary>
    ///     读取外观模式偏好。仅接受 system / light / dark，未知或缺失值安全兜底为 system（跟随系统）。
    /// </summary>
    public static string ThemeMode(Context context)
    {
        var value = context.GetSharedPreferences(File, FileCreationMode.Private)!.GetString
            (ThemeModeKey, ThemeModeSystem);
        return value is ThemeModeLight or ThemeModeDark ? value : ThemeModeSystem;
    }

    /// <summary>写入外观模式偏好；非法值统一落回 system，保证持久化内容始终可解析。</summary>
    public static void SetThemeMode(Context context, string mode)
    {
        var normalized = mode is ThemeModeLight or ThemeModeDark ? mode : ThemeModeSystem;
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutString(ThemeModeKey, normalized);
        editor.Apply();
    }

    public static bool FullWebUiCompatEnabled(Context context)
    {
        return ReadWebUiPreferences(context).Requested == WebUiMode.Compatible;
    }

    private const string BrowserOwner = "webui_confirmed_browser";

    // 单次原子提交记录用户显式选择：启用浏览器时写入 "browser"，显式退回原生时写入 "native"，
    // 避免干净安装默认进入浏览器的行为在用户显式退出后失效；旧布尔键保持为回退目标。
    public static bool CommitBrowser(Context context, bool enabled)
    {
        using var edit = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        if (enabled) edit.PutString(BrowserOwner, WebUiPreferences.Key(WebUiMode.Browser));
        else edit.PutString(BrowserOwner, WebUiPreferences.Key(WebUiMode.Native));
        return edit.Commit();
    }

    public static WebUiPreferences ReadWebUiPreferences(Context context)
    {
        var prefs = context.GetSharedPreferences(File, FileCreationMode.Private)!;

        var hasBrowserOwner = prefs.Contains(BrowserOwner);
        var hasLegacyFull = prefs.Contains(FullWebUiCompatKey);

        // 两个键各自独立容错：一个键类型不符时只把该键按损坏处理，不连带丢弃另一个合法键。
        string? browser = null;
        var browserOwnerValid = false;
        if (hasBrowserOwner)
        {
            try
            {
                var value = prefs.GetString(BrowserOwner, null);
                // 合法值仅接受 "browser" 或 "native"；类型不符或未知字符串均按损坏处理。
                if (value == WebUiPreferences.Key(WebUiMode.Browser) ||
                    value == WebUiPreferences.Key(WebUiMode.Native))
                {
                    browser = value;
                    browserOwnerValid = true;
                }
            }
            catch (Java.Lang.ClassCastException)
            {
                browser = null;
            }
        }

        bool legacyFull = false;
        if (hasLegacyFull)
        {
            try
            {
                // 类型不符（如写入 string/int）会抛 ClassCastException，按关闭兜底。
                legacyFull = prefs.GetBoolean(FullWebUiCompatKey, false);
            }
            catch (Java.Lang.ClassCastException)
            {
                legacyFull = false;
            }
        }

        // 1. 存在合法归属键（"browser" / "native"）：按显式归属恢复。
        if (browserOwnerValid) return WebUiPreferences.Restore(legacyFull, browser, browser);

        // 2. 旧版兼容开关已显式保存：保持 true -> Compatible、false -> Native 的旧语义。
        if (hasLegacyFull) return WebUiPreferences.Restore(legacyFull, null, null);

        // 4. 归属键存在但值/类型损坏且旧键不存在：回退到 Native，不崩溃。
        if (hasBrowserOwner) return WebUiPreferences.Restore(false, null, null);

        // 3. 两个键均不存在（干净安装默认，ADR-0055）：默认进入 WebUiMode.Browser。
        return WebUiPreferences.Restore
            (false, WebUiPreferences.Key(WebUiMode.Browser), WebUiPreferences.Key(WebUiMode.Browser));
    }

    public static void SetFullWebUiCompatEnabled(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(FullWebUiCompatKey, enabled);
        editor.Apply();
    }

    /// <summary>
    ///     对话页插件槽开关（状态胶囊 / 快捷托盘 / 工具富卡片，ADR-0046）：默认开启；
    ///     用户显式关闭后严格返回 <see langword="false" />。原生面板已转正（ADR-0048），不再由该开关控制。
    ///     旧实验键 <c>exp_plugin_sdui_enabled</c> 已废弃：读取时只做一次删除清理，不再把其值迁移到新键，
    ///     避免升级用户被历史关闭状态长期压制。
    ///     仅影响界面展示与只读消费，不改变任何权限审批、写操作门禁或宿主安全策略。
    /// </summary>
    public static bool ChatPluginSlotsEnabled(Context context)
    {
        var prefs = context.GetSharedPreferences(File, FileCreationMode.Private)!;

        // 旧实验键已废弃：仅清理，不参与取值。
        if (prefs.Contains(LegacyExperimentalSduiKey))
        {
            var cleanup = prefs.Edit()!;
            cleanup.Remove(LegacyExperimentalSduiKey);
            cleanup.Apply();
        }

        return prefs.GetBoolean(ChatPluginSlotsKey, true);
    }

    /// <summary>写入对话页插件槽开关偏好；关闭后聊天页立即隐藏全部插件槽。</summary>
    public static void SetChatPluginSlotsEnabled(Context context, bool enabled)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        editor.PutBoolean(ChatPluginSlotsKey, enabled);
        editor.Apply();
    }

    /// <summary>
    ///     读取最近一次选中的第三方插件包名（底栏紧凑胶囊 / 快捷弹层使用）。
    ///     没有记录、值为空白或已被清除时返回 <see langword="null" />，由调用方回退到默认排序。
    /// </summary>
    public static string? ChatPluginLastSelectedPackage(Context context)
    {
        var value = context.GetSharedPreferences(File, FileCreationMode.Private)!
                           .GetString(ChatPluginLastSelectedPackageKey, null);
        return string.IsNullOrWhiteSpace(value) ? null : value!.Trim();
    }

    /// <summary>
    ///     记录最近一次选中的第三方插件包名：写入去首尾空白后的包名；传入空值/空白时移除该键，
    ///     使下次读取回退到默认排序，而不是被一个空字符串长期占用首选位置。
    /// </summary>
    public static void SetChatPluginLastSelectedPackage(Context context, string? packageName)
    {
        var editor = context.GetSharedPreferences(File, FileCreationMode.Private)!.Edit()!;
        var normalized = packageName?.Trim();
        if (string.IsNullOrEmpty(normalized))
            editor.Remove(ChatPluginLastSelectedPackageKey);
        else
            editor.PutString(ChatPluginLastSelectedPackageKey, normalized);
        editor.Apply();
    }

    /// <summary>
    ///     把外观模式偏好映射到 AppCompat 的默认夜间模式。Application 启动时调用一次即可覆盖后续 Activity。
    /// </summary>
    public static void ApplyThemeMode(Context context)
    {
        AppCompatDelegate.DefaultNightMode = ThemeMode(context) switch
                                             {
                                                 ThemeModeLight => AppCompatDelegate.ModeNightNo,
                                                 ThemeModeDark  => AppCompatDelegate.ModeNightYes,
                                                 _              => AppCompatDelegate.ModeNightFollowSystem
                                             };
    }
}
