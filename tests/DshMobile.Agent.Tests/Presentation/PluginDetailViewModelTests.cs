#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using DshMobile.Agent.Presentation;
using Microsoft.Extensions.Time.Testing;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Presentation;

public sealed class PluginDetailViewModelTests
{
    [Fact]
    public async Task LoadInstalledAsync_FallsBackAcrossBundleLocalAndCatalogDocs_AndLoadsLiveSettings()
    {
        var gw = new FakeDetailGateway
        {
            BundleDetailResult = new PluginBundleDetailView(true, "locale", "locale/zh.md", "# 官方本地化文档")
        };
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog);

        // 1. 优先命中 pluginManager/readBundleDetail
        await vm.LoadInstalledAsync("include:demo-plugin");
        Assert.True(vm.State.IsInstalled);
        Assert.Equal("# 官方本地化文档", vm.State.MarkdownDocument);
        Assert.Equal("bundle-locale", vm.State.DocumentOrigin);
        Assert.True(vm.State.HasSettings);
        Assert.True(vm.State.SettingsWritable);
        Assert.Equal("demo-plugin", vm.State.SettingsNamespace);
        Assert.Equal(5, vm.State.SettingsRevision);
        Assert.Equal(3, vm.State.ConfigFields.Count);

        // 2. Bundle 无文档时回退本地安全读取
        gw.BundleDetailResult = new PluginBundleDetailView(false);
        ops.LocalDetailMarkdown = "# 本地 README 文档";
        await vm.LoadInstalledAsync("include:demo-plugin");
        Assert.Equal("# 本地 README 文档", vm.State.MarkdownDocument);
        Assert.Equal("local-readme", vm.State.DocumentOrigin);

