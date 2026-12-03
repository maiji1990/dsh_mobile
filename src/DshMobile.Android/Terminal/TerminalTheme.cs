namespace DshMobile.App.Terminal;

/// <summary>
///     Terminal colour theme (ADR-0041 PR-TERM-5). ANSI indices keep their palette; only the default
///     foreground/background follow the theme so light/OLED builds stay readable.
/// </summary>
public enum TerminalTheme
{
    Dark = 0,
    Light = 1,
    Oled = 2
}
