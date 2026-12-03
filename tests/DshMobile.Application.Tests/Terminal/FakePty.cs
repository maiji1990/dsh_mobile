#region

using DshMobile.Core.Terminal;
using DshMobile.Runtime;
using System.Text;
using System.Threading.Channels;

#endregion

namespace DshMobile.Application.Tests.Terminal;

/// <summary>Scriptable PTY: bytes are pushed by the test, writes are captured, exit is a promise.</summary>
internal sealed class FakePty : ITerminalPty
{
    private readonly TaskCompletionSource<TerminalExit> _completion = new
        (TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Channel<byte[]> _output = Channel.CreateUnbounded<byte[]>();
    private readonly FakePtyStream _stream;

    public FakePty(string id = "pty-1", int pid = 4242)
    {
        Id = id;
        Pid = pid;
        _stream = new FakePtyStream(this);
    }

    public List<byte> Written { get; } = [];

    public List<(int Columns, int Rows)> Resizes { get; } = [];

    public int DisposeCount { get; private set; }

    public bool FailWrites { get; set; }

    public string Id { get; }

    public int Pid { get; }

    public Stream Stream => _stream;

    public Task<TerminalExit> Completion => _completion.Task;

    public Task ResizeAsync(int columns, int rows, CancellationToken ct)
    {
        Resizes.Add((columns, rows));
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        CompleteInput();
        if (!_completion.Task.IsCompleted) _completion.TrySetResult(new TerminalExit(-1, 15, true));

        return ValueTask.CompletedTask;
    }

    public void Emit(string text)
    {
        _output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
    }

    public void CompleteInput()
    {
        _output.Writer.TryComplete();
    }

    public void Exit(int code = 0)
    {
        _completion.TrySetResult(new TerminalExit(code, null, false));
    }

    private sealed class FakePtyStream(FakePty owner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync
            (Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                var chunk = await owner._output.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                chunk.CopyTo(buffer);
                return chunk.Length;
            }
            catch (ChannelClosedException)
            {
                return 0;
            }
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (owner.FailWrites) throw new IOException("broken pipe");

            owner.Written.AddRange(buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            owner.Written.AddRange(buffer.Skip(offset).Take(count));
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }
    }
}

/// <summary>Collects callbacks without depending on Android; the renderer in PR-TERM-4 owns the real one.</summary>
internal sealed class NullTerminalOutput : TerminalOutput
{
    public List<string> Clipboard { get; } = [];

    public override void Write(byte[] data, int offset, int count)
    {
    }

    public override void TitleChanged(string? oldTitle, string newTitle)
    {
    }

    public override void OnCopyTextToClipboard(string text)
    {
        Clipboard.Add(text);
    }

    public override void OnPasteTextFromClipboard()
    {
    }

    public override void OnBell()
    {
    }

    public override void OnColorsChanged()
    {
    }
}
