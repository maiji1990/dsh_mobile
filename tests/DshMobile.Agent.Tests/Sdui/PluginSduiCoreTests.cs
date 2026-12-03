#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using System.Globalization;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     SDUI 文档模型、校验器、求值器与版本化缓存的核心单元测试（ADR-0038 后不再有 Agent 生成链路）。
///     覆盖完整 dsh-opencode-go 样式文档、安全拦截、格式化求值、缓存回退/失效/自愈与派生文档落盘约束。
/// </summary>
public sealed class PluginSduiCoreTests : IDisposable
{
    private const string PackageName = "dsh-opencode-go";
    private const string PackageVersion = "1.2.3";

    private const string FullDocumentJson = """
                                            {
                                              "schemaVersion": 1,
                                              "pluginPackage": "dsh-opencode-go",
                                              "pluginVersion": "1.2.3",
                                              "title": "OpenCode Go 用量",
                                              "subtitle": "套餐与配额",
                                              "settingsNamespace": "opencode-go",
                                              "sources": [
                                                {
                                                  "id": "usage",
                                                  "kind": "rpc",
                                                  "endpoint": "openCodeGo/usage",
                                                  "argsTemplate": { "input": {} },
                                                  "refreshIntervalSec": 30,
                                                  "autoLoad": true
                                                },
                                                {
                                                  "id": "prefs",
                                                  "kind": "settings",
                                                  "namespace": "opencode-go"
                                                }
                                              ],
                                              "initialUiState": { "range": "7d" },
                                              "tabs": [
                                                {
                                                  "id": "overview",
                                                  "label": "概览",
                                                  "blocks": [
                                                    { "type": "status_banner", "tone": "info", "titleBind": "sources.usage.status" },
                                                    {
                                                      "type": "metric_grid",
                                                      "items": [
                                                        {
                                                          "label": "剩余额度",
                                                          "valueBind": "sources.usage.limit",
                                                          "unit": "USD",
                                                          "format": "microCentsUsd",
                                                          "monospace": true
                                                        }
                                                      ]
                                                    },
                                                    {
                                                      "type": "quota_bar",
                                                      "label": "本月用量",
                                                      "percentBind": "sources.usage.percent",
                                                      "resetAtBind": "sources.usage.resetAt"
                                                    },
                                                    {
                                                      "type": "key_value_list",
                                                      "items": [ { "label": "套餐", "valueBind": "sources.usage.plan" } ]
                                                    },
                                                    {
                                                      "type": "segmented_switch",
                                                      "stateKey": "range",
                                                      "options": [
                                                        { "value": "7d", "label": "7 天" },
                                                        { "value": "30d", "label": "30 天" }
                                                      ],
                                                      "onChangeActionId": "refresh"
                                                    },
                                                    {
                                                      "type": "list_section",
                                                      "itemsBind": "sources.usage.items",
                                                      "itemTitleBind": "item.title",
                                                      "itemSubtitleBind": "item.subtitle",
                                                      "emptyText": "暂无记录"
                                                    },
                                                    {
                                                      "type": "action_bar",
                                                      "actions": [ { "label": "刷新", "style": "primary", "actionId": "refresh" } ]
                                                    },
                                                    { "type": "external_link", "title": "官方文档", "url": "https://example.com/docs" },
                                                    { "type": "settings_bridge", "title": "配置", "namespace": "opencode-go" }
                                                  ]
                                                }
                                              ],
                                              "actions": [
                                                { "id": "refresh", "kind": "refresh_sources", "targets": [ "usage" ] },
                                                {
                                                  "id": "save",
                                                  "kind": "settings_mutate",
                                                  "payloadTemplate": { "namespace": "opencode-go", "ops": [] }
                                                },
                                                { "id": "open", "kind": "open_url", "url": "https://example.com" },
                                                {
                                                  "id": "feedback",
                                                  "kind": "open_form",
                                                  "title": "反馈",
                                                  "fields": [ { "key": "message", "label": "内容", "type": "text", "maxLength": 500 } ],
                                                  "submitAction": "save"
                                                },
                                                { "id": "pickRange", "kind": "set_ui_state", "stateKey": "range", "stateValue": "7d" }
                                              ]
                                            }
                                            """;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dshm-sdui-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void FullDocument_DeserializesValidatesAndSourceGenSerializes()
    {
        var document = JsonSerializer.Deserialize(FullDocumentJson, PluginSduiJsonContext.Default.PluginSduiDocument);

        Assert.NotNull(document);
        var validation = PluginSduiValidator.Validate(document);
        Assert.True(validation.IsValid, string.Join("；", validation.Errors));

        Assert.Equal(1, document!.SchemaVersion);
        Assert.Equal(PackageName, document.PluginPackage);
        Assert.Equal(PackageVersion, document.PluginVersion);
        Assert.Equal(2, document.Sources.Count);
        Assert.Single(document.Tabs);
        Assert.Equal(9, document.Tabs[0].Blocks.Count);
        Assert.Equal("save", document.Actions.Single(a => a.Kind == SduiActionKinds.OpenForm).SubmitAction);
        Assert.Equal("openCodeGo/usage", document.Sources[0].Endpoint);

        var serialized = JsonSerializer.Serialize(document, PluginSduiJsonContext.Default.PluginSduiDocument);
        Assert.Contains("\"schemaVersion\":1", serialized, StringComparison.Ordinal);
        Assert.Contains("\"pluginPackage\":\"dsh-opencode-go\"", serialized, StringComparison.Ordinal);
        Assert.Contains("\"microCentsUsd\"", serialized, StringComparison.Ordinal);
        Assert.Contains("\"submitAction\":\"save\"", serialized, StringComparison.Ordinal);

        var roundTrip = JsonSerializer.Deserialize(serialized, PluginSduiJsonContext.Default.PluginSduiDocument);
        Assert.NotNull(roundTrip);
        Assert.True(PluginSduiValidator.Validate(roundTrip).IsValid);
        Assert.Equal(9, roundTrip!.Tabs[0].Blocks.Count);
    }

