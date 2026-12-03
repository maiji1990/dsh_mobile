#region

using Renci.SshNet;

#endregion

namespace DshMobile.Runtime.Remote;

/// <summary>
///     An interactive remote shell over SSH (ADR-0045, P1): implements <see cref="ITerminalPty" /> so the local terminal
///     stack renders and drives it unchanged. Reuses the ADR-0012/0013 security stack — Keystore identity, pinned host
///     key,
///     no private-key export. A dropped connection completes with <c>TerminalExit(null, null, Signaled: true)</c>; it is
///     never reported as exit code 0.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "The CancellationTokenSource is released at the end of DisposeAsync, which ITerminalPty requires.")]
public sealed class SshShellSession : ITerminalPty
{
    private readonly TaskCompletionSource<TerminalExit> _completion = new
        (TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly CancellationTokenSource _cts = new();
    private readonly Func<ValueTask>? _disposeTransport;
    private readonly Func<bool> _isConnected;
    private readonly TimeSpan _poll;
    private readonly Action<uint, uint> _resize;
    private readonly Task _watch;
    private int _disposed;

    /// <summary>Test seam: a plain stream plus the three host behaviours the session needs.</summary>
    internal SshShellSession
    (
        string id,
        Stream stream,
        Func<bool> isConnected,
        Action<uint, uint> resize,
        Func<ValueTask>? disposeTransport = null,
        TimeSpan? poll = null
    )
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(isConnected);
        ArgumentNullException.ThrowIfNull(resize);

        Id = id;
        Stream = stream;
        _isConnected = isConnected;
        _resize = resize;
        _disposeTransport = disposeTransport;
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
        _watch = Task.Run(WatchAsync);
    }

    public string Id { get; }

    /// <summary>A remote shell has no local pid; -1 makes that explicit (UI must not manage it as a process).</summary>
    public int Pid => -1;

    public Stream Stream { get; }

    public Task<TerminalExit> Completion => _completion.Task;

    public Task ResizeAsync(int columns, int rows, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        ct.ThrowIfCancellationRequested();
        _resize((uint)columns, (uint)rows);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

        _cts.Cancel();
        _completion.TrySetResult(new TerminalExit(null, null, true));
        try
        {
            if (_disposeTransport is { } dispose)
                await dispose().ConfigureAwait(false);
            else
                await Stream.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            // already gone; disposal must stay idempotent
        }

        try
        {
            await _watch.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }

        _cts.Dispose();
    }

    /// <summary>Builds a shell session around a live SSH.NET shell channel (window-change is forwarded, not re-opened).</summary>
    public static SshShellSession Create(string id, SshClient client, ShellStream stream)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(stream);
        return new SshShellSession
            (
             id,
             stream,
             () => client.IsConnected,
             (columns, rows) => stream.ChangeWindowSize(columns, rows, 0, 0),
             async () =>
             {
                 stream.Dispose();
                 client.Dispose();
                 await ValueTask.CompletedTask;
             }
            );
    }

    private async Task WatchAsync()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                if (!_isConnected())
                {
                    // A dropped connection is a distinct state, not a successful exit.
                    _completion.TrySetResult(new TerminalExit(null, null, true));
                    return;
                }

                await Task.Delay(_poll, _cts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}
