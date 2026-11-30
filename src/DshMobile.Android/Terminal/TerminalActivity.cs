using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;

namespace DshMobile.App.Terminal;

/// <summary>
/// The terminal screen (ADR-0041 PR-TERM-5): hosts a <see cref="TerminalView"/> for the coordinator's active session,
/// an extra-keys bar and the session menu. Sessions live in <c>RuntimeCoordinator.Terminals</c>, so rotation keeps them
/// alive and closing this screen never kills a shell.
/// </summary>
[Activity(
    Label = "@string/terminal_title",
    Theme = "@style/Theme.DshMobile",
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.Keyboard
        | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode | ConfigChanges.FontScale)]
public sealed class TerminalActivity : DshActivity
{
    private static readonly float[] FontSizes = [8f, 10f, 12f, 14f, 16f, 20f, 24f];

    private readonly TerminalOutputRouter _output = new();
    private RuntimeCoordinator _runtime = null!;
    private TerminalView _terminal = null!;
    private TextView _status = null!;
    private LinearLayout _keys = null!;
    private TerminalSession? _session;
    private Button? _ctrlButton;
    private Button? _altButton;
    private bool _ctrl;
    private bool _alt;
    private bool _ctrlLocked;
    private bool _altLocked;
    private long _lastCtrlTap;
    private long _lastAltTap;
    private System.Threading.Timer? _repeatTimer;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(Resource.Layout.activity_terminal, Resource.String.terminal_title);

        _runtime = DshMobileApplication.Current.Bridge.Runtime;
        _terminal = FindViewById<TerminalView>(Resource.Id.terminal_view)!;
        _status = FindViewById<TextView>(Resource.Id.terminal_status)!;
        _keys = FindViewById<LinearLayout>(Resource.Id.terminal_keys)!;

        _terminal.ApplyTextSize(UiPrefs.TerminalTextSizeSp(this));
        _terminal.ApplyTheme(UiPrefs.GetTerminalTheme(this));
        ApplyKeysVisibility(UiPrefs.TerminalKeysVisible(this));
        BindKeyBar();

        _output.TitleUpdated += title => RunOnUiThread(() => Toolbar.Title = title);
        _output.ClipboardWriteRequested += text =>
        {
            var clipboard = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
            clipboard.PrimaryClip = ClipData.NewPlainText("terminal", text);
        };
        _output.BellRung += () => _terminal.PerformHapticFeedback(FeedbackConstants.VirtualKey);

        Toolbar.InflateMenu(Resource.Menu.terminal_toolbar);
        Toolbar.MenuItemClick += (_, e) => _ = HandleMenuAsync(e.Item?.ItemId ?? 0);

