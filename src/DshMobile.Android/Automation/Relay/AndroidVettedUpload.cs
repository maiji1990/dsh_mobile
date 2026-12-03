#region

using Android.OS;
using Android.Systems;
using DshMobile.Runtime.Automation.Relay.Exec.Shizuku;
using DshMobile.Runtime.Automation.Relay.Storage;
using Java.IO;
using Java.Lang;
using Microsoft.Win32.SafeHandles;
using File = System.IO.File;
using IOException = System.IO.IOException;

#endregion

namespace DshMobile.App.Automation.Relay;

internal sealed class AndroidVettedUpload : IInstallUpload
{
    private readonly RandomAccessFile _handle;
    private readonly FileStream _stream;

    private AndroidVettedUpload(string path, RandomAccessFile handle, long size)
    {
        FilePath = path;
        _handle = handle;
        Size = size;
        // A managed view of the same fd (no second path resolution); disposed with the handle.
        var fd = handle.FD!;
        var raw = ParcelFileDescriptor.Dup(fd)!;
        _stream = new FileStream(new SafeFileHandle(raw.DetachFd(), true), FileAccess.Read);
    }

    public string FilePath { get; }

    public long Size { get; }

    /// <summary>Positioned read on the vetted fd (pread: does not move the copy's start).</summary>
    public int ReadAt(long position, Span<byte> buffer)
    {
        return RandomAccess.Read(_stream.SafeFileHandle, buffer, position);
    }

    /// <summary>The vetted fd from offset 0; the caller copies at most <see cref="Size" /> bytes.</summary>
    public Stream OpenRead()
    {
        _stream.Position = 0;
        return new NonClosing(_stream);
    }

    /// <summary>Upstream <c>openDescriptor</c>: a dup of the vetted fd for the binder (never the path).</summary>
    public IDisposable? OpenDescriptor()
    {
        try
        {
            return ParcelFileDescriptor.Dup(_handle.FD);
        }
        catch (Throwable)
        {
            return null;
        }
    }

    public void DeleteSource()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _stream.Dispose();
        try
        {
            _handle.Close();
        }
        catch (Throwable)
        {
        }

        _handle.Dispose();
    }

    public static AndroidVettedUpload? Open(RelayPaths paths, string name, long maxBytes)
    {
        if (paths.ResolveUpload(name) is not { } path) return null;
        StructStat snapshot;
        try
        {
            snapshot = Os.Lstat(path)!;
            if (snapshot.StIno != Os.Stat(path)!.StIno) return null;
        }
        catch (Throwable)
        {
            return null;
        }

        if (snapshot.StNlink != 1L || snapshot.StSize <= 0L || snapshot.StSize > maxBytes ||
            (snapshot.StMode & OsConstants.SIfmt) != OsConstants.SIfreg)
            return null;
        RandomAccessFile handle;
        try
        {
            handle = new RandomAccessFile(path, "r");
        }
        catch (Throwable)
        {
            return null;
        }

        try
        {
            var onDisk = Os.Fstat(handle.FD);
            if (onDisk is null || onDisk.StIno != snapshot.StIno || onDisk.StSize <= 0L || onDisk.StSize > maxBytes
             || (onDisk.StMode & OsConstants.SIfmt) != OsConstants.SIfreg)
            {
                handle.Close();
                return null;
            }

            return new AndroidVettedUpload(path, handle, onDisk.StSize);
        }
        catch (Throwable)
        {
            try
            {
                handle.Close();
            }
            catch (Throwable)
            {
            }

            return null;
        }
    }

    /// <summary>Callers dispose what OpenRead returns; the fd stays open until the upload is disposed.</summary>
    private sealed class NonClosing(Stream inner) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            return inner.Read(buffer, offset, count);
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            throw new NotSupportedException();
        }
    }
}
