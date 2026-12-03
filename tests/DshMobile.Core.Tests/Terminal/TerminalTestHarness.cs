#region

using DshMobile.Core.Terminal;
using System.Text;

#endregion

namespace DshMobile.Core.Tests.Terminal;

/// <summary>Shared test double for <see cref="TerminalOutput" /> plus helpers for feeding bytes in different chunkings.</summary>
internal sealed class TerminalTestHarness : TerminalOutput
{
    private readonly StringBuilder _written = new();

    public string Written => _written.ToString();

    public int Bells { get; private set; }

    public int ClipboardWrites { get; private set; }

    public List<string> ClipboardTexts { get; } = [];

    public int ColorsChanged { get; private set; }

    public List<(string? Old, string New)> Titles { get; } = [];

    public override void Write(byte[] data, int offset, int count)
    {
        _written.Append(Encoding.UTF8.GetString(data, offset, count));
    }

    public override void TitleChanged(string? oldTitle, string newTitle)
    {
        Titles.Add((oldTitle, newTitle));
    }

    public override void OnCopyTextToClipboard(string text)
    {
        ClipboardWrites++;
        ClipboardTexts.Add(text);
    }

    public override void OnPasteTextFromClipboard()
    {
    }

    public override void OnBell()
    {
        Bells++;
    }

    public override void OnColorsChanged()
    {
        ColorsChanged++;
    }

    public static TerminalEmulator Create(int columns = 20, int rows = 5, int scrollback = 100)
    {
        var output = new TerminalTestHarness();
        return new TerminalEmulator(output, columns, rows, scrollback);
    }

    public static void FeedInChunks(TerminalEmulator emulator, string text, int chunkSize)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var offset = 0; offset < bytes.Length; offset += chunkSize)
            emulator.Append(bytes, offset, Math.Min(chunkSize, bytes.Length - offset));
    }
}
