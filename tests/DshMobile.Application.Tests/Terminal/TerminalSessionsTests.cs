#region

using DshMobile.Application.Terminal;

#endregion

namespace DshMobile.Application.Tests.Terminal;

public sealed class TerminalSessionsTests
{
    [Fact]
    public async Task Open_AssignsMonotonicIdsAndDisplayNumbers()
    {
        await using var sessions = new TerminalSessions();

        var first = sessions.Open(new FakePty("pty-a"), new NullTerminalOutput());
        var second = sessions.Open(new FakePty("pty-b"), new NullTerminalOutput());

        Assert.True(first.Session is not null);
        Assert.True(second.Session is not null);
        Assert.Equal("term-1", first.Session!.Id);
        Assert.Equal("term-2", second.Session!.Id);
        Assert.Equal(1, first.Session.Ordinal);
        Assert.Equal(2, second.Session.Ordinal);
        Assert.Same(second.Session, sessions.Active);
    }

    [Fact]
    public async Task Open_BeyondFour_IsRejected()
    {
        await using var sessions = new TerminalSessions();
        for (var i = 0; i < TerminalSessions.MaxSessions; i++)
            Assert.True(sessions.Open(new FakePty($"pty-{i}"), new NullTerminalOutput()).Session is not null);

        var overflow = sessions.Open(new FakePty("pty-overflow"), new NullTerminalOutput());

        Assert.Null(overflow.Session);
        Assert.Equal(TerminalErrorCodes.LimitReached, overflow.ErrorCode);
        Assert.Equal(TerminalSessions.MaxSessions, sessions.Count);
    }

    [Fact]
    public async Task Close_ActiveSession_ActivatesTheFirstSurvivor()
    {
        await using var sessions = new TerminalSessions();
        var first = sessions.Open(new FakePty("pty-a"), new NullTerminalOutput()).Session!;
        var second = sessions.Open(new FakePty("pty-b"), new NullTerminalOutput()).Session!;
        sessions.Activate(first.Id);

        Assert.True(await sessions.CloseAsync(first.Id));

        Assert.Same(second, sessions.Active);
        Assert.Equal(1, sessions.Count);
    }

    [Fact]
    public async Task DisplayNumbers_ResetOnlyWhenEverySessionIsClosed()
    {
        await using var sessions = new TerminalSessions();
        var first = sessions.Open(new FakePty("pty-a"), new NullTerminalOutput()).Session!;
        var second = sessions.Open(new FakePty("pty-b"), new NullTerminalOutput()).Session!;

        await sessions.CloseAsync(second.Id);
        var third = sessions.Open(new FakePty("pty-c"), new NullTerminalOutput()).Session!;
        Assert.Equal(3, third.Ordinal);

        await sessions.CloseAllAsync();
        var fresh = sessions.Open(new FakePty("pty-d"), new NullTerminalOutput()).Session!;
        Assert.Equal(1, fresh.Ordinal);
        Assert.Equal("term-4", fresh.Id);
    }

    [Fact]
    public async Task CloseAll_ClosesEverySession()
    {
        var ptys = new List<FakePty>();
        await using var sessions = new TerminalSessions();
        for (var i = 0; i < 3; i++)
        {
            var pty = new FakePty($"pty-{i}");
            ptys.Add(pty);
            sessions.Open(pty, new NullTerminalOutput());
        }

        await sessions.CloseAllAsync();

        Assert.Equal(0, sessions.Count);
        Assert.All(ptys, pty => Assert.Equal(1, pty.DisposeCount));
    }
}
