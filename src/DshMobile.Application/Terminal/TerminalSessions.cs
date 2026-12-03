#region

using DshMobile.Core.Terminal;
using DshMobile.Runtime;
using Microsoft.Extensions.Logging;

#endregion

namespace DshMobile.Application.Terminal;

/// <summary>Result of opening a terminal; failures carry a stable code.</summary>
public readonly record struct TerminalOpenResult(TerminalSession? Session, string? ErrorCode)
{
    public static TerminalOpenResult Success(TerminalSession session)
    {
        return new TerminalOpenResult(session, null);
    }

    public static TerminalOpenResult Fail(string code)
    {
        return new TerminalOpenResult(null, code);
    }
}

/// <summary>
///     The set of open terminal sessions (ADR-0041 PR-TERM-3 / N-TERM3-04): monotonic ids, display numbers that reset only
///     once every session is gone, one active session, a hard cap of four, and "close the active one → activate the first
///     survivor".
/// </summary>
public sealed partial class TerminalSessions : IAsyncDisposable
{
    /// <summary>Upper bound of concurrent sessions (ADR-0041: four; each is a guest shell + PTY).</summary>
    public const int MaxSessions = 4;

    private readonly object _gate = new();
    private readonly ILogger<TerminalSessions>? _log;

    private readonly List<TerminalSession> _sessions = [];
    private int _nextId;
    private int _nextOrdinal;

    public TerminalSessions(ILogger<TerminalSessions>? log = null)
    {
        _log = log;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _sessions.Count;
            }
        }
    }

    public TerminalSession? Active { get; private set; }

    /// <summary>Snapshot of the current sessions (open order).</summary>
    public IReadOnlyList<TerminalSession> Sessions
    {
        get
        {
            lock (_gate)
            {
                return _sessions.ToArray();
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAllAsync().ConfigureAwait(false);
    }

    /// <summary>Raised when the session list, the active session or a session's state changes.</summary>
    public event Action? Changed;

    /// <summary>
    ///     Wraps an already-spawned PTY in a session; the caller owns spawning (the coordinator ensures the runtime first).
    ///     Fails with <see cref="TerminalErrorCodes.LimitReached" /> at the cap.
    /// </summary>
    public TerminalOpenResult Open
    (
        ITerminalPty pty,
        TerminalOutput output,
        TerminalClipboardPolicy? clipboardPolicy = null,
        int columns = 80,
        int rows = 24
    )
    {
        ArgumentNullException.ThrowIfNull(pty);
        ArgumentNullException.ThrowIfNull(output);

        TerminalSession session;
        lock (_gate)
        {
            if (_sessions.Count >= MaxSessions) return TerminalOpenResult.Fail(TerminalErrorCodes.LimitReached);

            _nextId++;
            _nextOrdinal++;
            session = new TerminalSession
                (
                 $"term-{_nextId}", _nextOrdinal, pty, output, clipboardPolicy, _log as ILogger<TerminalSession>,
                 columns, rows
                );
            session.Changed += OnSessionChanged;
            _sessions.Add(session);
            Active = session;
            if (_log is { } log) LogSessionOpened(log, session.Id, session.Pid);
        }

        Changed?.Invoke();
        return TerminalOpenResult.Success(session);
    }

    /// <summary>Makes a session active; returns false when the id is unknown.</summary>
    public bool Activate(string id)
    {
        lock (_gate)
        {
            var session = _sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (session is null || ReferenceEquals(session, Active)) return session is not null;

            Active = session;
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Closes a session (idempotent); the first survivor becomes active when the active one is closed.</summary>
    public async Task<bool> CloseAsync(string id)
    {
        TerminalSession? session;
        lock (_gate)
        {
            session = _sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
            if (session is null) return false;
        }

        await session.CloseAsync().ConfigureAwait(false);

        lock (_gate)
        {
            session.Changed -= OnSessionChanged;
            _sessions.Remove(session);
            if (ReferenceEquals(Active, session)) Active = _sessions.FirstOrDefault();

            if (_sessions.Count == 0)
            {
                _nextOrdinal = 0; // display numbers ("终端 N") restart only after every session is gone
                Active = null;
            }
        }

        Changed?.Invoke();
        return true;
    }

    /// <summary>Closes every session (used when the runtime stops).</summary>
    public async Task CloseAllAsync()
    {
        TerminalSession[] sessions;
        lock (_gate)
        {
            sessions = [.. _sessions];
        }

        foreach (var session in sessions) await CloseAsync(session.Id).ConfigureAwait(false);
    }

    public TerminalSession? GetById(string id)
    {
        lock (_gate)
        {
            return _sessions.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));
        }
    }

    private void OnSessionChanged(TerminalSession session)
    {
        if (session.State == TerminalSessionState.Exited)
            if (_log is { } log) LogSessionExited(log, session.Id, session.Exit?.ExitCode, session.Exit?.Signal);

        Changed?.Invoke();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "terminal session {Id} opened (pid {Pid})")]
    private static partial void LogSessionOpened(ILogger logger, string id, int pid);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "terminal session {Id} exited (code {Code}, signal {Signal})")]
    private static partial void LogSessionExited(ILogger logger, string id, int? code, int? signal);
}