        // 3. 本地也无文档时回退远端 npm README
        ops.LocalDetailMarkdown = null;
        await vm.LoadInstalledAsync("include:demo-plugin");
        Assert.Equal("# 远端 NPM README", vm.State.MarkdownDocument);
        Assert.Equal("npm-readme", vm.State.DocumentOrigin);
    }

    [Fact]
    public async Task LoadCatalogAsync_FusesInstalledStateAndSettings_WhenPackageIsInstalledLocally()
    {
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog);

        // 1. 远端包已在本机安装：融合运行态、启停与实时配置
        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.True(vm.State.IsInstalled);
        Assert.False(vm.State.CanInstall);
        Assert.True(vm.State.CanToggle);
        Assert.True(vm.State.CanUninstall);
        Assert.True(vm.State.HasSettings);
        Assert.Equal("# 远端 NPM README", vm.State.MarkdownDocument);
        Assert.Equal(["2.0.0", "1.0.0"], vm.State.AvailableVersions);

        // 2. 远端未安装包：展示安装入口，无本地配置区块
        await vm.LoadCatalogAsync("@thirdparty/not-installed");
        Assert.False(vm.State.IsInstalled);
        Assert.True(vm.State.CanInstall);
        Assert.False(vm.State.CanToggle);
        Assert.False(vm.State.CanUninstall);
        Assert.False(vm.State.HasSettings);
        Assert.Equal("@thirdparty/not-installed@1.0.0", vm.State.RecommendedInstallSpec);
    }

    [Fact]
    public async Task LoadCatalogAsync_SuccessDetail_IsReusedForFifteenMinutes()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache(timeProvider: time);
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog, catalogCache: cache);

        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(1, catalog.DetailCalls);
        Assert.Equal("2.0.0", vm.State.LatestCatalogVersion);

        // 15 分钟窗口内直接复用成功详情，不重复请求 registry。
        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(1, catalog.DetailCalls);

        time.Advance(TimeSpan.FromMinutes(15) + TimeSpan.FromSeconds(1));
        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(2, catalog.DetailCalls);
    }

    [Fact]
    public async Task LoadCatalogAsync_NpmTimeout_UsesShortNegativeCache_AndRetriesAfterExpiry()
    {
        var time = new FakeTimeProvider();
        var cache = new PluginCatalogCache
            (
             failureTtl: TimeSpan.FromSeconds(30),
             timeProvider: time
            );
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch { FailAsTimeout = true };
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog, catalogCache: cache);

        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(DshFailureCode.Timeout.ToString(), vm.State.FailureCode);
        Assert.Equal("plugins.catalog_detail_timeout", vm.State.FeedbackDiagnostic);
        Assert.Equal(1, catalog.DetailCalls);

        // 短 TTL 内命中负缓存：不重复等待 registry，失败仍如实返回。
        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(1, catalog.DetailCalls);
        Assert.Equal(DshFailureCode.Timeout.ToString(), vm.State.FailureCode);
        Assert.Equal("plugins.catalog_detail_timeout", vm.State.FeedbackDiagnostic);

        // 过期后允许复查。
        time.Advance(TimeSpan.FromSeconds(31));
        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(2, catalog.DetailCalls);
    }

    [Fact]
    public async Task LoadCatalogAsync_CallerCancellation_DoesNotWriteNegativeCache()
    {
        var cache = new PluginCatalogCache();
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch { CancelOnce = true };
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog, catalogCache: cache);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.LoadCatalogAsync("@thirdparty/demo-plugin"));

        Assert.Null(cache.TryGetFailure("@thirdparty/demo-plugin"));

        await vm.LoadCatalogAsync("@thirdparty/demo-plugin");
        Assert.Equal(2, catalog.DetailCalls);
        Assert.True(vm.State.IsInstalled);
    }

    [Fact]
    public async Task LoadInstalledAsync_PublishesFirstScreen_WhileBundleDocumentIsStillLoading()
    {
        var gw = new FakeDetailGateway
        {
            BundleDetailResult = new PluginBundleDetailView(true, "bundle", "README.md", "# Bundle README")
        };
        var ops = new FakeDetailOperations { LocalDetailMarkdown = "# Local README" };
        var catalog = new FakeDetailCatalogSearch();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel
            (gw, invService, ops, catalog, catalogCache: new PluginCatalogCache());

        var partial = new TaskCompletionSource<PluginDetailUiState>(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.StateChanged += state =>
        {
            if (state.IsPartial) partial.TrySetResult(state);
        };
        gw.BundleGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var load = vm.LoadInstalledAsync("@thirdparty/demo-plugin");

        // 本地包详情（毫秒级）读完后即发布首屏：不再等 bundle / npm。
        var first = await partial.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(first.IsLoading);
        Assert.True(first.IsInstalled);
        Assert.Equal("@thirdparty/demo-plugin", first.PackageName);
        Assert.Equal("# Local README", first.MarkdownDocument);
        Assert.Equal("local-readme", first.DocumentOrigin);
        Assert.False(load.IsCompleted);

        gw.BundleGate.SetResult(true);
        await load.WaitAsync(TimeSpan.FromSeconds(5));

        // 补齐阶段只增量替换文档字段，最终状态不再是「部分」。
        Assert.False(vm.State.IsPartial);
        Assert.False(vm.State.IsLoading);
        Assert.Equal("# Bundle README", vm.State.MarkdownDocument);
        Assert.Equal("bundle-readme", vm.State.DocumentOrigin);
    }

    [Fact]
    public async Task LoadInstalledAsync_SharesSettingsSnapshot_BetweenDetailLoads()
    {
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations { LocalDetailMarkdown = "# README" };
        var invService = new PluginInventoryService(gw, ops, cacheEnabled: true);
        await using var vm = new PluginDetailViewModel(gw, invService, ops);

        await vm.LoadInstalledAsync("@thirdparty/demo-plugin");
        await vm.LoadInstalledAsync("@thirdparty/demo-plugin");

        // 同一 30 秒窗口内两次详情加载共用一份 settings/describe 快照。
        Assert.Equal(1, gw.SettingsDescribeCalls);
    }

    [Fact]
    public async Task SaveResetAndConflictRefresh_FollowExpectedRevisionAndProtectSecrets()
    {
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops);

        await vm.LoadInstalledAsync("include:demo-plugin");
        Assert.Equal(5, vm.State.SettingsRevision);

        // 1. 实时保存单个字段：携带 expectedRevision=5，成功后 revision 推进到 6 且提示 live 生效
        var saveOutcome = await vm.SaveFieldAsync(["timeout"], PluginSettingsSchemaParser.EncodeNumber(30));
        Assert.True(saveOutcome.IsOk);
        Assert.Equal(5, gw.LastMutateExpectedRevision);
        Assert.Equal(6, vm.State.SettingsRevision);
        Assert.Equal("plugin_detail.status.config_saved_live", vm.State.StatusKey);
        Assert.Equal("30", Assert.Single(vm.State.ConfigFields, f => f.KeyDisplay == "timeout").CurrentValueJson);

        // 2. 单字段重置
        var resetFieldOutcome = await vm.ResetFieldAsync(["timeout"]);
        Assert.True(resetFieldOutcome.IsOk);
        Assert.Equal(6, gw.LastMutateExpectedRevision);
        Assert.Equal(7, vm.State.SettingsRevision);
        Assert.Equal("plugin_detail.status.config_field_reset", vm.State.StatusKey);

        // 3. 存在密钥槽位时全量重置：严禁调用 ReplaceSettingsAsync，仅对非密钥已覆盖项发 Mutate(unset)
        var resetAllWithSecret = await vm.ResetAllFieldsAsync();
        Assert.True(resetAllWithSecret.IsOk);
        Assert.Equal(0, gw.ReplaceCallCount);
        Assert.NotNull(gw.LastMutateOps);
        Assert.All
            (
             gw.LastMutateOps!, op =>
             {
                 Assert.Equal(SettingsPathOpKind.Unset, op.Op);
                 Assert.False(op.Path.SequenceEqual(["apiToken"]));
             }
            );
        Assert.Equal("plugin_detail.status.config_reset_preserving_secrets", vm.State.StatusKey);

        // 4. 遇 settings/conflict 自动重新拉取 describe 同步最新 revision（99）并提示重试
        gw.NextMutateConflict = true;
        gw.CurrentRevision = 99;
        var conflictOutcome = await vm.SaveFieldAsync(["enabled"], PluginSettingsSchemaParser.EncodeBoolean(false));
        Assert.False(conflictOutcome.IsOk);
        Assert.Equal(DshFailureCode.SettingsConflict, conflictOutcome.Error!.Code);
        Assert.Equal(99, vm.State.SettingsRevision);
        Assert.Equal("plugin_detail.status.config_conflict_refreshed", vm.State.StatusKey);

        // 5. 无密钥槽位时全量重置：走 ReplaceSettingsAsync({})
        gw.IncludeSecretSlot = false;
        await vm.LoadInstalledAsync("include:demo-plugin");
        var resetAllNoSecret = await vm.ResetAllFieldsAsync();
        Assert.True(resetAllNoSecret.IsOk);
        Assert.Equal(1, gw.ReplaceCallCount);
        Assert.Equal("plugin_detail.status.config_reset_all", vm.State.StatusKey);
    }

    [Fact]
    public async Task LifecycleActions_ToggleInstallUninstallRestart_UpdateDetailState()
    {
        var gw = new FakeDetailGateway();
        var ops = new FakeDetailOperations();
        var catalog = new FakeDetailCatalogSearch();
        var invService = new PluginInventoryService(gw, ops);
        await using var vm = new PluginDetailViewModel(gw, invService, ops, catalog);

        await vm.LoadInstalledAsync("include:demo-plugin");
        Assert.True(vm.State.Enabled);

        var toggleRes = await vm.SetEnabledAsync(false);
        Assert.True(toggleRes.IsOk);
        Assert.False(vm.State.Enabled);
        Assert.True(vm.State.RequiresDshRestart);

        var restartRes = await vm.RestartDshAsync();
        Assert.True(restartRes.IsOk);
        Assert.False(vm.State.RequiresDshRestart);
        Assert.Equal(1, ops.RestartCalls);

        await vm.LoadCatalogAsync("@thirdparty/not-installed");
        var installRes = await vm.InstallAsync();
        Assert.True(installRes.IsOk);
        Assert.Equal(1, ops.InstallCalls);
        Assert.True(vm.State.RequiresDshRestart);
    }

    [Fact]
    public async Task LoadInstalledAsync_LocalDocumentPresent_StillFetchesLatestVersionAndFlagsUpdate()
    {
        var gateway = new FakeDetailGateway
        {
            // 本地详情命中 README（markdown 非空），复现曾被“已有文档”短路的 L740 场景。
            BundleDetailResult = new PluginBundleDetailView(false)
        };
        var operations = new FakeDetailOperations
        {
            LocalDetailMarkdown = "# 本地 README 文档"
        };
        var catalogSearch = new FakeDetailCatalogSearch();
        var inventoryService = new PluginInventoryService(gateway, operations, catalogSearch);
        await using var viewModel = new PluginDetailViewModel(gateway, inventoryService, operations, catalogSearch);

        await viewModel.LoadInstalledAsync("include:demo-plugin");

        // 本地 README 必须原样保留，同时仍要检出远端最新版本与可升级状态。
        Assert.Equal("# 本地 README 文档", viewModel.State.MarkdownDocument);
        Assert.Equal("local-readme", viewModel.State.DocumentOrigin);
        Assert.Equal("2.0.0", viewModel.State.LatestCatalogVersion);
        Assert.True(viewModel.State.HasUpdate);
        Assert.True(viewModel.State.CanUpgrade);
        Assert.Equal("profile", viewModel.State.Availability);
        Assert.True(catalogSearch.DetailCalls >= 1);
    }

    [Fact]
    public async Task LoadInstalledAsync_OfflineCatalogFailure_KeepsLocalDocumentWithoutUpdate()
    {
        var gateway = new FakeDetailGateway
        {
            BundleDetailResult = new PluginBundleDetailView
                (
                 true, "locale", "locale/zh.md", "# 离线可用文档"
                )
        };
        var operations = new FakeDetailOperations();
        var catalogSearch = new FakeDetailCatalogSearch
        {
            DetailOutcome = Outcome<PluginCatalogDetailView>.Fail
                (
                 DshFailureCode.TransportLost, "plugins.catalog_detail_timeout"
                )
        };
        var inventoryService = new PluginInventoryService(gateway, operations, catalogSearch);
        await using var viewModel = new PluginDetailViewModel(gateway, inventoryService, operations, catalogSearch);

        await viewModel.LoadInstalledAsync("include:demo-plugin");

        Assert.Equal("# 离线可用文档", viewModel.State.MarkdownDocument);
        Assert.Null(viewModel.State.LatestCatalogVersion);
        Assert.False(viewModel.State.HasUpdate);
        Assert.False(viewModel.State.CanUpgrade);
    }

    [Fact]
    public async Task LoadInstalledAsync_InstallationShippedPackage_NeverOffersUpgrade()
    {
        var gateway = new FakeDetailGateway
        {
            Bundles = [CreateBundle("@thirdparty/demo-plugin", "installation", false)]
        };
        var operations = new FakeDetailOperations();
        var catalogSearch = new FakeDetailCatalogSearch();
        var inventoryService = new PluginInventoryService(gateway, operations, catalogSearch);
        await using var viewModel = new PluginDetailViewModel(gateway, inventoryService, operations, catalogSearch);

        await viewModel.LoadInstalledAsync("include:demo-plugin");

        Assert.Equal("installation", viewModel.State.Availability);
        Assert.True(viewModel.State.HasUpdate);
        Assert.False(viewModel.State.CanUpgrade);
    }

    [Fact]
    public async Task UpgradeAsync_WhenCanUpgrade_UpgradesAndKeepsRestartBanner()
    {
        var gateway = new FakeDetailGateway
        {
            BundleDetailResult = new PluginBundleDetailView
                (
                 true, "locale", "locale/zh.md", "# 文档"
                )
        };
        var operations = new FakeDetailOperations();
        var catalogSearch = new FakeDetailCatalogSearch();
        var inventoryService = new PluginInventoryService(gateway, operations, catalogSearch);
        await using var viewModel = new PluginDetailViewModel(gateway, inventoryService, operations, catalogSearch);
        await viewModel.LoadInstalledAsync("include:demo-plugin");
        Assert.True(viewModel.State.CanUpgrade);

        var result = await viewModel.UpgradeAsync();

        Assert.True(result.IsOk);
        Assert.Equal(1, operations.UpgradeCalls);
        Assert.Equal("@thirdparty/demo-plugin", operations.LastUpgradePackageName);
        Assert.Equal("2.0.0", operations.LastUpgradeTargetVersion);
        Assert.True(viewModel.State.RequiresDshRestart);
        Assert.Equal("plugins.status.upgraded", viewModel.State.StatusKey);
        Assert.False(viewModel.State.IsMutating);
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

    private sealed class FakeDetailGateway : DefaultDshGateway
    {
        public PluginBundleDetailView BundleDetailResult { get; set; } = new(false);
        public IReadOnlyList<PluginBundleInfoView> Bundles { get; init; } = [];
        public bool IncludeSecretSlot { get; set; } = true;
        public bool NextMutateConflict { get; set; }
        public long CurrentRevision { get; set; } = 5;
        public double CurrentTimeout { get; set; } = 15;
        public bool CurrentEnabled { get; set; } = true;
        public bool HasTimeoutOverride { get; set; } = true;
        public bool HasEnabledOverride { get; set; } = true;
        public long? LastMutateExpectedRevision { get; private set; }
        public IReadOnlyList<SettingsPathOp>? LastMutateOps { get; private set; }
        public int ReplaceCallCount { get; private set; }
        public int SettingsDescribeCalls { get; private set; }
        public TaskCompletionSource<bool>? BundleGate { get; set; }

        public override DshCapabilities Capabilities => new
            (
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             true,
             false,
             false,
             PluginBundles: true,
             PluginSettings: true
            );

        public override Task<Outcome<PluginInventoryView>> GetPluginInventoryAsync(CancellationToken ct = default)
        {
            var entries = new PluginInventoryEntryView[]
            {
                new("include:demo-plugin", "@thirdparty/demo-plugin", true, "active", "Demo Plugin", null, "演示插件简介")
            };
            return Task.FromResult(Outcome<PluginInventoryView>.Ok(new PluginInventoryView(false, entries)));
        }

        public override Task<Outcome<IReadOnlyList<PluginBundleInfoView>>> ListPluginBundlesAsync
            (CancellationToken ct = default)
        {
            if (Bundles.Count > 0) return Task.FromResult(Outcome<IReadOnlyList<PluginBundleInfoView>>.Ok(Bundles));

            var bundles = new PluginBundleInfoView[]
            {
                new
                    (
                     "@thirdparty/demo-plugin",
                     false,
                     "profile",
                     "1.0.0",
                     "Demo Plugin",
                     "演示插件简介",
                     true,
                     true,
                     false,
                     true,
                     [
                         new PluginBundleRowView
                             ("demo-plugin", "@thirdparty/demo-plugin", "Demo Plugin", "演示插件简介", "include:demo-plugin")
                     ],
                     []
                    )
            };
            return Task.FromResult(Outcome<IReadOnlyList<PluginBundleInfoView>>.Ok(bundles));
        }

        public override async Task<Outcome<PluginBundleDetailView>> ReadBundleDetailAsync
            (string bundleName, string language, CancellationToken ct = default)
        {
            if (BundleGate is { } gate) await gate.Task.WaitAsync(ct).ConfigureAwait(false);

            return Outcome<PluginBundleDetailView>.Ok(BundleDetailResult);
        }

        public override Task<Outcome<SettingsDescribeSnapshotView>> DescribeSettingsAsync
            (CancellationToken ct = default)
        {
            SettingsDescribeCalls++;
            return Task.FromResult
                (
                 Outcome<SettingsDescribeSnapshotView>.Ok
                     (
                      new SettingsDescribeSnapshotView(true, true, [BuildCurrentNsView()])
                     )
                );
        }

        public override Task<Outcome<SettingsNamespaceView>> MutateSettingsAsync
        (
            string ns,
            IReadOnlyList<SettingsPathOp> ops,
            long? expectedRevision = null,
            CancellationToken ct = default
        )
        {
            LastMutateExpectedRevision = expectedRevision;
            LastMutateOps = ops;
            if (NextMutateConflict)
            {
                NextMutateConflict = false;
                return Task.FromResult
                    (Outcome<SettingsNamespaceView>.Fail(DshFailureCode.SettingsConflict, "settings/conflict", true));
            }

            foreach (var op in ops)
                if (op.Path.SequenceEqual(["timeout"]))
                {
                    if (op.Op == SettingsPathOpKind.Set && op.Value is { } v)
                    {
                        CurrentTimeout = v.GetDouble();
                        HasTimeoutOverride = true;
                    }
                    else
                    {
                        CurrentTimeout = 10;
                        HasTimeoutOverride = false;
                    }
                }
                else if (op.Path.SequenceEqual(["enabled"]))
                {
                    if (op.Op == SettingsPathOpKind.Set && op.Value is { } v)
                    {
                        CurrentEnabled = v.GetBoolean();
                        HasEnabledOverride = true;
                    }
                    else
                    {
                        CurrentEnabled = false;
                        HasEnabledOverride = false;
                    }
                }

            CurrentRevision++;
            return Task.FromResult(Outcome<SettingsNamespaceView>.Ok(BuildCurrentNsView()));
        }

        public override Task<Outcome<SettingsNamespaceView>> ReplaceSettingsAsync
        (
            string ns,
            JsonElement section,
            long? expectedRevision = null,
            CancellationToken ct = default
        )
        {
            ReplaceCallCount++;
            CurrentTimeout = 10;
            CurrentEnabled = false;
            HasTimeoutOverride = false;
            HasEnabledOverride = false;
            CurrentRevision++;
            return Task.FromResult(Outcome<SettingsNamespaceView>.Ok(BuildCurrentNsView()));
        }

        private SettingsNamespaceView BuildCurrentNsView()
        {
            var secretSchema = IncludeSecretSlot
                                   ? ""","apiToken":{"type":"string","meta":{"role":"secret","description":"访问令牌"}}"""
                                   : string.Empty;
            var schemaJson =
                $$$"""{"type":"object","dict":{"enabled":{"type":"boolean"},"timeout":{"type":"number","meta":{"min":1,"max":120}}{{{secretSchema}}}}}""";
            var valueJson =
                $$$"""{"enabled":{{{(CurrentEnabled ? "true" : "false")}}},"timeout":{{{CurrentTimeout}}}}""";
            var userParts = new List<string>();
            if (HasEnabledOverride) userParts.Add($"\"enabled\":{(CurrentEnabled ? "true" : "false")}");
            if (HasTimeoutOverride) userParts.Add($"\"timeout\":{CurrentTimeout}");
            var userJson = "{" + string.Join(',', userParts) + "}";

            using var schemaDoc = JsonDocument.Parse(schemaJson);
            using var valDoc = JsonDocument.Parse(valueJson);
            using var userDoc = JsonDocument.Parse(userJson);

            IReadOnlyList<SettingsSecretSlotView> secrets = IncludeSecretSlot
                                                                ? [new SettingsSecretSlotView(["apiToken"], true)]
                                                                : [];

            return new SettingsNamespaceView
                (
                 "demo-plugin",
                 true,
                 schemaDoc.RootElement.Clone(),
                 valDoc.RootElement.Clone(),
                 null,
                 userDoc.RootElement.Clone(),
                 "live",
                 secrets,
                 CurrentRevision
                );
        }
    }

    private sealed class FakeDetailOperations : IPluginOperations
    {
        public string? LocalDetailMarkdown { get; set; }
        public int InstallCalls { get; private set; }
        public int RestartCalls { get; private set; }
        public int UpgradeCalls { get; private set; }
        public string? LastUpgradePackageName { get; private set; }
        public string? LastUpgradeTargetVersion { get; private set; }

        public Task<Outcome<IReadOnlyList<PluginInstalledPackageView>>> ListInstalledPackagesAsync
            (CancellationToken ct = default)
        {
            return Task.FromResult
                (
                 Outcome<IReadOnlyList<PluginInstalledPackageView>>.Ok
                     (
                      [
                          new PluginInstalledPackageView
                              (
                               "@thirdparty/demo-plugin", "1.0.0", HasBundleManifest: true, Description: "演示插件简介"
                              )
                      ]
                     )
                );
        }

        public Task<Outcome<PluginLocalPackageDetailView>> ReadLocalPackageDetailAsync
            (string packageName, string language, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace
                    (LocalDetailMarkdown))
                return Task.FromResult(Outcome<PluginLocalPackageDetailView>.Fail(DshFailureCode.Unsupported));
            return Task.FromResult
                (
                 Outcome<PluginLocalPackageDetailView>.Ok
                     (
                      new PluginLocalPackageDetailView
                          (
                           packageName,
                           "1.0.0",
                           Markdown: LocalDetailMarkdown,
                           DocumentOrigin: "readme",
                           DocumentPath: "README.md"
                          )
                     )
                );
        }

        public Task<Outcome<Unit>> InstallPackageAsync(string packageSpec, CancellationToken ct = default)
        {
            InstallCalls++;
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
            RestartCalls++;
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

    private sealed class FakeDetailCatalogSearch : IPluginCatalogSearch
    {
        public Outcome<PluginCatalogDetailView>? DetailOutcome { get; set; }
        public bool FailAsTimeout { get; set; }
        public bool CancelOnce { get; set; }
        public int DetailCalls { get; private set; }

        public Task<Outcome<PluginCatalogSearchResult>> SearchAsync
            (string query, int limit = 25, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<PluginCatalogSearchResult>.Ok(new PluginCatalogSearchResult([], 0)));
        }

        public Task<Outcome<PluginCatalogDetailView>> GetPackageDetailAsync
            (string packageName, CancellationToken ct = default)
        {
            DetailCalls++;
            if (CancelOnce && DetailCalls == 1)
                return Task.FromException<Outcome<PluginCatalogDetailView>>(new OperationCanceledException());
            if (FailAsTimeout)
                return Task.FromResult
                    (
                     Outcome<PluginCatalogDetailView>.Fail
                         (
                          DshFailureCode.Timeout,
                          "plugins.catalog_detail_timeout",
                          true
                         )
                    );
            if (DetailOutcome is { } predefined) return Task.FromResult(predefined);

            if (packageName == "@thirdparty/demo-plugin")
                return Task.FromResult
                    (
                     Outcome<PluginCatalogDetailView>.Ok
                         (
                          new PluginCatalogDetailView
                              (
                               "@thirdparty/demo-plugin",
                               "2.0.0",
                               "远端简介",
                               "# 远端 NPM README",
                               ["dsh", "demo"],
                               "MIT",
                               "Bob",
                               "https://example.com/demo",
                               "https://github.com/example/demo",
                               "https://www.npmjs.com/package/@thirdparty/demo-plugin",
                               ["2.0.0", "1.0.0"],
                               false,
                               true,
                               false,
                               "@thirdparty/demo-plugin@2.0.0"
                              )
                         )
                    );

            return Task.FromResult
                (
                 Outcome<PluginCatalogDetailView>.Ok
                     (
                      new PluginCatalogDetailView
                          (
                           packageName,
                           "1.0.0",
                           "未安装远端插件",
                           "# 未安装插件文档",
                           ["dsh"],
                           "Apache-2.0",
                           "Carol",
                           null,
                           null,
                           $"https://www.npmjs.com/package/{packageName}",
                           ["1.0.0"],
                           false,
                           true,
                           true,
                           $"{packageName}@1.0.0"
                          )
                     )
                );
        }
    }
}
