using DshMobile.Application.Terminal;
using DshMobile.Core.Terminal;

namespace DshMobile.Application.Tests.Terminal;

public sealed class TerminalSessionTests
{
    [Fact]
    public async Task PtyOutput_IsAppliedToTheScreen()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        pty.Emit("hello");

        await WaitAsync(() => session.CopyViewport().Lines[0].Text.TrimEnd() == "hello");
    }

    [Fact]
    public async Task CopyViewport_ExposesTheOsc133Zone()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        pty.Emit("\u001b]133;A\u0007root@h:~$ \u001b]133;B\u0007ls");

        await WaitAsync(() => session.CopyViewport().Lines[0].Zone == TerminalRowZone.Input);
        var row = session.CopyViewport().Lines[0];
        Assert.Equal(10, row.InputStartColumn);
        Assert.True(row.RowId > 0);
        Assert.True(row.Revision > 0);
        Assert.False(session.CopyViewport().AlternateScreen);
    }

    [Fact]
    public async Task CopyViewport_ReportsTheAlternateScreen()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        pty.Emit("\u001b[?1049h");

        await WaitAsync(() => session.CopyViewport().AlternateScreen);
    }

    [Fact]
    public async Task Write_IsForwardedToThePty()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        var result = await session.WriteAsync("ls\r"u8.ToArray());

        Assert.True(result.Ok);
        Assert.Equal("ls\r"u8.ToArray(), pty.Written.ToArray());
    }

    [Fact]
    public async Task Write_AfterExit_ReportsNotRunning()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());
        pty.Exit(3);
        await WaitAsync(() => session.State == TerminalSessionState.Exited);

        var result = await session.WriteAsync("x"u8.ToArray());

        Assert.False(result.Ok);
        Assert.Equal(TerminalErrorCodes.NotRunning, result.ErrorCode);
    }

    [Fact]
    public async Task Write_OnBrokenPipe_ReportsWriteFailed()
    {
        var pty = new FakePty { FailWrites = true };
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        var result = await session.WriteAsync("x"u8.ToArray());

        Assert.False(result.Ok);
        Assert.Equal(TerminalErrorCodes.WriteFailed, result.ErrorCode);
    }

    [Fact]
    public async Task Resize_IsAppliedToEmulatorAndPty()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        session.RequestResize(100, 30);

        await WaitAsync(() => pty.Resizes.Count > 0 && session.Columns == 100);
        Assert.Equal((100, 30), pty.Resizes[^1]);
        Assert.Equal(30, session.Rows);
    }

    [Fact]
    public async Task Exit_KeepsTheScreen()
    {
        var pty = new FakePty();
        await using var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());
        pty.Emit("bye");
        await WaitAsync(() => session.CopyViewport().Lines[0].Text.TrimEnd() == "bye");

        pty.Exit(0);
        await WaitAsync(() => session.State == TerminalSessionState.Exited);

        Assert.Equal("bye", session.CopyViewport().Lines[0].Text.TrimEnd());
        Assert.Equal(0, session.Exit?.ExitCode);
    }

    [Fact]
    public async Task Close_IsIdempotent()
    {
        var pty = new FakePty();
        var session = new TerminalSession("term-1", 1, pty, new NullTerminalOutput());

        await session.CloseAsync();
        await session.CloseAsync();

        Assert.Equal(1, pty.DisposeCount);
        Assert.Equal(TerminalSessionState.Closed, session.State);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("condition was not met within 5 s");
            }

            await Task.Delay(10);
        }
    }
}
