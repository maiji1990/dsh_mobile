#region

using DshMobile.Runtime.Terminal;

#endregion

namespace DshMobile.Runtime.Tests.Terminal;

/// <summary>Guest $PATH index used by the input highlighter (ADR-0046): names only, never a guess.</summary>
public sealed class GuestCommandIndexTests : IDisposable
{
    private readonly string _rootfs = Path.Combine(Path.GetTempPath(), "dsh-cmd-index-" + Guid.NewGuid().ToString("N"));

    public GuestCommandIndexTests()
    {
        Directory.CreateDirectory(_rootfs);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_rootfs, true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Scan_CollectsNamesFromTheDefaultDirectories()
    {
        WriteFile("usr/bin/git", true);
        WriteFile("usr/bin/ls", true);
        WriteFile("bin/sh", true);
        WriteFile("usr/sbin/htop", true);
        WriteFile("usr/local/bin/dsh", true);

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
        WriteFile("usr/bin/git", true);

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
        WriteFile("usr/bin/git", true);
        WriteFile("opt/tools/custom", true);

        var names = GuestCommandIndex.Scan(_rootfs, ["/opt/tools"]);

        Assert.Equal(["custom"], names);
    }

    [Fact]
    public void Scan_SkipsNonExecutableFilesOnUnix()
    {
        if (OperatingSystem.IsWindows()) return;

        WriteFile("usr/bin/script.sh", false);
        WriteFile("usr/bin/git", true);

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
            File.SetUnixFileMode
                (
                 path,
                 executable
                     ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                     : UnixFileMode.UserRead | UnixFileMode.UserWrite
                );
    }
}
