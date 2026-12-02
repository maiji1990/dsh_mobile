namespace DshMobile.Core.Terminal;

/// <summary>
///     OSC 52 clipboard policy (ADR-0041 N-TERM2-05): enabled by default, bounded to 64 KiB, and — when
///     <see cref="RequireForeground" /> is set — only while the host reports the terminal in the foreground.
/// </summary>
public sealed record TerminalClipboardPolicy
(
    bool Enabled = true,
    bool RequireForeground = true,
    int MaxBytes = TerminalEmulator.ClipboardMaxBytes,
    Func<bool>? IsForeground = null
)
{
    public static TerminalClipboardPolicy Default { get; } = new();

    /// <summary>Whether a decoded payload of <paramref name="byteCount" /> bytes may be written to the clipboard.</summary>
    public bool Allows(int byteCount)
    {
        return Enabled
            && byteCount > 0
            && byteCount <= MaxBytes
            && (!RequireForeground || IsForeground is null || IsForeground());
    }
}
