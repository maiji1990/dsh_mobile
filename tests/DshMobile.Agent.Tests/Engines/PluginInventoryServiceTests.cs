#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;

#endregion

namespace DshMobile.Agent.Tests.Engines;

/// <summary>插件清单合并、更新检查与受控升级的引擎层用例。</summary>
public sealed class PluginInventoryServiceTests
{
    private const string ThirdPartyPackage = "@thirdparty/demo-plugin";
    private const string BuiltinPackage = "@deepseek-ai/dsh-web-app";
    private const string ProtectedPackage = "@deepseek-ai/dsh-base";

    [Fact]
    public async Task LoadInventoryAsync_MergesAvailability_FromListBundles()
    {
        var gateway = new StubGateway
        {
            Entries =
            [
                new PluginInventoryEntryView("include:third-party", ThirdPartyPackage, true, "active"),
                new PluginInventoryEntryView("include:builtin", BuiltinPackage, true, "active")
            ],
            Bundles =
            [
                CreateBundle(ThirdPartyPackage, "profile", true),
                CreateBundle(BuiltinPackage, "installation", false)
            ]
        };
        var operations = new StubOperations
        {
            InstalledPackages = [new PluginInstalledPackageView(ThirdPartyPackage, "1.0.0")]
        };
        var service = new PluginInventoryService(gateway, operations);

        var outcome = await service.LoadInventoryAsync();

        Assert.True(outcome.IsOk);
        var entries = outcome.Value!.Entries;
        Assert.Equal("profile", Assert.Single(entries, entry => entry.PackageName == ThirdPartyPackage).Availability);
        Assert.Equal("installation", Assert.Single(entries, entry => entry.PackageName == BuiltinPackage).Availability);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_MarksOnlyProfileOwnedPackages_AsUpdatable()
    {
        var gateway = new StubGateway
        {
            Entries =
            [
                new PluginInventoryEntryView("include:third-party", ThirdPartyPackage, true, "active"),
                new PluginInventoryEntryView("include:builtin", BuiltinPackage, true, "active"),
                new PluginInventoryEntryView("include:protected", ProtectedPackage, true, "active")
            ],
            Bundles =
            [
                CreateBundle(ThirdPartyPackage, "profile", true),
                CreateBundle(BuiltinPackage, "installation", false),
                CreateBundle(ProtectedPackage, "profile", true)
            ]
        };
        var operations = new StubOperations
        {
            InstalledPackages =
            [
                new PluginInstalledPackageView(ThirdPartyPackage, "1.0.0"),
                new PluginInstalledPackageView(ProtectedPackage, "1.0.0")
            ]
        };
        var catalogSearch = new StubCatalogSearch
        {
            LatestVersions =
            {
                [ThirdPartyPackage] = "2.0.0",
                [BuiltinPackage] = "2.0.0",
                [ProtectedPackage] = "2.0.0"
            }
        };
        var service = new PluginInventoryService(gateway, operations, catalogSearch);
        var inventory = await service.LoadInventoryAsync();
        Assert.True(inventory.IsOk);

        var outcome = await service.CheckForUpdatesAsync(inventory.Value!.Entries);

        Assert.True(outcome.IsOk);
        var result = outcome.Value!;
        Assert.Equal(1, result.CheckedCount);
        Assert.Equal(0, result.FailedCount);

        var thirdParty = Assert.Single(result.Entries, entry => entry.PackageName == ThirdPartyPackage);
        Assert.Equal("2.0.0", thirdParty.LatestVersion);
        Assert.True(thirdParty.HasUpdate);
        Assert.True(thirdParty.CanUpgrade);

        var builtin = Assert.Single(result.Entries, entry => entry.PackageName == BuiltinPackage);
        Assert.False(builtin.HasUpdate);
        Assert.False(builtin.CanUpgrade);

        var protectedEntry = Assert.Single(result.Entries, entry => entry.PackageName == ProtectedPackage);
        Assert.False(protectedEntry.HasUpdate);
        Assert.False(protectedEntry.CanUpgrade);
    }

    [Fact]
    public async Task CheckForUpdatesAsync_UnsupportedCatalogSearch_ReturnsUnsupported()
    {
        var gateway = new StubGateway
        {
            Entries = [new PluginInventoryEntryView("include:third-party", ThirdPartyPackage, true, "active")],
            Bundles = [CreateBundle(ThirdPartyPackage, "profile", true)]
        };
        var operations = new StubOperations
        {
            InstalledPackages = [new PluginInstalledPackageView(ThirdPartyPackage, "1.0.0")]
        };
        var service = new PluginInventoryService(gateway, operations);
        var inventory = await service.LoadInventoryAsync();
        Assert.True(inventory.IsOk);

        var outcome = await service.CheckForUpdatesAsync(inventory.Value!.Entries);

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.Unsupported, outcome.Error!.Code);
    }

