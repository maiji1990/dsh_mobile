using Android.App;
using Android.Views;
using DshMobile.App.Ui;
using DshMobile.Core.Terminal;

namespace DshMobile.App.Terminal;

/// <summary>
/// Host side of the OSC 52 policy (ADR-0041 N-TERM2-05): reads the user preference and reports whether the terminal's
/// activity is actually visible. The emulator owns the 64 KiB bound; this class only answers "may I write now?".
/// </summary>
public static class TerminalClipboardGate
{
    /// <summary>Policy handed to <see cref="TerminalEmulator"/>; PR-TERM-4 passes the terminal activity.</summary>
    public static TerminalClipboardPolicy Create(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return new TerminalClipboardPolicy(
            Enabled: UiPrefs.TerminalClipboardEnabled(activity),
            RequireForeground: true,
            MaxBytes: TerminalEmulator.ClipboardMaxBytes,
            IsForeground: () => IsForeground(activity));
    }

    /// <summary>Foreground here means "the terminal window is visible and the activity is alive".</summary>
    public static bool IsForeground(Activity activity)
    {
        ArgumentNullException.ThrowIfNull(activity);
        return !activity.IsFinishing
            && !activity.IsDestroyed
            && activity.Window?.DecorView?.WindowVisibility == ViewStates.Visible;
    }
}