    [Theory]
    [InlineData("credentials/set")]
    [InlineData("settings/mutate")]
    [InlineData("session/prompt")]
    public void Validator_RejectsReservedRpcEndpoints(string endpoint)
    {
        var fromSource = PluginSduiValidator.Validate(CreateValidDocument(sourceEndpoint: endpoint));
        Assert.False(fromSource.IsValid);
        Assert.Contains(fromSource.Errors, error => error.Contains("endpoint", StringComparison.Ordinal));

        var fromAction = PluginSduiValidator.Validate(CreateValidDocument(actionEndpoint: endpoint));
        Assert.False(fromAction.IsValid);
        Assert.Contains(fromAction.Errors, error => error.Contains("endpoint", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sources.usage[0]")]
    [InlineData("sources.(evil)")]
    [InlineData("script:alert(1)")]
    [InlineData("secrets.token")]
    public void Validator_RejectsIllegalBindPaths(string bindPath)
    {
        var document = CreateValidDocument
            (payloadTemplate: ParseElement($$"""{"$bind":{{JsonSerializer.Serialize(bindPath)}}}"""));

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("$bind", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("random")]
    [InlineData("hex64")]
    [InlineData("")]
    public void Validator_RejectsIllegalGenerators(string generator)
    {
        var document = CreateValidDocument
            (
             payloadTemplate: ParseElement($$"""{"$gen":{{JsonSerializer.Serialize(generator)}}}""")
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("$gen", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("http://example.com/docs")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://example.com/docs")]
    public void Validator_RejectsNonHttpsUrls(string url)
    {
        var fromBlock = PluginSduiValidator.Validate(CreateValidDocument(externalUrl: url));
        Assert.False(fromBlock.IsValid);
        Assert.Contains(fromBlock.Errors, error => error.Contains("url", StringComparison.Ordinal));

        var fromAction = PluginSduiValidator.Validate(CreateValidDocument(openUrl: url));
        Assert.False(fromAction.IsValid);
        Assert.Contains(fromAction.Errors, error => error.Contains("url", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RejectsTooManyTabsAndBlocks()
    {
        var tooManyTabs = PluginSduiValidator.Validate(CreateValidDocument(tabCount: PluginSduiValidator.MaxTabs + 1));
        Assert.False(tooManyTabs.IsValid);
        Assert.Contains(tooManyTabs.Errors, error => error.Contains("tabs 数量", StringComparison.Ordinal));

        // 基础文档已有 9 个区块，再补 60 个即超过 64 上限。
        var tooManyBlocks = PluginSduiValidator.Validate(CreateValidDocument(extraBlocks: 60));
        Assert.False(tooManyBlocks.IsValid);
        Assert.Contains(tooManyBlocks.Errors, error => error.Contains("区块总数", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RejectsIllegalPackageName()
    {
        var result = PluginSduiValidator.Validate(CreateValidDocument("../evil"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("pluginPackage", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluator_ResolvesPathsFormatsValuesAndMaterializesGenerators()
    {
        using var sourcesDocument = JsonDocument.Parse
            (
             """
             {
               "usage": {
                 "limit": "150000000",
                 "percent": "42.5",
                 "count": 1234,
                 "plan": "Pro",
                 "items": [ { "title": "A" }, { "title": "B" } ]
               }
             }
             """
            );
        var context = new SduiEvalContext { Sources = sourcesDocument.RootElement };

        var limit = PluginSduiEvaluator.ResolvePath("sources.usage.limit", context);
        Assert.Equal("$1.50", PluginSduiEvaluator.FormatValue(limit, SduiValueFormats.MicroCentsUsd));

        var count = PluginSduiEvaluator.ResolvePath("sources.usage.count", context);
        Assert.Equal("1,234", PluginSduiEvaluator.FormatValue(count, SduiValueFormats.Number));

        Assert.Equal
            (
             "2",
             PluginSduiEvaluator.FormatValue(PluginSduiEvaluator.ResolvePath("sources.usage.items.length", context))
            );
        Assert.Equal
            (
             "B",
             PluginSduiEvaluator.FormatValue(PluginSduiEvaluator.ResolvePath("sources.usage.items.1.title", context))
            );
        Assert.Null(PluginSduiEvaluator.ResolvePath("sources.usage.items.9.title", context));

        using var timeDocument = JsonDocument.Parse("""{"at":"2024-01-01T00:00:00Z"}""");
        var timeContext = new SduiEvalContext { Sources = timeDocument.RootElement };
        var relative = PluginSduiEvaluator.FormatValue
            (
             PluginSduiEvaluator.ResolvePath("sources.at", timeContext),
             SduiValueFormats.RelativeTime,
             now: DateTimeOffset.Parse("2024-01-01T02:00:00Z", CultureInfo.InvariantCulture)
            );
        Assert.Equal("2 小时前", relative);

        using var templateDocument = JsonDocument.Parse
            (
             """
             {
               "nonce": { "$gen": "hex32" },
               "id": { "$gen": "uuid" },
               "value": { "$bind": "sources.usage.plan" }
             }
             """
            );
        var materialized = PluginSduiEvaluator.MaterializeTemplate
            (
             templateDocument.RootElement,
             context,
             () => new string('a', 32),
             () => "00000000-0000-0000-0000-000000000000"
            );

        Assert.NotNull(materialized);
        var nonce = materialized!.Value.GetProperty("nonce").GetString();
        Assert.NotNull(nonce);
        Assert.Equal(32, nonce!.Length);
        Assert.Equal("00000000-0000-0000-0000-000000000000", materialized.Value.GetProperty("id").GetString());
        Assert.Equal("Pro", materialized.Value.GetProperty("value").GetString());
    }

    [Fact]
    public void Evaluator_FormatsThirteenDigitMillisecondTimestampAsRelativeTime()
    {
        // JavaScript Date.now() 风格的 13 位毫秒时间戳（2025-11-28T05:26:40Z）。
        using var timeDocument = JsonDocument.Parse("""{"at":1764310000000}""");
        var target = timeDocument.RootElement.GetProperty("at");
        var now = DateTimeOffset.FromUnixTimeMilliseconds(1_764_310_000_000 + 2 * 60 * 60 * 1000);

        var exception = Record.Exception
            (() =>
                 PluginSduiEvaluator.FormatValue(target, SduiValueFormats.RelativeTime, now: now)
            );

        Assert.Null(exception);
        Assert.Equal
            (
             "2 小时前",
             PluginSduiEvaluator.FormatValue(target, SduiValueFormats.RelativeTime, now: now)
            );
    }

    [Fact]
    public void Evaluator_FallsBackToRawTextForOutOfRangeTimestampWithoutThrowing()
    {
        using var timeDocument = JsonDocument.Parse("""{"at":999999999999999999}""");
        var target = timeDocument.RootElement.GetProperty("at");

        var exception = Record.Exception
            (() =>
                 PluginSduiEvaluator.FormatValue(target, SduiValueFormats.RelativeTime)
            );

        Assert.Null(exception);
        Assert.Equal
            (
             "999999999999999999",
             PluginSduiEvaluator.FormatValue(target, SduiValueFormats.RelativeTime)
            );
    }

    [Fact]
    public async Task Store_FallsBackToManifestAndThenHitsVersionedCache()
    {
        var manifest = JsonSerializer.Serialize
            (CreateValidDocument(), PluginSduiJsonContext.Default.PluginSduiDocument);
        var store = CreateStore(manifest);

        var first = await store.LoadAsync(PackageName, PackageVersion);

        Assert.True(first.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, first.Source);
        Assert.Equal(PackageVersion, first.Document!.PluginVersion);
        Assert.NotNull(first.Document);

        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        Assert.True(File.Exists(cachePath));

        var second = await store.LoadAsync(PackageName, PackageVersion);
        Assert.True(second.Found);
        Assert.Equal(PluginSduiStore.CacheSource, second.Source);
    }

    [Fact]
    public void HasCachedDocuments_ReturnsFalse_WhenDirectoryMissingOrHasNoJson()
    {
        var store = CreateStore();

        // 目录尚未创建。
        Assert.False(store.HasCachedDocuments());

        Directory.CreateDirectory(store.CacheDirectory);
        Assert.False(store.HasCachedDocuments());

        // 非 json 文件不算缓存文档。
        File.WriteAllText(Path.Combine(store.CacheDirectory, "notes.txt"), "not a cached document");
        Assert.False(store.HasCachedDocuments());
    }

    [Fact]
    public async Task HasCachedDocuments_ReturnsTrue_AfterVersionedDocumentIsPersisted()
    {
        var store = CreateStore();
        Assert.False(store.HasCachedDocuments());

        var saved = await store.SaveGeneratedAsync(CreateValidDocument(), PackageName, PackageVersion);

        Assert.True(saved.Found);
        Assert.True(store.HasCachedDocuments());
    }

    [Fact]
    public async Task Store_VersionUpgradeDoesNotReuseOldCache()
    {
        var store = CreateStore();
        var saved = await store.SaveGeneratedAsync(CreateValidDocument(pluginVersion: "1.0.0"), PackageName, "1.0.0");
        Assert.True(saved.Found);

        var upgradedManifest = JsonSerializer.Serialize
            (
             CreateValidDocument(pluginVersion: "2.0.0"),
             PluginSduiJsonContext.Default.PluginSduiDocument
            );
        var upgradedStore = new PluginSduiStore(_tempDir, new StubPluginOperations { ManifestJson = upgradedManifest });

        var loaded = await upgradedStore.LoadAsync(PackageName, "2.0.0");

        Assert.True(loaded.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, loaded.Source);
        Assert.Equal("2.0.0", loaded.Document!.PluginVersion);
        Assert.NotEqual("1.0.0", loaded.Document.PluginVersion);
    }

    [Fact]
    public async Task Store_DeletesCorruptedCacheAndFallsBackToManifest()
    {
        var store = CreateStore();
        var cachePath = store.TryGetCacheFilePath(PackageName, "1.0.0");
        Assert.NotNull(cachePath);
        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
        await File.WriteAllTextAsync(cachePath, "{ this is not valid json", CancellationToken.None);

        var manifest = JsonSerializer.Serialize
            (
             CreateValidDocument(pluginVersion: "2.0.0"),
             PluginSduiJsonContext.Default.PluginSduiDocument
            );
        var reloadedStore = new PluginSduiStore(_tempDir, new StubPluginOperations { ManifestJson = manifest });

        var result = await reloadedStore.LoadAsync(PackageName, "1.0.0");

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, result.Source);
        Assert.False(File.Exists(cachePath));
    }

    [Fact]
    public async Task Store_LegacyCacheWithoutMetadata_LoadsWithoutRewrite()
    {
        var store = CreateStore();
        var saved = await store.SaveGeneratedAsync(CreateValidDocument(), PackageName, PackageVersion);
        Assert.True(saved.Found);

        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        var before = await File.ReadAllTextAsync(cachePath);
        Assert.DoesNotContain("\"source\"", before, StringComparison.Ordinal);
        Assert.DoesNotContain("\"deriverVersion\"", before, StringComparison.Ordinal);
        Assert.DoesNotContain("\"contractHash\"", before, StringComparison.Ordinal);

        // 无元数据旧缓存：即使调用方持有当前指纹也不删除、不重写，按 legacy 接受。
        var loaded = await store.LoadAsync
                         (
                          PackageName,
                          PackageVersion,
                          new string('a', 64)
                         );

        Assert.True(loaded.Found);
        Assert.Equal(PluginSduiStore.CacheSource, loaded.Source);
        Assert.Null(loaded.Document!.Source);
        Assert.Null(loaded.Document.DeriverVersion);
        Assert.Null(loaded.Document.ContractHash);
        Assert.Equal(before, await File.ReadAllTextAsync(cachePath));
    }

    [Fact]
    public async Task Store_ManifestCachePersistsManifestSource_NotDerivedSource()
    {
        // 清单即使自带来路不明的 source，也必须被物理来源 manifest 覆盖。
        var manifestDocument = CreateValidDocument();
        manifestDocument.Source = PluginSduiStore.DtsSource;
        manifestDocument.DeriverVersion = 999;
        manifestDocument.ContractHash = new string('f', 64);
        var manifest = JsonSerializer.Serialize(manifestDocument, PluginSduiJsonContext.Default.PluginSduiDocument);
        var store = CreateStore(manifest);

        var first = await store.LoadAsync(PackageName, PackageVersion);
        Assert.True(first.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, first.Source);
        Assert.Equal(PluginSduiStore.ManifestSource, first.Document!.Source);

        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        var json = await File.ReadAllTextAsync(cachePath);
        Assert.Contains("\"source\":\"manifest\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"deriverVersion\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"contractHash\"", json, StringComparison.Ordinal);

        var cached = await store.LoadAsync(PackageName, PackageVersion);
        Assert.True(cached.Found);
        Assert.Equal(PluginSduiStore.CacheSource, cached.Source);
        Assert.Equal(PluginSduiStore.ManifestSource, cached.Document!.Source);
    }

    [Theory]
    [InlineData(PluginSduiStore.CacheSource, PluginSduiStore.DtsSource, PluginSduiStore.DtsSource)]
    [InlineData(PluginSduiStore.CacheSource, PluginSduiStore.DescribeSource, PluginSduiStore.DescribeSource)]
    [InlineData(PluginSduiStore.CacheSource, PluginSduiStore.ManifestSource, PluginSduiStore.ManifestSource)]
    [InlineData(PluginSduiStore.CacheSource, null, PluginSduiStore.CacheSource)]
    [InlineData(PluginSduiStore.CacheSource, "forged-source", PluginSduiStore.CacheSource)]
    [InlineData(PluginSduiStore.DtsSource, null, PluginSduiStore.DtsSource)]
    public void ResolveDisplaySource_UsesPersistedSourceOnlyForCacheHits
    (
        string? resultSource,
        string? documentSource,
        string expected
    )
    {
        Assert.Equal(expected, PluginSduiStore.ResolveDisplaySource(resultSource, documentSource));
    }

    [Fact]
    public async Task Store_DeriverVersionMismatch_InvalidatesMetadataCacheAndFallsBackToManifest()
    {
        var manifest = JsonSerializer.Serialize
            (CreateValidDocument(), PluginSduiJsonContext.Default.PluginSduiDocument);
        var store = CreateStore(manifest);

        var saved = await store.SaveGeneratedAsync
                        (
                         CreateValidDocument(),
                         PackageName,
                         PackageVersion,
                         PluginSduiStore.DescribeSource,
                         0,
                         new string('a', 64)
                        );
        Assert.True(saved.Found);

        var loaded = await store.LoadAsync(PackageName, PackageVersion);

        Assert.True(loaded.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, loaded.Source);
        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        Assert.Contains("\"source\":\"manifest\"", await File.ReadAllTextAsync(cachePath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Store_ContractHashMismatch_InvalidatesOnlyWhenCacheAndCurrentFingerprintBothExist()
    {
        var currentHash = new string('a', 64);
        var store = CreateStore();
        var saved = await store.SaveGeneratedAsync
                        (
                         CreateValidDocument(),
                         PackageName,
                         PackageVersion,
                         PluginSduiStore.DtsSource,
                         PluginSduiDeriver.DeriverVersion,
                         currentHash
                        );
        Assert.True(saved.Found);

        // 调用方持有当前契约指纹且不一致：旧派生缓存失效。
        var stale = await store.LoadAsync
                        (
                         PackageName,
                         PackageVersion,
                         new string('b', 64)
                        );
        Assert.False(stale.Found);
        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        Assert.False(File.Exists(cachePath));

        // 同一指纹重新命中，来源元数据仍可辨认。
        saved = await store.SaveGeneratedAsync
                    (
                     CreateValidDocument(),
                     PackageName,
                     PackageVersion,
                     PluginSduiStore.DtsSource,
                     PluginSduiDeriver.DeriverVersion,
                     currentHash
                    );
        Assert.True(saved.Found);
        var hit = await store.LoadAsync(PackageName, PackageVersion, currentHash);
        Assert.True(hit.Found);
        Assert.Equal(PluginSduiStore.CacheSource, hit.Source);
        Assert.Equal(PluginSduiStore.DtsSource, hit.Document!.Source);
        Assert.Equal(currentHash, hit.Document.ContractHash);
    }

    [Fact]
    public async Task SaveGenerated_RejectsMismatchedPackageAndDoesNotWriteCache()
    {
        var store = CreateStore();

        var result = await store.SaveGeneratedAsync(CreateValidDocument(), "another-package", PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.InvalidDocumentDiagnostic, result.DiagnosticKey);
        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.False(File.Exists(cachePath));
    }

    private PluginSduiStore CreateStore(string? manifestJson = null)
    {
        return new PluginSduiStore(_tempDir, new StubPluginOperations { ManifestJson = manifestJson });
    }

    private static PluginSduiDocument CreateValidDocument
    (
        string packageName = PackageName,
        string pluginVersion = PackageVersion,
        int tabCount = 1,
        int extraBlocks = 0,
        string sourceEndpoint = "openCodeGo/usage",
        string actionEndpoint = "openCodeGo/run",
        string externalUrl = "https://example.com/docs",
        string openUrl = "https://example.com",
        JsonElement? payloadTemplate = null,
        JsonElement? sourceArgsTemplate = null
    )
    {
        var tabs = new List<SduiTabSpec>();
        for (var tabIndex = 0; tabIndex < tabCount; tabIndex++)
        {
            var blocks = new List<SduiBlockSpec>();
            if (tabIndex == 0)
            {
                blocks.AddRange(CreateAllBlockTypes(externalUrl));
                for (var extra = 0; extra < extraBlocks; extra++)
                    blocks.Add
                        (
                         new SduiBlockSpec
                         {
                             Type = SduiBlockTypes.StatusBanner,
                             TitleBind = "sources.usage.status"
                         }
                        );
            }

            tabs.Add
                (
                 new SduiTabSpec
                 {
                     Id = $"tab-{tabIndex}",
                     Label = $"标签 {tabIndex}",
                     Blocks = blocks
                 }
                );
        }

        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = packageName,
            PluginVersion = pluginVersion,
            Title = "OpenCode Go 用量",
            Subtitle = "套餐与配额",
            SettingsNamespace = "opencode-go",
            Sources =
            [
                new SduiDataSource
                {
                    Id = "usage",
                    Kind = SduiDataSourceKinds.Rpc,
                    Endpoint = sourceEndpoint,
                    ArgsTemplate = sourceArgsTemplate ?? ParseElement("""{"input":{}}"""),
                    RefreshIntervalSec = 30
                },
                new SduiDataSource
                {
                    Id = "prefs",
                    Kind = SduiDataSourceKinds.Settings,
                    Namespace = "opencode-go"
                }
            ],
            InitialUiState = ParseElement("""{"range":"7d"}"""),
            Tabs = tabs,
            Actions =
            [
                new SduiActionSpec
                {
                    Id = "refresh",
                    Kind = SduiActionKinds.RefreshSources,
                    Targets = ["usage"],
                    PayloadTemplate = payloadTemplate
                },
                new SduiActionSpec
                {
                    Id = "save",
                    Kind = SduiActionKinds.SettingsMutate,
                    PayloadTemplate = ParseElement("""{"namespace":"opencode-go","ops":[]}""")
                },
                new SduiActionSpec
                {
                    Id = "open",
                    Kind = SduiActionKinds.OpenUrl,
                    Url = openUrl
                },
                new SduiActionSpec
                {
                    Id = "badEndpoint",
                    Kind = SduiActionKinds.Rpc,
                    Endpoint = actionEndpoint,
                    PayloadTemplate = ParseElement("""{"input":{}}""")
                },
                new SduiActionSpec
                {
                    Id = "feedback",
                    Kind = SduiActionKinds.OpenForm,
                    Title = "反馈",
                    Fields =
                    [
                        new SduiFormField
                        {
                            Key = "message",
                            Label = "内容",
                            Type = SduiFormFieldTypes.Text,
                            MaxLength = 500
                        }
                    ],
                    SubmitAction = "save"
                },
                new SduiActionSpec
                {
                    Id = "pickRange",
                    Kind = SduiActionKinds.SetUiState,
                    StateKey = "range",
                    StateValue = ParseElement("\"7d\"")
                }
            ]
        };
    }

    private static IReadOnlyList<SduiBlockSpec> CreateAllBlockTypes(string externalUrl)
    {
        return
        [
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.StatusBanner,
                Tone = "info",
                TitleBind = "sources.usage.status"
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.MetricGrid,
                Items =
                [
                    new SduiMetricOrKvItem
                    {
                        Label = "剩余额度",
                        ValueBind = "sources.usage.limit",
                        Unit = "USD",
                        Format = SduiValueFormats.MicroCentsUsd,
                        Monospace = true
                    }
                ]
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.QuotaBar,
                Label = "本月用量",
                PercentBind = "sources.usage.percent",
                ResetAtBind = "sources.usage.resetAt"
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.KeyValueList,
                Items =
                [
                    new SduiMetricOrKvItem
                    {
                        Label = "套餐",
                        ValueBind = "sources.usage.plan"
                    }
                ]
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.SegmentedSwitch,
                StateKey = "range",
                Options =
                [
                    new SduiOptionItem { Value = "7d", Label = "7 天" },
                    new SduiOptionItem { Value = "30d", Label = "30 天" }
                ],
                OnChangeActionId = "refresh"
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.ListSection,
                ItemsBind = "sources.usage.items",
                ItemTitleBind = "item.title",
                ItemSubtitleBind = "item.subtitle",
                EmptyText = "暂无记录"
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.ActionBar,
                Actions =
                [
                    new SduiButtonItem { Label = "刷新", Style = "primary", ActionId = "refresh" }
                ]
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.ExternalLink,
                Title = "官方文档",
                Url = externalUrl
            },
            new SduiBlockSpec
            {
                Type = SduiBlockTypes.SettingsBridge,
                Title = "配置",
                Namespace = "opencode-go"
            }
        ];
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>仅实现本组测试需要的插件操作桥接：可按需返回内置清单。</summary>
    private sealed class StubPluginOperations : IPluginOperations
    {
        public string? ManifestJson { get; init; }

        public Task<Outcome<string>> ReadLocalSduiManifestAsync(string packageName, CancellationToken ct = default)
        {
            return Task.FromResult
                (
                 ManifestJson is null
                     ? Outcome<string>.Fail(DshFailureCode.Unsupported, "plugins.local_sdui_unavailable")
                     : Outcome<string>.Ok(ManifestJson)
                );
        }

        public Task<Outcome<IReadOnlyList<PluginInstalledPackageView>>> ListInstalledPackagesAsync
            (CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<IReadOnlyList<PluginInstalledPackageView>>.Ok([]));
        }

        public Task<Outcome<Unit>> InstallPackageAsync(string packageSpec, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Fail(DshFailureCode.Unsupported, "plugins.install_unavailable"));
        }

        public Task<Outcome<Unit>> UninstallPackageAsync(string packageName, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Fail(DshFailureCode.Unsupported, "plugins.uninstall_unavailable"));
        }

        public Task<Outcome<Unit>> SetPluginEnabledAsync
            (string entryId, string moduleName, bool enabled, CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Fail(DshFailureCode.Unsupported, "plugins.toggle_unavailable"));
        }

        public Task<Outcome<Unit>> RestartDshHostAsync(CancellationToken ct = default)
        {
            return Task.FromResult(Outcome<Unit>.Fail(DshFailureCode.Unsupported, "plugins.restart_unavailable"));
        }
    }
}
