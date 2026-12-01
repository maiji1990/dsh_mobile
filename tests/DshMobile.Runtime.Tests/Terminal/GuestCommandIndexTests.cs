using DshMobile.Runtime.Terminal;

namespace DshMobile.Runtime.Tests.Terminal;

/// <summary>Guest $PATH index used by the input highlighter (ADR-0046): names only, never a guess.</summary>
public sealed class GuestCommandIndexTests : IDisposable
{
    private readonly string _rootfs = Path.Combine(Path.GetTempPath(), "dsh-cmd-index-" + Guid.NewGuid().ToString("N"));

    public GuestCommandIndexTests() => Directory.CreateDirectory(_rootfs);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootfs, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Scan_CollectsNamesFromTheDefaultDirectories()
    {
        WriteFile("usr/bin/git", executable: true);
        WriteFile("usr/bin/ls", executable: true);
        WriteFile("bin/sh", executable: true);
        WriteFile("usr/sbin/htop", executable: true);
        WriteFile("usr/local/bin/dsh", executable: true);

        var names = GuestCommandIndex.Scan(_rootfs);

        Assert.Contains("git", names);
        Assert.Contains("ls", names);
        Assert.Contains("sh", names);
        Assert.Contains("htop", names);
        Assert.Contains("dsh", names);
    }

    [Fact]
    public void Scan_IgnoresDirectoriesThatDoNotExist()
    {
        WriteFile("usr/bin/git", executable: true);

        var names = GuestCommandIndex.Scan(_rootfs);

        Assert.Single(names);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Scan_WithoutRootfs_ReturnsEmpty(string? rootfs)
    {
        Assert.Empty(GuestCommandIndex.Scan(rootfs));
    }

    [Fact]
    public void Scan_WithMissingRootfsDirectory_ReturnsEmpty()
    {
        Assert.Empty(GuestCommandIndex.Scan(Path.Combine(_rootfs, "does-not-exist")));
    }

    [Fact]
    public void Scan_HonoursAnExplicitDirectoryList()
    {
        WriteFile("usr/bin/git", executable: true);
        WriteFile("opt/tools/custom", executable: true);

        var names = GuestCommandIndex.Scan(_rootfs, ["/opt/tools"]);

        Assert.Equal(["custom"], names);
    }

    [Fact]
    public void Scan_SkipsNonExecutableFilesOnUnix()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        WriteFile("usr/bin/script.sh", executable: false);
        WriteFile("usr/bin/git", executable: true);

        var names = GuestCommandIndex.Scan(_rootfs);

        Assert.Contains("git", names);
        Assert.DoesNotContain("script.sh", names);
    }

    private void WriteFile(string relativePath, bool executable)
    {
        var path = Path.Combine(_rootfs, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, string.Empty);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                executable
                    ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    : UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
