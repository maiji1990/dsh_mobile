#region

using System.Text;

#endregion

namespace DshMobile.Core.Terminal;

/// <summary>
///     Client callbacks raised while feeding input to <see cref="TerminalEmulator" /> (port of <c>TerminalOutput.java</c>
///     ).
///     Large data never goes through JSON: bytes are written straight to the backing stream/FD by the implementation.
/// </summary>
public abstract class TerminalOutput
{
    /// <summary>Writes UTF-8 encoded text (convenience over <see cref="Write(byte[], int, int)" />).</summary>
    public void Write(string? data)
    {
        if (data is null) return;

        var bytes = Encoding.UTF8.GetBytes(data);
        Write(bytes, 0, bytes.Length);
    }

    public abstract void Write(byte[] data, int offset, int count);

    public abstract void TitleChanged(string? oldTitle, string newTitle);

    public abstract void OnCopyTextToClipboard(string text);

    public abstract void OnPasteTextFromClipboard();

    public abstract void OnBell();

    public abstract void OnColorsChanged();
}
