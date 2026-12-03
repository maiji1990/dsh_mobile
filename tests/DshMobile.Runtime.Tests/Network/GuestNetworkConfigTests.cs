#region

using DshMobile.Core.Network;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Network;

#endregion

namespace DshMobile.Runtime.Tests.Network;

/// <summary>Managed guest npm / git files and the environment that points at them (ADR-0040 decision 6 / 7).</summary>
public sealed class GuestNetworkConfigTests : IDisposable
{
    private readonly TempFiles _files = new();

    private RuntimeLayout Layout => _files.Layout;

    private string BaseRootfs => Path.Combine(Layout.RuntimeCurrentDir, "base");

    public void Dispose()
    {
        _files.Dispose();
    }

    private void CreateRootfs()
    {
        Directory.CreateDirectory(Path.Combine(BaseRootfs, "root"));
        Directory.CreateDirectory(Path.Combine(BaseRootfs, "etc"));
    }

    private static SourceEndpoint Prefix(string id = "gh-prefix")
    {
        return new SourceEndpoint(id, id, SourceKind.GitHub, "https://gh.example.com/", SourceRouteMode.PrefixProxy);
    }

    private static SourceEndpoint MirrorEndpoint(string id = "gh-mirror")
    {
        return new SourceEndpoint(id, id, SourceKind.GitHub, "https://mirror.example.com/", SourceRouteMode.MirrorBase);
    }

    private static NetworkMirrorConfig ConfigWith(SourceEndpoint gitHub, SourceKind kind = SourceKind.GitHub)
    {
        return kind == SourceKind.GitHub
                   ? NetworkMirrorConfig.Default with { GitHub = [gitHub] }
                   : NetworkMirrorConfig.Default with { Npm = [gitHub] };
    }

    [Fact]
    public void Sync_WritesBothManagedFiles_ForTheDirectDefault()
    {
        var result = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);