        var active = _runtime.Terminals.Active;
        if (active is not null)
        {
            Attach(active);
        }
        else
        {
            _terminal.Post(() => _ = OpenAsync());
        }
    }

    protected override void OnDestroy()
    {
        CancelRepeat();
        _session?.Changed -= OnSessionChanged;
        _terminal.Detach();
        _output.Session = null;
        base.OnDestroy();
    }

    private async Task OpenAsync()
    {
        _status.Visibility = ViewStates.Visible;
        _status.Text = GetString(Resource.String.terminal_starting);

        var opened = await _runtime.OpenTerminalAsync(_output);
        if (opened.Session is not { } session)
        {
            _status.Text = opened.ErrorCode ?? "TERMINAL_OPEN_FAILED";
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
        Toolbar.Title = GetString(Resource.String.terminal_title) + " " + session.Ordinal;
        _status.Visibility = ViewStates.Gone;
        _terminal.ApplySize();
    }

    private void OnSessionChanged(TerminalSession session)
    {
        RunOnUiThread(() =>
        {
            if (session.State == TerminalSessionState.Exited)
            {
                var exit = session.Exit;
                var suffix = exit is { } e
                    ? (e.Signaled ? "signal " + e.Signal : e.ExitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture))
                    : "?";
                _status.Visibility = ViewStates.Visible;
                _status.Text = GetString(Resource.String.terminal_exited) + " " + suffix;
            }
        });
    }

    private async Task HandleMenuAsync(int itemId)
    {
        switch (itemId)
        {
            case Resource.Id.terminal_menu_new:
                if (_runtime.Terminals.Count >= TerminalSessions.MaxSessions)
                {
                    _status.Visibility = ViewStates.Visible;
                    _status.Text = TerminalErrorCodes.LimitReached;
                    return;
                }

                await OpenAsync();
                break;

            case Resource.Id.terminal_menu_close:
            {
                if (_session is not { } closing)
                {
                    Finish();
                    return;
                }

                await _runtime.CloseTerminalAsync(closing.Id);
                var next = _runtime.Terminals.Active;
                if (next is not null)
                {
                    Attach(next);
                }
                else
                {
                    Finish();
                }

                break;
            }

            case Resource.Id.terminal_menu_paste:
            {
                var clipboard = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
                var text = clipboard.PrimaryClip?.GetItemAt(0)?.CoerceToText(this)?.ToString();
                if (!string.IsNullOrEmpty(text))
                {
                    _terminal.SendText(text);
                }

                break;
            }

            case Resource.Id.terminal_menu_theme:
            {
                var next = UiPrefs.GetTerminalTheme(this) switch
                {
                    TerminalTheme.Dark => TerminalTheme.Light,
                    TerminalTheme.Light => TerminalTheme.Oled,
                    _ => TerminalTheme.Dark,
                };
                UiPrefs.SetTerminalTheme(this, next);
                _terminal.ApplyTheme(next);
                break;
            }

            case Resource.Id.terminal_menu_keys:
            {
                var visible = !UiPrefs.TerminalKeysVisible(this);
                UiPrefs.SetTerminalKeysVisible(this, visible);
                ApplyKeysVisibility(visible);
                break;
            }

            case Resource.Id.terminal_menu_font:
            {
                var current = UiPrefs.TerminalTextSizeSp(this);
                var index = Array.IndexOf(FontSizes, current);
                var next = FontSizes[(index + 1) % FontSizes.Length];
                UiPrefs.SetTerminalTextSizeSp(this, next);
                _terminal.ApplyTextSize(next);
                break;
            }
        }
    }

    private void BindKeyBar()
    {
        BindKey(Resource.Id.terminal_key_esc, () => SendText("\u001b"));
        BindKey(Resource.Id.terminal_key_tab, () => SendText("\t"));

        _ctrlButton = FindViewById<Button>(Resource.Id.terminal_key_ctrl)!;
        _ctrlButton.Click += (_, _) =>
        {
            ToggleSticky(ref _ctrl, ref _ctrlLocked, ref _lastCtrlTap, _ctrlButton);
            SyncModifiers();
        };
        _altButton = FindViewById<Button>(Resource.Id.terminal_key_alt)!;
        _altButton.Click += (_, _) =>
        {
            ToggleSticky(ref _alt, ref _altLocked, ref _lastAltTap, _altButton);
            SyncModifiers();
        };

        BindRepeatKey(Resource.Id.terminal_key_up, () => SendKey(Keycode.DpadUp));
        BindRepeatKey(Resource.Id.terminal_key_down, () => SendKey(Keycode.DpadDown));
        BindRepeatKey(Resource.Id.terminal_key_left, () => SendKey(Keycode.DpadLeft));
        BindRepeatKey(Resource.Id.terminal_key_right, () => SendKey(Keycode.DpadRight));
        BindKey(Resource.Id.terminal_key_home, () => SendKey(Keycode.MoveHome));
        BindKey(Resource.Id.terminal_key_end, () => SendKey(Keycode.MoveEnd));
        BindKey(Resource.Id.terminal_key_pgup, () => SendKey(Keycode.PageUp));
        BindKey(Resource.Id.terminal_key_pgdn, () => SendKey(Keycode.PageDown));
        BindKey(Resource.Id.terminal_key_minus, () => SendText("-"));
        BindKey(Resource.Id.terminal_key_pipe, () => SendText("|"));
        BindKey(Resource.Id.terminal_key_paste, PasteClipboard);
    }

    private void BindKey(int id, Action action)
    {
        var button = FindViewById<Button>(id)!;
        button.Click += (_, _) =>
        {
            action();
            ClearStickyIfUnlocked();
        };
    }

    private void BindRepeatKey(int id, Action action)
    {
        var button = FindViewById<Button>(id)!;
        button.Click += (_, _) =>
        {
            action();
            ClearStickyIfUnlocked();
        };
        button.LongClick += (_, e) =>
        {
            StartRepeat(action);
            e.Handled = true;
        };
        button.Touch += (_, e) =>
        {
            if (e.Event?.ActionMasked is MotionEventActions.Up or MotionEventActions.Cancel)
            {
                CancelRepeat();
            }
        };
    }

    private void StartRepeat(Action action)
    {
        CancelRepeat();
        _repeatTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                action();
            }
            catch (Exception)
            {
                // A repeat tick must never crash the UI thread's owner.
            }
        }, null, 300, 80);
    }

    private void CancelRepeat()
    {
        _repeatTimer?.Dispose();
        _repeatTimer = null;
    }

    private void SendText(string text) => _terminal.SendText(text);

    private void SendKey(Keycode keyCode)
    {
        if (_session is not { } session)
        {
            return;
        }

        var modifiers = KeyHandler.Modifiers(ctrl: _ctrl, alt: _alt);
        var (cursorApplication, keypadApplication) = session.ReadLocked(em => (em.CursorApplicationMode, em.KeypadApplicationMode));
        var sequence = KeyHandler.GetCode((int)keyCode, modifiers, cursorApplication, keypadApplication);
        if (sequence is not null)
        {
            _terminal.SendText(sequence);
        }
    }

    private void PasteClipboard()
    {
        var clipboard = (Android.Content.ClipboardManager)GetSystemService(ClipboardService)!;
        var text = clipboard.PrimaryClip?.GetItemAt(0)?.CoerceToText(this)?.ToString();
        if (!string.IsNullOrEmpty(text))
        {
            _terminal.SendText(text);
        }
    }

    private static void ToggleSticky(ref bool sticky, ref bool locked, ref long lastTap, Button? button)
    {
        var now = System.Environment.TickCount64;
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
        if (button is not null)
        {
            button.Activated = sticky;
        }
    }

    private void SyncModifiers() => _terminal.CtrlActive = _ctrl;

    private void ApplyKeysVisibility(bool visible) =>
        FindViewById(Resource.Id.terminal_keys_scroll)!.Visibility = visible ? ViewStates.Visible : ViewStates.Gone;

    private void ClearStickyIfUnlocked()
    {
        if (!_ctrlLocked)
        {
            _ctrl = false;
            if (_ctrlButton is not null)
            {
                _ctrlButton.Activated = false;
            }
        }

        if (!_altLocked)
        {
            _alt = false;
            if (_altButton is not null)
            {
                _altButton.Activated = false;
            }
        }

        SyncModifiers();
    }

}
