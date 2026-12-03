#region

using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;

#endregion

namespace DshMobile.App.Terminal;

/// <summary>
///     Terminal output sink for the Android layer (ADR-0041 PR-TERM-5): DSR/DA replies and other guest-bound bytes go back
///     through the session PTY; title, clipboard and bell events are surfaced to the Activity.
/// </summary>
public sealed class TerminalOutputRouter : TerminalOutput
{
    public TerminalSession? Session { get; set; }

    public event Action<string>? TitleUpdated;

    public event Action<string>? ClipboardWriteRequested;

    public event Action? BellRung;

    public override void Write(byte[] data, int offset, int count)
    {
        Session?.WriteAsync(new ReadOnlyMemory<byte>(data, offset, count));
    }

    public override void TitleChanged(string? oldTitle, string newTitle)
    {
        TitleUpdated?.Invoke(newTitle);
    }

    public override void OnCopyTextToClipboard(string text)
    {
        ClipboardWriteRequested?.Invoke(text);
    }

    public override void OnPasteTextFromClipboard()
    {
    }

    public override void OnBell()
    {
        BellRung?.Invoke();
    }

    public override void OnColorsChanged()
    {
    }
}
