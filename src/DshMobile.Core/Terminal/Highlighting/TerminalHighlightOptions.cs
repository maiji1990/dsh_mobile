namespace DshMobile.Core.Terminal.Highlighting;

/// <summary>
///     Switches and inputs of the highlighting overlay. Nothing here changes the terminal buffer: turning highlighting off
///     simply stops producing overlays.
/// </summary>
/// <param name="EnableInputHighlight">Colour the command line being typed (OSC 133 zone B) with shell syntax rules.</param>
/// <param name="EnableOutputHighlight">
///     Colour unstyled command output (OSC 133 zone C, or rows without markers) with the ChromaTerm rules.
/// </param>
/// <param name="KnownCommands">
///     Executable names of the local guest <c>$PATH</c>. <c>null</c> (or empty) means "unknown", in which case a command
///     slot is never painted red: an unverified guess would be a false error report.
/// </param>
public sealed record TerminalHighlightOptions
(
    bool EnableInputHighlight = true,
    bool EnableOutputHighlight = true,
    IReadOnlySet<string>? KnownCommands = null
)
{
    public static TerminalHighlightOptions Default { get; } = new();
}