        Assert.Null(result.Code);
        Assert.Equal(2, result.FilesWritten);
        Assert.Equal("direct", result.GitMode);
        Assert.Equal("https://registry.npmjs.org/", result.NpmRegistry);
        var npmrc = File.ReadAllText(GuestNetworkPaths.NpmrcHostPath(Layout));
        Assert.Contains("registry=https://registry.npmjs.org/", npmrc);
        Assert.Contains("# Managed by DSH Mobile", npmrc);
        Assert.Equal("", File.ReadAllText(GuestNetworkPaths.GitConfigHostPath(Layout)));
        Assert.StartsWith(Layout.UserDataDir, GuestNetworkPaths.NpmrcHostPath(Layout));
    }

    [Fact]
    public void Sync_WritesPrefixInsteadOf_ForAPrefixProxy()
    {
        var result = GuestNetworkConfigSync.Sync(Layout, ConfigWith(Prefix()), gitHubEndpoint: Prefix());

        Assert.Equal("prefix", result.GitMode);
        var git = File.ReadAllText(GuestNetworkPaths.GitConfigHostPath(Layout));
        Assert.Contains("[url \"https://gh.example.com/https://github.com/\"]", git);
        Assert.Contains("insteadOf = https://github.com/", git);
    }

    [Fact]
    public void Sync_WritesMirrorInsteadOf_ForAMirrorBase()
    {
        var result = GuestNetworkConfigSync.Sync
            (Layout, ConfigWith(MirrorEndpoint()), gitHubEndpoint: MirrorEndpoint());

        Assert.Equal("mirror", result.GitMode);
        Assert.Contains
            (
             "[url \"https://mirror.example.com/github.com/\"]",
             File.ReadAllText(GuestNetworkPaths.GitConfigHostPath(Layout))
            );
    }

    [Fact]
    public void Sync_IncludesTheOriginalSystemGitConfig_WhenTheLayerHasOne()
    {
        CreateRootfs();
        File.WriteAllText(Path.Combine(BaseRootfs, "etc", "gitconfig"), "[core]\n\teditor = true\n");

        GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);

        var git = File.ReadAllText(GuestNetworkPaths.GitConfigHostPath(Layout));
        Assert.StartsWith("[include]\n\tpath = /etc/gitconfig\n", git);
    }

    [Fact]
    public void Sync_IsIdempotent_AndWritesNothingTheSecondTime()
    {
        var first = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);
        var second = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);

        Assert.Equal(2, first.FilesWritten);
        Assert.Equal(0, second.FilesWritten);
    }

    [Fact]
    public void Sync_WriteFailure_ReturnsAStableCode_AndStillBuildsTheEnvironment()
    {
        var networkDir = GuestNetworkPaths.HostDir(Layout);
        Directory.CreateDirectory(Path.GetDirectoryName(networkDir)!);
        File.WriteAllText(networkDir, "not a directory");

        var result = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);

        Assert.NotNull(result.Code);
        Assert.StartsWith(GuestNetworkConfigSync.WriteFailed, result.Code);
        Assert.NotNull(result.Environment);
    }

    [Fact]
    public void Environment_WithoutUserNpmrc_PointsUserConfigAtTheManagedFile()
    {
        var result = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);
        var env = result.Environment.Build();

        Assert.False(result.Environment.UserNpmrcPresent);
        Assert.Equal("/root/projects/.dsh/dshmobile/network/npmrc", env["npm_config_userconfig"]);
        Assert.Equal("/root/projects/.dsh/dshmobile/network/gitconfig", env["GIT_CONFIG_SYSTEM"]);
        Assert.False(env.ContainsKey("NPM_CONFIG_GLOBALCONFIG"));
        Assert.False(env.ContainsKey("HTTP_PROXY"));
    }

    [Fact]
    public void Environment_WithUserNpmrc_UsesGlobalconfigAndTheRegistrySnapshot()
    {
        CreateRootfs();
        File.WriteAllText(Path.Combine(BaseRootfs, "root", ".npmrc"), "registry=https://user.example.com/");

        var result = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default);
        var env = result.Environment.Build();

        Assert.True(result.Environment.UserNpmrcPresent);
        Assert.Equal("/root/projects/.dsh/dshmobile/network/npmrc", env["NPM_CONFIG_GLOBALCONFIG"]);
        Assert.Equal("https://registry.npmjs.org/", env["npm_config_registry"]);
        Assert.False(env.ContainsKey("npm_config_userconfig"));
    }

    [Fact]
    public void Environment_Proxy_AddsBothCasesAndForcesLoopbackExclusion()
    {
        var config = NetworkMirrorConfig.Default with
        {
            Proxy = new NetworkProxyConfig(true, "http://192.168.1.2:7890")
        };

        var env = GuestNetworkConfigSync.Sync(Layout, config).Environment.Build();

        Assert.Equal("http://192.168.1.2:7890", env["HTTP_PROXY"]);
        Assert.Equal("http://192.168.1.2:7890", env["HTTPS_PROXY"]);
        Assert.Equal("http://192.168.1.2:7890", env["http_proxy"]);
        Assert.Equal("http://192.168.1.2:7890", env["https_proxy"]);
        Assert.Equal("127.0.0.1,localhost,::1", env["NO_PROXY"]);
        Assert.Equal("127.0.0.1,localhost,::1", env["no_proxy"]);
    }

    [Fact]
    public void Environment_DisabledProxy_AddsNoProxyVariables()
    {
        var env = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default).Environment.Build();

        Assert.DoesNotContain(env.Keys, key => key.Contains("PROXY", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Choose_UsesThePinnedSource_WhenAutoProbeIsOff()
    {
        var pinned = new SourceEndpoint
            ("npm-tencent", "腾讯云", SourceKind.Npm, "https://mirrors.cloud.tencent.com/npm/", SourceRouteMode.Direct);
        var config = new NetworkMirrorConfig
            (
             false,
             [.. NetworkMirrorConfig.Default.Npm, pinned],
             NetworkMirrorConfig.Default.GitHub,
             PinnedNpm: "npm-tencent"
            );

        var result = GuestNetworkConfigSync.Sync(Layout, config);

        Assert.Equal("https://mirrors.cloud.tencent.com/npm/", result.NpmRegistry);
        Assert.Contains
            (
             "registry=https://mirrors.cloud.tencent.com/npm/",
             File.ReadAllText(GuestNetworkPaths.NpmrcHostPath(Layout))
            );
        await Task.CompletedTask;
    }

    [Fact]
    public void ProotEnvironment_MergesTheManagedEntries_OnlyWhenGiven()
    {
        var builder = new ProotCommandBuilder(Layout);
        var network = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default).Environment;

        var without = builder.Environment("dsh");
        var with = builder.Environment("dsh", network);

        Assert.False(without.ContainsKey("GIT_CONFIG_SYSTEM"));
        Assert.Equal("/root/projects/.dsh/dshmobile/network/gitconfig", with["GIT_CONFIG_SYSTEM"]);
        Assert.Equal("/root/projects/.dsh/dshmobile/network/npmrc", with["npm_config_userconfig"]);
    }

    [Fact]
    public void TerminalEnvironment_AppendsTheManagedEntries_AndIsUnchangedWithoutThem()
    {
        var network = GuestNetworkConfigSync.Sync(Layout, NetworkMirrorConfig.Default).Environment;

        var plain = new TerminalCommandBuilder(Layout).Environment();
        var merged = new TerminalCommandBuilder(Layout, network).Environment();

        Assert.DoesNotContain("GIT_CONFIG_SYSTEM=/root/projects/.dsh/dshmobile/network/gitconfig", plain);
        Assert.Contains("GIT_CONFIG_SYSTEM=/root/projects/.dsh/dshmobile/network/gitconfig", merged);
        Assert.Contains("npm_config_userconfig=/root/projects/.dsh/dshmobile/network/npmrc", merged);
    }

    [Fact]
    public void Bootstrap_WritesTheFiles_AndReturnsTheEnvironment()
    {
        var env = GuestNetworkBootstrap.Start(Layout);

        Assert.NotNull(env);
        Assert.True(File.Exists(GuestNetworkPaths.NpmrcHostPath(Layout)));
        Assert.True(File.Exists(GuestNetworkPaths.GitConfigHostPath(Layout)));
    }
}
