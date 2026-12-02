#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Network;
using System.Collections.Concurrent;

#endregion

namespace DshMobile.Runtime.Tests.Network;

public sealed class SourceConfigStoreTests : IDisposable
{
    private readonly TempFiles _files = new();

    private SourceConfigStore Store => new(_files.Layout);

    public void Dispose()
    {
        _files.Dispose();
    }

    [Fact]
    public void Read_MissingFile_ReturnsDefaults()
    {
        var result = Store.Read();
        Assert.Null(result.Code);
        Assert.Equal(NetworkMirrorConfig.Default.Npm.Count, result.Config.Npm.Count);
        Assert.Single(result.Config.GitHub);
        Assert.True(result.Config.AutoProbe);
    }

    [Fact]
    public void WriteThenRead_RoundTripsEveryField()
    {
        var custom = new SourceEndpoint
            ("custom-1", "我的镜像", SourceKind.Npm, "https://mirror.example.com/npm/", SourceRouteMode.MirrorBase)
            {
                LastKnownLatencyMs = 42
            };
        var config = new NetworkMirrorConfig
            (
             false,
             [.. NetworkMirrorConfig.Default.Npm, custom],
             NetworkMirrorConfig.Default.GitHub,
             new NetworkProxyConfig(true, "http://127.0.0.1:7890"),
             "custom-1",
             BuiltInSources.GitHubOfficialId,
             new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero),
             true
            );
        Assert.Null(Store.Write(config));

        var read = Store.Read();
        Assert.Null(read.Code);
        Assert.False(read.Config.AutoProbe);
        Assert.True(read.Config.AllowInsecureLan);
        Assert.Equal("custom-1", read.Config.PinnedNpm);
        Assert.Equal(new DateTimeOffset(2026, 11, 29, 12, 0, 0, TimeSpan.Zero), read.Config.LastProbeUtc);
        Assert.Equal("http://127.0.0.1:7890", read.Config.Proxy!.Url);
        var restored = read.Config.Npm.Single(s => s.Id == "custom-1");
        Assert.Equal(SourceRouteMode.MirrorBase, restored.Mode);
        Assert.Equal(42, restored.LastKnownLatencyMs);
        Assert.Contains(read.Config.Npm, s => s.Id == BuiltInSources.NpmOfficialId && s.IsOfficial);
    }

    [Fact]
    public void Write_FromConcurrentInstances_AllSucceedAndStayReadable()
    {
        // The settings coordinator and a probe run write the same file from different threads and store instances.
        var first = Store;
        var second = new SourceConfigStore(_files.Layout);
        var codes = new ConcurrentBag<string?>();
        Parallel.For(0, 40, i => codes.Add((i % 2 == 0 ? first : second).Write(NetworkMirrorConfig.Default)));

        Assert.All(codes, code => Assert.Null(code));
        var read = Store.Read();
        Assert.Null(read.Code);
        Assert.Equal(NetworkMirrorConfig.Default.Npm.Count, read.Config.Npm.Count);
        Assert.False(File.Exists(Store.CorruptPath) && read.Recovered, "a valid config must never be moved aside");
    }

    [Fact]
    public void Read_CorruptJson_FallsBackToDefaultsAndKeepsTheFileAside()
    {
        Directory.CreateDirectory(_files.Layout.HostStateDir);
        File.WriteAllText(Store.FilePath, "{ not json");

        var result = Store.Read();
        Assert.Equal(SourceConfigCodes.Corrupt, result.Code);
        Assert.Equal(NetworkMirrorConfig.Default.Npm.Count, result.Config.Npm.Count);
        Assert.True(File.Exists(Store.CorruptPath));
        Assert.Equal("{ not json", File.ReadAllText(Store.CorruptPath));
    }

    [Fact]
    public void Read_UnknownSchema_FallsBackToDefaults()
    {
        Directory.CreateDirectory(_files.Layout.HostStateDir);
        File.WriteAllText(Store.FilePath, "{\"schema\":99,\"autoProbe\":false}");

        var result = Store.Read();
        Assert.Equal(SourceConfigCodes.Corrupt, result.Code);
        Assert.True(result.Config.AutoProbe);
    }

    [Fact]
    public void Read_UnknownFieldsAndInvalidSources_AreIgnored()
    {
        Directory.CreateDirectory(_files.Layout.HostStateDir);
        File.WriteAllText
            (
             Store.FilePath, """
                             {
                               "schema": 1,
                               "autoProbe": false,
                               "futureField": { "ignored": true },
                               "npm": [
                                 { "id": "ok", "name": "ok", "baseUrl": "https://mirror.example.com/npm/", "mode": "direct" },
                                 { "id": "loopback", "name": "bad", "baseUrl": "http://127.0.0.1:8080/", "mode": "direct" },
                                 { "id": "ok", "name": "duplicate", "baseUrl": "https://other.example.com/", "mode": "direct" }
                               ],
                               "github": []
                             }
                             """
            );

        var result = Store.Read();
        Assert.Null(result.Code);
        Assert.False(result.Config.AutoProbe);
        Assert.Single(result.Config.Npm);
        Assert.Equal("ok", result.Config.Npm[0].Id);
        Assert.Single(result.Config.GitHub);
        Assert.True(result.Config.GitHub[0].IsOfficial);
    }

    [Fact]
    public void Write_LeavesNoTemporaryFile()
    {
        Assert.Null(Store.Write(NetworkMirrorConfig.Default));
        Assert.False(File.Exists(Store.FilePath + ".tmp"));
        Assert.True(File.Exists(Store.FilePath));
    }

    [Fact]
    public void Write_EmptyLists_StillReadsBackAsSomethingUsable()
    {
        var empty = NetworkMirrorConfig.Default with { Npm = [], GitHub = [] };
        Assert.Null(Store.Write(empty));
        var read = Store.Read();
        Assert.NotEmpty(read.Config.Npm);
        Assert.NotEmpty(read.Config.GitHub);
    }
}