    [Fact]
    public async Task UpgradePluginAsync_InvalidOrProtectedSpec_ZerosUpgradeCalls()
    {
        var operations = new StubOperations();
        var service = new PluginInventoryService(new StubGateway(), operations);

        var invalidVersion = await service.UpgradePluginAsync(ThirdPartyPackage, "^2.0.0");
        Assert.False(invalidVersion.IsOk);
        Assert.Equal(DshFailureCode.InvalidState, invalidVersion.Error!.Code);

        var protectedPackage = await service.UpgradePluginAsync(ProtectedPackage, "2.0.0");
        Assert.False(protectedPackage.IsOk);
        Assert.Equal(DshFailureCode.InvalidState, protectedPackage.Error!.Code);

        var invalidName = await service.UpgradePluginAsync("../evil", "2.0.0");
        Assert.False(invalidName.IsOk);

        Assert.Equal(0, operations.UpgradeCalls);
    }

    [Fact]
    public async Task UpgradePluginAsync_ValidSpec_CallsRuntimeAndMarksRestartRequired()
    {
        var operations = new StubOperations();
        var service = new PluginInventoryService(new StubGateway(), operations);

        var outcome = await service.UpgradePluginAsync(ThirdPartyPackage, "2.0.0");

        Assert.True(outcome.IsOk);
        Assert.Equal(1, operations.UpgradeCalls);
        Assert.Equal(ThirdPartyPackage, operations.LastUpgradePackageName);
        Assert.Equal("2.0.0", operations.LastUpgradeTargetVersion);
        Assert.True(outcome.Value!.Succeeded);
        Assert.True(outcome.Value.RequiresDshRestart);
        Assert.Equal(PluginMutationKind.Upgrade, outcome.Value.Kind);
        Assert.Equal("2.0.0", outcome.Value.ToVersion);
        Assert.True(service.RequiresDshRestart);
    }

    [Fact]
    public async Task LoadInventoryAsync_CacheEnabled_ReusesSnapshot_UntilInvalidated()
    {
        var gateway = new StubGateway
        {
            Entries = [new PluginInventoryEntryView("include:third-party", ThirdPartyPackage, true, "active")]
        };
        var service = new PluginInventoryService(gateway, new StubOperations(), cacheEnabled: true);

        Assert.True((await service.LoadInventoryAsync()).IsOk);
        Assert.True((await service.LoadInventoryAsync()).IsOk);
        // 30 秒窗口内「列表 → 详情」只跑一次 guest CLI / 清单 RPC。
        Assert.Equal(1, gateway.InventoryCalls);

        service.InvalidateInventory();
        Assert.True((await service.LoadInventoryAsync()).IsOk);
        Assert.Equal(2, gateway.InventoryCalls);
    }

    [Fact]
    public async Task LoadInventoryAsync_CacheDisabled_AlwaysRefetches()
    {
        var gateway = new StubGateway();
        var service = new PluginInventoryService(gateway, new StubOperations());

        await service.LoadInventoryAsync();
        await service.LoadInventoryAsync();

        Assert.Equal(2, gateway.InventoryCalls);
    }

