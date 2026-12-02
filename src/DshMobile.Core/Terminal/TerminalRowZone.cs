namespace DshMobile.Core.Terminal;

/// <summary>
///     Semantic zone of one terminal row, driven by the OSC 133 shell-integration markers
///     (<c>133;A</c> prompt, <c>133;B</c> input, <c>133;C</c> output, <c>133;D</c> command finished).
/// </summary>
/// <remarks>
///     The zone is read-only metadata for the highlighting overlay: it never changes what a row contains, so reflow,
///     selection and copying keep working on the raw cells. <see cref="Unknown" /> is also the fallback when the guest
///     shell
///     does not emit OSC 133 at all (remote SSH, an unmanaged rc), in which case only output rules may run.
/// </remarks>
public enum TerminalRowZone : byte
{
    /// <summary>No marker seen: the row is neither a prompt, nor live input, nor confirmed output.</summary>
    Unknown = 0,

    /// <summary>The shell prompt itself (OSC 133;A until OSC 133;B).</summary>
    Prompt = 1,

    /// <summary>A command line being typed (OSC 133;B until the shell accepts it).</summary>
    Input = 2,

    /// <summary>Command output (OSC 133;C until OSC 133;D).</summary>
    Output = 3
}
