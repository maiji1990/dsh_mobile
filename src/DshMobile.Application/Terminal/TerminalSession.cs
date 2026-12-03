#region

using DshMobile.Core.Terminal;
using DshMobile.Runtime;
using Microsoft.Extensions.Logging;
using System.Threading.Channels;

#endregion

namespace DshMobile.Application.Terminal;

public enum TerminalSessionState
{
    /// <summary>The shell is alive and consuming input.</summary>
    Running = 0,

    /// <summary>The shell ended by itself (exit code / signal); the screen is kept for reading.</summary>
    Exited = 1,

    /// <summary>The user closed the session; resources are released.</summary>
    Closed = 2
}

/// <summary>Result of writing to the PTY; failures carry a stable code and never pretend to have succeeded.</summary>
public readonly record struct TerminalWriteResult(bool Ok, string? ErrorCode)
{
    public static TerminalWriteResult Success { get; } = new(true, null);

    public static TerminalWriteResult Fail(string code)
    {
        return new TerminalWriteResult(false, code);
    }
}

/// <summary>
///     One terminal session: owns a PTY, feeds its bytes into a <see cref="TerminalEmulator" /> on a single drain loop and
///     exposes a snapshot API for the renderer (ADR-0041 PR-TERM-3 / N-TERM3-03).
/// </summary>
/// <remarks>
///     Threading: the read pump only moves bytes into a bounded channel (256 KiB, 16 KiB chunks); the drain loop is the
///     single writer of the emulator and holds <see cref="_gate" /> only while applying a chunk (never across an await, so
///     no IO under the lock). Resizes are coalesced and applied by their own pump. When the shell exits the session keeps
///     the screen so the user can still read it.
/// </remarks>
public sealed partial class TerminalSession : IAsyncDisposable
{
    /// <summary>Inbound ring size between the PTY read pump and the emulator drain loop.</summary>
    private const int InboundCapacityBytes = 256 * 1024;

    /// <summary>Bytes applied per drain iteration (bounds the lock hold time).</summary>
    private const int DrainChunkBytes = 16 * 1024;

    private readonly CancellationTokenSource _cts = new();
    private readonly Task _drainPump;
    private readonly TerminalEmulator _emulator;
    private readonly Task _exitWatcher;
    private readonly object _gate = new();
    private readonly Channel<byte[]> _inbound;
    private readonly ILogger<TerminalSession>? _log;

    private readonly ITerminalPty _pty;
    private readonly Task _readPump;
    private readonly Task _resizePump;
    private readonly SemaphoreSlim _resizeSignal = new(0, 1);
    private int _closed;
    private TerminalExit? _exit;
    private int _pendingColumns;
    private int _pendingRows;

    public TerminalSession
    (
        string id,
        int ordinal,
        ITerminalPty pty,
        TerminalOutput output,
        TerminalClipboardPolicy? clipboardPolicy = null,
        ILogger<TerminalSession>? log = null,
        int columns = 80,
        int rows = 24
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentOutOfRangeException.ThrowIfLessThan(ordinal, 1);
        ArgumentNullException.ThrowIfNull(pty);
        ArgumentNullException.ThrowIfNull(output);

        Id = id;
        Ordinal = ordinal;
        _pty = pty;
        _log = log;
        _emulator = new TerminalEmulator(output, columns, rows, TerminalEmulator.DefaultScrollback, clipboardPolicy);
        _inbound = Channel.CreateBounded<byte[]>
            (
             new BoundedChannelOptions(InboundCapacityBytes / DrainChunkBytes)
             {
                 SingleReader = true,
                 SingleWriter = true,
                 FullMode = BoundedChannelFullMode.Wait
             }
            );

        _readPump = Task.Run(ReadPumpAsync);
        _drainPump = Task.Run(DrainPumpAsync);
        _resizePump = Task.Run(ResizePumpAsync);
        _exitWatcher = Task.Run(ExitWatcherAsync);
    }

    public string Id { get; }

    /// <summary>Display number ("终端 N"); resets only after every session is closed.</summary>
    public int Ordinal { get; }

    public int Pid => _pty.Pid;

    public TerminalSessionState State { get; private set; } = TerminalSessionState.Running;

    /// <summary>Exit information once the shell ended (null while running).</summary>
    public TerminalExit? Exit
    {
        get
        {
            lock (_gate)
            {
                return _exit;
            }
        }
    }

    public int Columns
    {
        get
        {
            lock (_gate)
            {
                return _emulator.Columns;
            }
        }
    }

