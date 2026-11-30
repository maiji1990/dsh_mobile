namespace DshMobile.Application.Terminal;

/// <summary>Stable terminal error codes (AGENTS rule 5: shown as-is, never mapped to a fake success).</summary>
public static class TerminalErrorCodes
{
    public const string WriteFailed = "TERMINAL_WRITE_FAILED";
    public const string ResizeFailed = "TERMINAL_RESIZE_FAILED";
    public const string NotRunning = "TERMINAL_NOT_RUNNING";
    public const string LimitReached = "TERMINAL_LIMIT_REACHED";
    public const string NotFound = "TERMINAL_NOT_FOUND";
    public const string NoRuntime = "TERMINAL_RUNTIME_NOT_READY";
}
