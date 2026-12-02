#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using AndroidX.Core.View;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;
using Google.Android.Material.BottomSheet;
using Google.Android.Material.Button;
using Google.Android.Material.MaterialSwitch;
using System.Globalization;

#endregion

namespace DshMobile.App.Terminal;

/// <summary>
///     The terminal screen (ADR-0041 PR-TERM-5): a single 48dp toolbar whose centre is a session pill, a status banner
///     with a
///     reopen action, the terminal canvas with breathing padding and a flat 38dp extra-keys bar.
/// </summary>
[Activity
    (
        Label = "@string/terminal_title",
        Theme = "@style/Theme.DshMobile",
        WindowSoftInputMode = SoftInput.AdjustResize,
        ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.Keyboard
                             | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.FontScale
    )]
public sealed class TerminalActivity : DshActivity
{
    private const float MinTextSize = 8f;
    private const float MaxTextSize = 24f;

    private readonly TerminalOutputRouter _output = new();
    private bool _alt;
    private MaterialButton? _altButton;
    private bool _altLocked;
    private int _chromeForeground = unchecked((int)0xffe2e6ec);
    private bool _ctrl;
    private MaterialButton? _ctrlButton;
    private bool _ctrlLocked;
    private View _keysDivider = null!;
    private View _keysScroll = null!;
    private long _lastAltTap;
    private long _lastCtrlTap;
    private View _pillDot = null!;
    private TextView _pillTitle = null!;
    private Timer? _repeatTimer;
    private RuntimeCoordinator _runtime = null!;
    private TerminalSession? _session;
    private TextView _status = null!;
    private MaterialButton _statusAction = null!;
    private LinearLayout _statusBanner = null!;
    private bool _syncingModifiers;
    private TerminalView _terminal = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_terminal, ResourceConstant.String.terminal_title);
        // The session pill already names the terminal; an extra toolbar title reads as "终端 · 终端 1".
        Toolbar.Title = string.Empty;
        ApplyImeInsets();

        _runtime = DshMobileApplication.Current.Bridge.Runtime;
        _terminal = FindViewById<TerminalView>(ResourceConstant.Id.terminal_view)!;
        _status = FindViewById<TextView>(ResourceConstant.Id.terminal_status)!;
        _statusBanner = FindViewById<LinearLayout>(ResourceConstant.Id.terminal_status_banner)!;
        _statusAction = FindViewById<MaterialButton>(ResourceConstant.Id.terminal_status_action)!;
        _pillTitle = FindViewById<TextView>(ResourceConstant.Id.terminal_session_title)!;
        _pillDot = FindViewById(ResourceConstant.Id.terminal_session_dot)!;
        _keysScroll = FindViewById(ResourceConstant.Id.terminal_keys_scroll)!;
        _keysDivider = FindViewById(ResourceConstant.Id.terminal_keys_divider)!;

        _terminal.ApplyTextSize(UiPrefs.TerminalTextSizeSp(this));
        var theme = UiPrefs.GetTerminalTheme(this);
        _terminal.ApplyTheme(theme);
        ApplyChrome(theme);
        _terminal.CtrlActive = _ctrl;
        _terminal.AltActive = _alt;
        ApplyKeysVisibility(UiPrefs.TerminalKeysVisible(this));
        _terminal.ApplySemanticHighlighting(UiPrefs.TerminalSemanticHighlight(this));
        BuildKeyBar();

        // The guest $PATH index is scanned off the UI thread; until it lands the command slot stays neutral.
        _ = LoadKnownCommandsAsync();

        _terminal.ModifiersConsumed += () =>
        {
            ClearStickyIfUnlocked();
            SyncModifiers();
        };
        _terminal.TextSizeChangeRequested += sizeSp => UiPrefs.SetTerminalTextSizeSp(this, sizeSp);

        _output.TitleUpdated += title => RunOnUiThread(() => _pillTitle.Text = BuildPillText(title));
        _output.ClipboardWriteRequested += text =>
        {
            var clipboard = (ClipboardManager)GetSystemService(ClipboardService)!;
            clipboard.PrimaryClip = ClipData.NewPlainText("terminal", text);
        };
        _output.BellRung += () => _terminal.PerformHapticFeedback(FeedbackConstants.VirtualKey);

        Toolbar.InflateMenu(ResourceConstant.Menu.terminal_toolbar);
        Toolbar.MenuItemClick += (_, e) => _ = HandleMenuAsync(e.Item?.ItemId ?? 0);
        FindViewById(ResourceConstant.Id.terminal_session_pill)!.Click += (_, _) => ShowSessionsSheet();
        _statusAction.Click += (_, _) => _ = OpenAsync();

        var active = _runtime.Terminals.Active;
        if (active is not null)
            Attach(active);
        else
            _terminal.Post(() => _ = OpenAsync());
    }

    protected override void OnDestroy()
    {
        CancelRepeat();
        _session?.Changed -= OnSessionChanged;
        _terminal.Detach();
        _output.Session = null;
        base.OnDestroy();
    }

    /// <summary>IME insets like ChatActivity: keys bar hugs the keyboard, no double gesture-bar gap.</summary>
    private void ApplyImeInsets()
    {
        var root = FindViewById(ResourceConstant.Id.screen_root)!;
        ViewCompat.SetOnApplyWindowInsetsListener
            (
             root, new Edges.Listener
                 ((v, insets) =>
                  {
                      var bars = insets.GetInsets
                          (WindowInsetsCompat.Type.SystemBars() | WindowInsetsCompat.Type.DisplayCutout())!;
                      var ime = insets.GetInsets(WindowInsetsCompat.Type.Ime())!;
                      v.SetPadding(bars.Left, bars.Top, bars.Right, Math.Max(bars.Bottom, ime.Bottom));
                      return insets;
                  }
                 )
            );
    }

    /// <summary>
    ///     Feeds the highlighting overlay the guest <c>$PATH</c> executable names so a misspelled command can be red. A
    ///     missing runtime or a remote session leaves the set empty, which the lexer treats as "unknown, never guess".
    /// </summary>
    private async Task LoadKnownCommandsAsync()
    {
        IReadOnlySet<string>? commands = null;
        try
        {
            commands = await _runtime.GetTerminalKnownCommandsAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            commands = null;
        }

        RunOnUiThread
            (() =>
             {
                 if (IsFinishing || IsDestroyed) return;

                 _terminal.ApplyKnownCommands(commands);
             }
            );
    }

    private async Task OpenAsync()
    {
        _statusBanner.Visibility = ViewStates.Visible;
        _statusAction.Visibility = ViewStates.Gone;
        _status.Text = GetString(ResourceConstant.String.terminal_status_starting);

        var opened = await _runtime.OpenTerminalAsync(_output);
        if (opened.Session is not { } session)
        {
            RunOnUiThread
                (() =>
                 {
                     _status.Text = opened.ErrorCode ?? "TERMINAL_OPEN_FAILED";
                     _statusAction.Visibility = ViewStates.Visible;
                 }
                );
            return;
        }

        RunOnUiThread(() => Attach(session));
    }

    private void Attach(TerminalSession session)
    {
        _session?.Changed -= OnSessionChanged;
        _session = session;
        _output.Session = session;
        session.Changed += OnSessionChanged;
        _terminal.Attach(session);
        _pillDot.Background = Dot(session.State == TerminalSessionState.Running ? "#34A853" : "#9AA0A6");
        _pillTitle.Text = BuildPillText(null);
        _statusBanner.Visibility = ViewStates.Gone;
        _terminal.ApplySize();
    }

    private string BuildPillText(string? remoteTitle)
    {
        var ordinal = _session?.Ordinal ?? 1;
        var baseText = string.Format
            (CultureInfo.CurrentCulture, GetString(ResourceConstant.String.terminal_session_format), ordinal);
        return string.IsNullOrWhiteSpace(remoteTitle) ? baseText : baseText + " · " + remoteTitle;
    }

    private void OnSessionChanged(TerminalSession session)
    {
        RunOnUiThread
            (() =>
             {
                 var running = session.State == TerminalSessionState.Running;
                 _pillDot.Background = Dot(running ? "#34A853" : "#9AA0A6");

                 if (running)
                 {
                     _statusBanner.Visibility = ViewStates.Gone;
                     return;
                 }

                 var exit = session.Exit;
                 var suffix = exit is { } e
                                  ? e.Signaled
                                        ? e.Signal is null ? "disconnected" : "signal " + e.Signal
                                        : e.ExitCode?.ToString(CultureInfo.InvariantCulture)
                                  : "?";
                 _statusBanner.Visibility = ViewStates.Visible;
                 _status.Text = GetString(ResourceConstant.String.terminal_status_exited) + " " + suffix;
                 _statusAction.Visibility = ViewStates.Visible;
             }
            );
    }

    private async Task HandleMenuAsync(int itemId)
    {
        switch (itemId)
        {
            case ResourceConstant.Id.terminal_menu_new:
                await OpenAsync();
                break;

            case ResourceConstant.Id.terminal_menu_paste:
                PasteClipboard();
                break;

            case ResourceConstant.Id.terminal_menu_display:
                ShowDisplaySheet();
                break;

            case ResourceConstant.Id.terminal_menu_keys:
            {
                var visible = !UiPrefs.TerminalKeysVisible(this);
                UiPrefs.SetTerminalKeysVisible(this, visible);
                ApplyKeysVisibility(visible);
                break;
            }

            case ResourceConstant.Id.terminal_menu_clear:
                _terminal.SendText("\u001b[2J\u001b[3J\u001b[H");
                break;

            case ResourceConstant.Id.terminal_menu_close:
            {
                if (_session is not { } closing)
                {
                    Finish();
                    return;
                }

                await _runtime.CloseTerminalAsync(closing.Id);
                var next = _runtime.Terminals.Active;
                if (next is not null)
                    Attach(next);
                else
                    Finish();

                break;
            }
        }
    }

    private void ShowSessionsSheet()
    {
        var sheet = new BottomSheetDialog(this);
        var content = LayoutInflater.From(this)!.Inflate(ResourceConstant.Layout.sheet_terminal_sessions, null)!;
        var list = content.FindViewById<LinearLayout>(ResourceConstant.Id.terminal_sessions_list)!;
        foreach (var session in _runtime.Terminals.Sessions)
        {
            var row = LayoutInflater.From(this)!.Inflate(ResourceConstant.Layout.view_setting_nav_row, list, false)!;
            var subtitle = session.State == TerminalSessionState.Running
                               ? "pid " + session.Pid.ToString(CultureInfo.InvariantCulture)
                               : GetString(ResourceConstant.String.terminal_status_exited);
            var captured = session;
            Rows.BindNavRow
                (
                 row, ResourceConstant.Drawable.ic_terminal, BuildPillTextFor(captured), subtitle, () =>
                 {
                     _runtime.Terminals.Activate(captured.Id);
                     Attach(captured);
                     sheet.Dismiss();
                 }
                );
            list.AddView(row);
        }

        content.FindViewById<MaterialButton>(ResourceConstant.Id.terminal_sessions_new)!.Click += (_, _) =>
        {
            sheet.Dismiss();
            _ = OpenAsync();
        };
        sheet.SetContentView(content);
        sheet.Show();
    }

    private string BuildPillTextFor(TerminalSession session)
    {
        return string.Format
            (
             CultureInfo.CurrentCulture, GetString(ResourceConstant.String.terminal_session_format),
             session.Ordinal
            );
    }

    private void ShowDisplaySheet()
    {
        var sheet = new BottomSheetDialog(this);
        var content = LayoutInflater.From(this)!.Inflate(ResourceConstant.Layout.sheet_terminal_display, null)!;
        var group = content.FindViewById<RadioGroup>(ResourceConstant.Id.terminal_display_theme)!;
        var label = content.FindViewById<TextView>(ResourceConstant.Id.terminal_font_label)!;
        var seek = content.FindViewById<SeekBar>(ResourceConstant.Id.terminal_font_seek)!;

        switch (UiPrefs.GetTerminalTheme(this))
        {
            case TerminalTheme.Light:
                group.Check(ResourceConstant.Id.terminal_theme_light);
                break;
            case TerminalTheme.Oled:
                group.Check(ResourceConstant.Id.terminal_theme_oled);
                break;
            default:
                group.Check(ResourceConstant.Id.terminal_theme_dark);
                break;
        }

        group.CheckedChange += (_, e) =>
        {
            var theme = e.CheckedId switch
                        {
                            ResourceConstant.Id.terminal_theme_light => TerminalTheme.Light,
                            ResourceConstant.Id.terminal_theme_oled  => TerminalTheme.Oled,
                            _                                        => TerminalTheme.Dark
                        };
            UiPrefs.SetTerminalTheme(this, theme);
            _terminal.ApplyTheme(theme);
            ApplyChrome(theme);
        };

        var semantic = content.FindViewById<MaterialSwitch>(ResourceConstant.Id.terminal_display_semantic)!;
        semantic.Checked = UiPrefs.TerminalSemanticHighlight(this);
        semantic.CheckedChange += (_, e) =>
        {
            UiPrefs.SetTerminalSemanticHighlight(this, e.IsChecked);
            _terminal.ApplySemanticHighlighting(e.IsChecked);
        };

        var current = Math.Clamp((int)UiPrefs.TerminalTextSizeSp(this), 8, 24);
        seek.Progress = current - 8;
        label.Text = string.Format
            (CultureInfo.CurrentCulture, GetString(ResourceConstant.String.terminal_font_format), current);
        seek.ProgressChanged += (_, e) =>
        {
            if (!e.FromUser) return;

            var size = Math.Clamp(8 + e.Progress, 8, 24);
            label.Text = string.Format
                (CultureInfo.CurrentCulture, GetString(ResourceConstant.String.terminal_font_format), size);
            UiPrefs.SetTerminalTextSizeSp(this, size);
            _terminal.ApplyTextSize(size);
        };

        sheet.SetContentView(content);
        sheet.Show();
    }

    private void BuildKeyBar()
    {
        BindKey(ResourceConstant.Id.terminal_key_esc, () => SendText("\u001b"));
        BindKey(ResourceConstant.Id.terminal_key_tab, () => SendText("\t"));
        _ctrlButton = FindViewById<MaterialButton>(ResourceConstant.Id.terminal_key_ctrl)!;
        _ctrlButton.Click += (_, _) =>
        {
            ToggleSticky(ref _ctrl, ref _ctrlLocked, ref _lastCtrlTap, _ctrlButton);
            SyncModifiers();
        };
        _altButton = FindViewById<MaterialButton>(ResourceConstant.Id.terminal_key_alt)!;
        _altButton.Click += (_, _) =>
        {
            ToggleSticky(ref _alt, ref _altLocked, ref _lastAltTap, _altButton);
            SyncModifiers();
        };
        ApplyModifierVisual(_ctrlButton, _ctrl, _ctrlLocked);
        ApplyModifierVisual(_altButton, _alt, _altLocked);

        BindKey(ResourceConstant.Id.terminal_key_slash, () => SendText("/"));
        BindKey(ResourceConstant.Id.terminal_key_minus, () => SendText("-"));
        BindKey(ResourceConstant.Id.terminal_key_pipe, () => SendText("|"));
        BindRepeatKey(ResourceConstant.Id.terminal_key_up, () => SendKey(Keycode.DpadUp));
        BindRepeatKey(ResourceConstant.Id.terminal_key_down, () => SendKey(Keycode.DpadDown));
        BindRepeatKey(ResourceConstant.Id.terminal_key_left, () => SendKey(Keycode.DpadLeft));
        BindRepeatKey(ResourceConstant.Id.terminal_key_right, () => SendKey(Keycode.DpadRight));
        BindKey(ResourceConstant.Id.terminal_key_home, () => SendKey(Keycode.MoveHome));
        BindKey(ResourceConstant.Id.terminal_key_end, () => SendKey(Keycode.MoveEnd));
        BindKey(ResourceConstant.Id.terminal_key_pgup, () => SendKey(Keycode.PageUp));
        BindKey(ResourceConstant.Id.terminal_key_pgdn, () => SendKey(Keycode.PageDown));
    }

    private void BindKey(int id, Action action)
    {
        var button = FindViewById<Button>(id)!;
        button.Click += (_, _) =>
        {
            action();
            ClearStickyIfUnlocked();
            SyncModifiers();
        };
    }

    private void BindRepeatKey(int id, Action action)
    {
        var button = FindViewById<Button>(id)!;
        button.Click += (_, _) =>
        {
            action();
            ClearStickyIfUnlocked();
            SyncModifiers();
        };
        button.LongClick += (_, e) =>
        {
            StartRepeat(action);
            e.Handled = true;
        };
        button.Touch += (_, e) =>
        {
            if (e.Event?.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel) CancelRepeat();
        };
    }

    private void StartRepeat(Action action)
    {
        CancelRepeat();
        _repeatTimer = new Timer
            (
             _ =>
             {
                 try
                 {
                     action();
                 }
                 catch (Exception)
                 {
                     // A repeat tick must never take the process down.
                 }
             }, null, 300, 80
            );
    }

    private void CancelRepeat()
    {
        _repeatTimer?.Dispose();
        _repeatTimer = null;
    }

    private void SendText(string text)
    {
        _terminal.SendText(text);
    }

    private void SendKey(Keycode keyCode)
    {
        if (_session is not { } session) return;

        var modifiers = KeyHandler.Modifiers(_ctrl, _alt);
        var (cursorApplication, keypadApplication) = session.ReadLocked
            (em => (em.CursorApplicationMode, em.KeypadApplicationMode));
        var sequence = KeyHandler.GetCode((int)keyCode, modifiers, cursorApplication, keypadApplication);
        if (sequence is not null) _terminal.SendText(sequence);
    }

    private void PasteClipboard()
    {
        var clipboard = (ClipboardManager)GetSystemService(ClipboardService)!;
        var text = clipboard.PrimaryClip?.GetItemAt(0)?.CoerceToText(this);
        if (!string.IsNullOrEmpty(text)) _terminal.SendText(text);
    }

    /// <summary>Keeps the keys bar and divider in the terminal's own palette so a dark canvas is not framed by white bars.</summary>
    private void ApplyChrome(TerminalTheme theme)
    {
        var keyBar = theme switch
                     {
                         TerminalTheme.Light => "#F7F8FA",
                         TerminalTheme.Oled  => "#000000",
                         _                   => "#141619"
                     };
        _keysScroll.BackgroundTintList = ColorStateList.ValueOf(Color.ParseColor(keyBar));
        _keysDivider.BackgroundTintList = ColorStateList.ValueOf
            (new Color(ThemeColor(ResourceConstant.Attribute.colorOutlineVariant)));

        // Key labels must contrast with the key bar, not with the app theme (a dark canvas under a light app).
        _chromeForeground = theme == TerminalTheme.Light
                                ? ThemeColor(ResourceConstant.Attribute.colorOnSurface)
                                : unchecked((int)0xffe2e6ec);
        var keys = FindViewById<LinearLayout>(ResourceConstant.Id.terminal_keys)!;
        for (var i = 0; i < keys.ChildCount; i++)
            if (keys.GetChildAt(i) is TextView label)
                label.SetTextColor(new Color(_chromeForeground));

        ApplyModifierVisual(_ctrlButton, _ctrl, _ctrlLocked);
        ApplyModifierVisual(_altButton, _alt, _altLocked);
    }

    private void ApplyKeysVisibility(bool visible)
    {
        _keysScroll.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;
        _keysDivider.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;
    }

    private void ToggleSticky(ref bool sticky, ref bool locked, ref long lastTap, MaterialButton? button)
    {
        var now = Environment.TickCount64;
        if (now - lastTap < 400)
        {
            locked = !locked;
            sticky = locked;
        }
        else
        {
            sticky = !sticky;
        }

        lastTap = now;
        ApplyModifierVisual(button, sticky, locked);
    }

    private void ApplyModifierVisual(MaterialButton? button, bool active, bool locked)
    {
        if (button is null) return;

        var background = locked
                             ? ThemeColor(ResourceConstant.Attribute.colorPrimary)
                             : active
                                 ? ThemeColor(ResourceConstant.Attribute.colorSecondaryContainer)
                                 : Color.Transparent;
        button.BackgroundTintList = ColorStateList.ValueOf(new Color(background));
        button.SetTextColor
            (
             locked
                 ? new Color(ThemeColor(ResourceConstant.Attribute.colorOnPrimary))
                 : new Color(_chromeForeground)
            );
    }

    private static GradientDrawable Dot(string colorHex)
    {
        var dot = new GradientDrawable();
        dot.SetCornerRadius(8);
        dot.SetColor(Color.ParseColor(colorHex));
        return dot;
    }

    private int ThemeColor(int attr)
    {
        var value = new TypedValue();
        Theme!.ResolveAttribute(attr, value, true);
        return value.Data;
    }

    private void SyncModifiers()
    {
        _syncingModifiers = true;
        _terminal.CtrlActive = _ctrl;
        _terminal.AltActive = _alt;
        _syncingModifiers = false;
    }

    private void ClearStickyIfUnlocked()
    {
        if (!_ctrlLocked) _ctrl = false;

        if (!_altLocked) _alt = false;

        ApplyModifierVisual(_ctrlButton, _ctrl, _ctrlLocked);
        ApplyModifierVisual(_altButton, _alt, _altLocked);
    }
}