    [Fact]
    public async Task LoadInventoryAsync_ConcurrentCallers_ShareOneGatewayRoundTrip()
    {
        var gateway = new StubGateway
        {
            InventoryGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var service = new PluginInventoryService(gateway, new StubOperations(), cacheEnabled: true);

        var first = service.LoadInventoryAsync();
        var second = service.LoadInventoryAsync();
        gateway.InventoryGate!.SetResult(true);

        var results = await Task.WhenAll(first, second);

        Assert.All(results, result => Assert.True(result.IsOk));
        Assert.Equal(1, gateway.InventoryCalls);
    }

    [Fact]
    public async Task LoadInventoryAsync_CallerCancellation_DoesNotPoisonSharedSnapshot()
    {
        using var cts = new CancellationTokenSource();
        var gateway = new StubGateway
        {
            InventoryGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var service = new PluginInventoryService(gateway, new StubOperations(), cacheEnabled: true);

        var cancelled = service.LoadInventoryAsync(ct: cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);

        // 页面销毁只结束自己的等待：共享任务继续完成并写入快照，后续调用不再重跑。
        gateway.InventoryGate!.SetResult(true);
        var next = await service.LoadInventoryAsync();

        Assert.True(next.IsOk);
        Assert.Equal(1, gateway.InventoryCalls);
    }

    [Fact]
    public async Task GetSettingsSnapshotAsync_CacheEnabled_ReusesSnapshot_AndRestartInvalidates()
    {
        var gateway = new StubGateway();
        var service = new PluginInventoryService(gateway, new StubOperations(), cacheEnabled: true);

        Assert.True((await service.GetSettingsSnapshotAsync()).IsOk);
        Assert.True((await service.GetSettingsSnapshotAsync()).IsOk);
        Assert.Equal(1, gateway.SettingsCalls);

        service.NotifyHostRestarted();
        Assert.True((await service.GetSettingsSnapshotAsync()).IsOk);
        Assert.Equal(2, gateway.SettingsCalls);
    }

    private static PluginBundleInfoView CreateBundle(string name, string availability, bool removable)
    {
        return new PluginBundleInfoView
            (
             name,
             false,
             availability,
             "1.0.0",
             null,
             null,
             true,
             true,
             false,
             removable,
             [],
             []
            );
    }

    private sealed class StubGateway : DefaultDshGateway
    {
        public IReadOnlyList<PluginInventoryEntryView> Entries { get; init; } = [];
        public IReadOnlyList<PluginBundleInfoView> Bundles { get; init; } = [];
        public TaskCompletionSource<bool>? InventoryGate { get; init; }
        public int InventoryCalls { get; private set; }
        public int SettingsCalls { get; private set; }

        public override async Task<Outcome<PluginInventoryView>> GetPluginInventoryAsync(CancellationToken ct = default)
        {
            InventoryCalls++;
            if (InventoryGate is { } gate) await gate.Task.WaitAsync(ct).ConfigureAwait(false);

            return Outcome<PluginInventoryView>.Ok(new PluginInventoryView(false, Entries));
        }

        public override Task<Outcome<IReadOnlyList<PluginBundleInfoView>>> ListPluginBundlesAsync
            (CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<IReadOnlyList<PluginBundleInfoView>>.Ok(Bundles));
        }

        public override Task<Outcome<SettingsDescribeSnapshotView>> DescribeSettingsAsync
            (CancellationToken ct = default)
        {
            SettingsCalls++;
            return Task.FromResult
                (
                 Outcome<SettingsDescribeSnapshotView>.Ok
                     (
                      new SettingsDescribeSnapshotView(true, true, [])
                     )
                );
        }
    }

    private sealed class StubOperations : IPluginOperations
    {
        public IReadOnlyList<PluginInstalledPackageView> InstalledPackages { get; init; } = [];
        public int UpgradeCalls { get; private set; }
        public string? LastUpgradePackageName { get; private set; }
        public string? LastUpgradeTargetVersion { get; private set; }

        public Task<Outcome<IReadOnlyList<PluginInstalledPackageView>>> ListInstalledPackagesAsync
            (CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<IReadOnlyList<PluginInstalledPackageView>>.Ok(InstalledPackages));
        }

        public Task<Outcome<Unit>> InstallPackageAsync(string packageSpec, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
        }

        public Task<Outcome<Unit>> UninstallPackageAsync(string packageName, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
        }

        public Task<Outcome<Unit>> SetPluginEnabledAsync
            (string entryId, string moduleName, bool enabled, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
        }

        public Task<Outcome<Unit>> RestartDshHostAsync(CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
        }

        public Task<Outcome<Unit>> UpgradePackageAsync
            (string packageName, string targetVersion, CancellationToken ct = default)
        {
            UpgradeCalls++;
            LastUpgradePackageName = packageName;
            LastUpgradeTargetVersion = targetVersion;
            return Task.FromResult(Outcome<Unit>.Ok(Unit.Value));
        }
    }

    private sealed class StubCatalogSearch : IPluginCatalogSearch
    {
        public Dictionary<string, string?> LatestVersions { get; } = new(StringComparer.Ordinal);

        public Task<Outcome<PluginCatalogSearchResult>> SearchAsync
            (string query, int limit = 25, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<PluginCatalogSearchResult>.Ok(new PluginCatalogSearchResult([], 0)));
        }

        public Task<Outcome<PluginCatalogDetailView>> GetPackageDetailAsync
            (string packageName, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<PluginCatalogDetailView>.Fail(DshFailureCode.Unsupported));
        }

        public Task<Outcome<IReadOnlyList<PluginLatestVersionView>>> GetLatestVersionsAsync
        (
            IReadOnlyList<string> packageNames,
            CancellationToken ct = default
        )
        {
            IReadOnlyList<PluginLatestVersionView> results = packageNames
                                                            .Select
                                                                 (packageName => new PluginLatestVersionView
                                                                      (
                                                                       packageName,
                                                                       LatestVersions.GetValueOrDefault(packageName)
                                                                      )
                                                                 )
                                                            .ToArray();
            return Task.FromResult(Outcome<IReadOnlyList<PluginLatestVersionView>>.Ok(results));
        }
    }
}