    public int Rows
    {
        get
        {
            lock (_gate)
            {
                return _emulator.Rows;
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync().ConfigureAwait(false);
    }

    /// <summary>Raised after a chunk was applied, the screen was resized or the exit was observed (any thread).</summary>
    public event Action<TerminalSession>? Changed;

    /// <summary>Sends input bytes to the shell; a broken pipe is reported as <see cref="TerminalErrorCodes.WriteFailed" />.</summary>
    public async Task<TerminalWriteResult> WriteAsync(ReadOnlyMemory<byte> data, CancellationToken ct = default)
    {
        if (State != TerminalSessionState.Running) return TerminalWriteResult.Fail(TerminalErrorCodes.NotRunning);

        try
        {
            await _pty.Stream.WriteAsync(data, ct).ConfigureAwait(false);
            await _pty.Stream.FlushAsync(ct).ConfigureAwait(false);
            return TerminalWriteResult.Success;
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            if (_log is { } log) LogWriteFailed(log, e.GetType().Name);
            return TerminalWriteResult.Fail(TerminalErrorCodes.WriteFailed);
        }
    }

    /// <summary>Requests a resize; coalesced and applied by the resize pump, so the UI thread never blocks.</summary>
    public void RequestResize(int columns, int rows)
    {
        if (columns <= 0 || rows <= 0 || State != TerminalSessionState.Running) return;

        Interlocked.Exchange(ref _pendingColumns, columns);
        Interlocked.Exchange(ref _pendingRows, rows);
        try
        {
            _resizeSignal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A pending resize is already queued; it will pick up the latest values.
        }
    }

    /// <summary>Consistent copy of the visible screen for the renderer.</summary>
    /// <param name="firstRow">
    ///     Screen-relative first row; 0 is the top visible row and negative values scroll into the transcript (the view's
    ///     scrollback offset).
    /// </param>
    public TerminalViewport CopyViewport(int firstRow = 0)
    {
        lock (_gate)
        {
            var lines = new TerminalViewportRow[_emulator.Rows];
            for (var row = 0; row < _emulator.Rows; row++)
            {
                var line = _emulator.Buffer.GetLine(firstRow + row);
                var cells = new string[_emulator.Columns];
                var styles = new long[_emulator.Columns];
                for (var column = 0; column < _emulator.Columns; column++)
                {
                    cells[column] = line?.GetCellText(column) ?? " ";
                    styles[column] = line?.GetStyle(column) ?? TextStyle.Normal;
                }

                lines[row] = new TerminalViewportRow
                    (
                     line?.GetText() ?? string.Empty,
                     cells,
                     styles,
                     line?.LineWrap ?? false,
                     line?.Zone ?? TerminalRowZone.Unknown,
                     line?.InputStartColumn ?? -1,
                     line?.RowId ?? 0,
                     line?.Revision ?? 0
                    );
            }

            return new TerminalViewport(_emulator.Columns, _emulator.Rows, lines, _emulator.AlternateScreenActive);
        }
    }

    /// <summary>Runs a read-only callback under the emulator lock (selection, word lookup, title, …).</summary>
    public T ReadLocked<T>(Func<TerminalEmulator, T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        lock (_gate)
        {
            return read(_emulator);
        }
    }

    /// <summary>Stops the session: cancels the pumps and hangs up the PTY (idempotent).</summary>
    public async Task CloseAsync()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;

        _cts.Cancel();
        _inbound.Writer.TryComplete();
        try
        {
            await _pty.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            if (_log is { } log && log.IsEnabled(LogLevel.Debug))
            {
                var error = e.GetType().Name;
                LogPtyDisposeFailed(log, error);
            }
        }

        await Task.WhenAll(_readPump, _drainPump, _resizePump, _exitWatcher).ConfigureAwait(false);
        State = TerminalSessionState.Closed;
    }

    private async Task ReadPumpAsync()
    {
        var buffer = new byte[DrainChunkBytes];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                var read = await _pty.Stream.ReadAsync(buffer.AsMemory(), _cts.Token).ConfigureAwait(false);
                if (read <= 0) break; // EOF: the shell is gone.

                // Copy: the buffer is reused on the next iteration.
                var chunk = buffer.AsSpan(0, read).ToArray();
                await _inbound.Writer.WriteAsync(chunk, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            if (_log is { } log && log.IsEnabled(LogLevel.Debug))
            {
                var error = e.GetType().Name;
                LogReadPumpEnded(log, error);
            }
        }
        finally
        {
            _inbound.Writer.TryComplete();
        }
    }

    private async Task DrainPumpAsync()
    {
        try
        {
            await foreach (var chunk in _inbound.Reader.ReadAllAsync(_cts.Token).ConfigureAwait(false))
            {
                if (chunk.Length > 0)
                    lock (_gate)
                    {
                        _emulator.Append(chunk, 0, chunk.Length);
                    }

                Changed?.Invoke(this);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ResizePumpAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _resizeSignal.WaitAsync(_cts.Token).ConfigureAwait(false);
                var columns = Interlocked.Exchange(ref _pendingColumns, 0);
                var rows = Interlocked.Exchange(ref _pendingRows, 0);
                if (columns <= 0 || rows <= 0) continue;

                lock (_gate)
                {
                    _emulator.Resize(columns, rows);
                }

                try
                {
                    await _pty.ResizeAsync(columns, rows, _cts.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
                {
                    if (_log is { } log && log.IsEnabled(LogLevel.Debug))
            {
                var error = e.GetType().Name;
                LogResizeFailed(log, error);
            }
                }

                Changed?.Invoke(this);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task ExitWatcherAsync()
    {
        try
        {
            var exit = await _pty.Completion.ConfigureAwait(false);
            lock (_gate)
            {
                _exit = exit;
            }

            if (Volatile.Read(ref _closed) == 0) State = TerminalSessionState.Exited;

            Changed?.Invoke(this);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            if (_log is { } log && log.IsEnabled(LogLevel.Debug))
            {
                var error = e.GetType().Name;
                LogExitWatcherEnded(log, error);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "terminal write failed: {Error}")]
    private static partial void LogWriteFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Debug, Message = "terminal pty dispose: {Error}")]
    private static partial void LogPtyDisposeFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Debug, Message = "terminal read pump ended: {Error}")]
    private static partial void LogReadPumpEnded(ILogger logger, string error);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "terminal resize failed: {Error}")]
    private static partial void LogResizeFailed(ILogger logger, string error);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "terminal exit watcher ended: {Error}")]
    private static partial void LogExitWatcherEnded(ILogger logger, string error);
}
