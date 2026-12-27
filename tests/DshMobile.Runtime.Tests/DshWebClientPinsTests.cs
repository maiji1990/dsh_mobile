using System.Security.Cryptography;
using DshMobile.Runtime.Plugins;

namespace DshMobile.Runtime.Tests;

public sealed class DshWebClientPinsTests : IDisposable
{
    private readonly RuntimeLayout _layout = new(Directory.CreateTempSubdirectory("dsh-web-pins-").FullName, null, "lib");

    private string Client(string name) => Path.Combine(GuestPluginService.DshRuntimeNodeModulesHostDir(_layout),
        "@deepseek-ai", "dsh-client-ui-" + name, "lib", "client.js");

    private string Override(string name) => Path.Combine(GuestPluginService.WebProfileNodeModulesHostDir(_layout),
        "@deepseek-ai", "dsh-client-ui-" + name);

    private DshWebClientPins.Module Install(string name, byte[] bytes)
    {
        var path = Client(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    [Fact]
    public void MixedReleasesAndSameSizeChanges_DoNotMatchEitherCompleteSet()
    {
        var a = Install("a", [1]);
        var b = Install("b", [2]);
        Assert.False(DshWebClientPins.Matches(_layout, []));
        Assert.True(DshWebClientPins.Matches(_layout, [a, b]));
        var nextA = Install("a", [3]);
        var nextB = Install("b", [4]);
        Assert.True(DshWebClientPins.Matches(_layout, [nextA, nextB]));
        Assert.False(DshWebClientPins.Matches(_layout, [a, b]));
        Install("b", [2]);
        Assert.False(DshWebClientPins.Matches(_layout, [a, b]));
        Assert.False(DshWebClientPins.Matches(_layout, [nextA, nextB]));
        File.Delete(Client("a"));
        Assert.False(DshWebClientPins.Matches(_layout, [nextA, b]));
    }

    [Fact]
    public void LocalOverride_RejectsOnlyTheAffectedSet()
    {
        var a = Install("a", [1]);
        var b = Install("b", [2]);
        Directory.CreateDirectory(Override("a"));
        Assert.False(DshWebClientPins.Matches(_layout, [a, b]));
        Assert.True(DshWebClientPins.Matches(_layout, [b]));
        Directory.Delete(Override("a"));
        File.WriteAllText(Override("a"), "override");
        Assert.False(DshWebClientPins.Matches(_layout, [a]));
    }

    [Fact]
    public void LinkedModuleAndBrokenProfileOverride_DoNotStandInForVerifiedFiles()
    {
        var a = Install("a", [1]);
        var lib = Path.GetDirectoryName(Client("a"))!;
        Directory.Move(lib, lib + "-moved");
        try
        {
            Directory.CreateSymbolicLink(lib, lib + "-moved");
        }
        catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 1314)
        {
            Assert.Skip("This Windows account does not have the symbolic link privilege.");
        }
        Assert.False(DshWebClientPins.Matches(_layout, [a]));
        Directory.Delete(lib);
        Directory.Move(lib + "-moved", lib);
        Assert.True(DshWebClientPins.Matches(_layout, [a]));
        Directory.CreateDirectory(Path.GetDirectoryName(Override("a"))!);
        Directory.CreateSymbolicLink(Override("a"), "missing");
        Assert.False(DshWebClientPins.Matches(_layout, [a]));
    }

    public void Dispose() => Directory.Delete(_layout.FilesDir, recursive: true);
}
