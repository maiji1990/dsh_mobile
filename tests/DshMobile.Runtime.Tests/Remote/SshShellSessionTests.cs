#region

using DshMobile.Runtime.Remote;

#endregion

namespace DshMobile.Runtime.Tests.Remote;

/// <summary>ADR-0045 shell session contract: resize forwarding, disconnect semantics, idempotent disposal.</summary>
public sealed class SshShellSessionTests
{
    private static SshShellSession Create
    (
        Stream? stream = null,
        Func<bool>? connected = null,
        Action<uint, uint>? resize = null,
        Func<ValueTask>? dispose = null
    )
    {
        var resizeCalls = resize ?? ((_, _) => { });
        return new SshShellSession
            (
             "ssh-test-1",
             stream ?? new MemoryStream(),
             connected ?? (() => true),
             resizeCalls,
             dispose,
             TimeSpan.FromMilliseconds(10)
            );
    }

    [Fact]
    public async Task Resize_IsForwardedAsAWindowChange()
    {
        var calls = new List<(uint Columns, uint Rows)>();
        await using var session = Create(resize: (columns, rows) => calls.Add((columns, rows)));

        await session.ResizeAsync(100, 30, CancellationToken.None);

        Assert.Equal([(100u, 30u)], calls);
    }

    [Fact]
    public async Task Resize_RejectsNonPositiveSizes()
    {
        await using var session = Create();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => session.ResizeAsync(0, 30, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>
            (() => session.ResizeAsync(80, -1, CancellationToken.None));
    }

    [Fact]
    public async Task Disconnect_IsSignaledWithoutAnExitCode()
    {
        await using var session = Create(connected: () => false);

        var exit = await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(exit.Signaled);
        Assert.Null(exit.ExitCode);
        Assert.Null(exit.Signal);
    }

    [Fact]
    public void RemoteShell_HasNoLocalPid()
    {
        using var stream = new MemoryStream();
        var session = new SshShellSession
            ("ssh-1", stream, () => true, (_, _) => { }, poll: TimeSpan.FromMilliseconds(10));

        Assert.Equal(-1, session.Pid);
        Assert.Same(stream, session.Stream);
        Assert.Equal("ssh-1", session.Id);

        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    [Fact]
    public async Task Dispose_IsIdempotentAndReportsDisconnected()
    {
        var disposals = 0;
        var session = Create
            (
             dispose: () =>
             {
                 disposals++;
                 return ValueTask.CompletedTask;
             }
            );

        await session.DisposeAsync();
        await session.DisposeAsync();

        Assert.Equal(1, disposals);
        var exit = await session.Completion.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(exit.Signaled);
        Assert.Null(exit.ExitCode);
    }
}
