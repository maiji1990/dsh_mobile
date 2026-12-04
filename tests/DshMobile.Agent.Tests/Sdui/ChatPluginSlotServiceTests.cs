#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using Microsoft.Extensions.Time.Testing;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     ADR-0046 托管层协调器：描述符聚合、状态胶囊冷却/并发/超时/脱敏，以及工具富卡片的确定性匹配。
///     本组测试只覆盖托管逻辑，不代表真机验收。
/// </summary>
public sealed class ChatPluginSlotServiceTests : IDisposable
{
    private const string PackageName = "dsh-chat-slots-a";

    /// <summary>唯一支持宿主内置 SDUI 回退的包名（OpenCode Go）。</summary>
    private const string BuiltinPackageName = "dsh-opencode-go";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dshm-chat-slots-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public async Task DisabledSwitch_DoesNotReadManifestsAndPublishesDisabledSnapshot()
    {
        var operations = new StubPluginOperations();
        operations.Manifests[PackageName] = Serialize
            (
             CreateDocument
                 (
                  PackageName,
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      StatusPills = [Pill("套餐", "sources.usage.plan")]
                  }
                 )
            );
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => false
            );

        var stateChangedCount = 0;
        service.StateChanged += () => stateChangedCount++;

        await service.RefreshDescriptorsAsync([Entry(PackageName, "1.0.0")], TestContext.Current.CancellationToken);

        Assert.False(service.Snapshot.Enabled);
        Assert.Empty(service.Snapshot.Pills);
        Assert.Empty(service.Snapshot.ComposerActions);
        Assert.Equal(0, operations.ManifestReadCount);
        Assert.Equal(0, stateChangedCount);
    }

    [Fact]
    public async Task RefreshDescriptors_LoadsOnlyEnabledNonTrimmedPluginsAndFiltersChatSlots()
    {
        var operations = new StubPluginOperations();
        var chatSlots = new SduiChatSlotsSpec
        {
            StatusPills = [Pill("套餐", "sources.usage.plan")]
        };
        operations.Manifests["dsh-chat-good"] = Serialize(CreateDocument("dsh-chat-good", "1.0.0", chatSlots));
        operations.Manifests["dsh-chat-disabled"] = Serialize(CreateDocument("dsh-chat-disabled", "1.0.0", chatSlots));
        operations.Manifests["dsh-chat-trimmed"] = Serialize(CreateDocument("dsh-chat-trimmed", "1.0.0", chatSlots));
        operations.Manifests["dsh-chat-no-slots"] = Serialize(CreateDocument("dsh-chat-no-slots", "1.0.0", null));

        var gateway = new FakePluginExtensionGateway();
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             gateway,
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-good", "1.0.0"),
                 Entry("dsh-chat-disabled", "1.0.0", false),
                 Entry("dsh-chat-trimmed", "1.0.0", trimmed: true),
                 Entry("dsh-chat-no-slots", "1.0.0")
             ]
            );

        Assert.True(service.Snapshot.Enabled);
        Assert.Single(service.Snapshot.Pills);
        Assert.Equal("dsh-chat-good", service.Snapshot.Pills[0].PackageName);
        Assert.Equal(0, service.Snapshot.OverflowPillCount);
        Assert.Equal(2, operations.ManifestReadCount);
        Assert.Equal(0, gateway.DescribeCallCount);
    }

    [Fact]
    public async Task RefreshDescriptors_SortsByPackageNameAndCapsGlobalComposerActionsAndPills()
    {
        var operations = new StubPluginOperations();
        foreach (var packageName in new[] { "dsh-chat-zeta", "dsh-chat-alpha", "dsh-chat-middle", "dsh-chat-omega" })
            operations.Manifests[packageName] = Serialize
                (
                 CreateDocument
                     (
                      packageName,
                      "1.0.0",
                      new SduiChatSlotsSpec
                      {
                          StatusPills =
                          [
                              new SduiChatStatusPillSpec
                              {
                                  Label = packageName,
                                  ValueBind = "sources.usage.plan"
                              }
                          ],
                          ComposerActions =
                          [
                              new SduiChatComposerActionSpec
                              {
                                  Id = "open",
                                  Label = "打开",
                                  Kind = SduiChatComposerActionKinds.OpenPanel,
                                  TabId = "chat"
                              },
                              new SduiChatComposerActionSpec
                              {
                                  Id = "status",
                                  Label = "状态",
                                  Kind = SduiChatComposerActionKinds.SlashCommand,
                                  Command = "/status"
                              }
                          ]
                      }
                     )
                );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-zeta", "1.0.0"),
                 Entry("dsh-chat-alpha", "1.0.0"),
                 Entry("dsh-chat-middle", "1.0.0"),
                 Entry("dsh-chat-omega", "1.0.0")
             ]
            );

        Assert.Equal(3, service.Snapshot.Pills.Count);
        Assert.Equal(1, service.Snapshot.OverflowPillCount);
        Assert.Equal
            (
             ["dsh-chat-alpha", "dsh-chat-middle", "dsh-chat-omega"],
             service.Snapshot.Pills.Select(pill => pill.PackageName).ToArray()
            );

        Assert.Equal(ChatPluginSlotService.MaxComposerActions, service.Snapshot.ComposerActions.Count);
        Assert.Equal
            (
             ["dsh-chat-alpha", "dsh-chat-alpha", "dsh-chat-middle", "dsh-chat-middle"],
             service.Snapshot.ComposerActions.Select(action => action.PackageName).ToArray()
            );
    }

    [Fact]
    public async Task RefreshStatusPills_RespectsPerPillCooldownAndForce()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Json("""{"plan":"Pro"}""")))
        };
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           timeProvider,
                           new SduiChatSlotsSpec
                           {
                               StatusPills =
                               [
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "套餐",
                                       ValueBind = "sources.usage.plan",
                                       RefreshIntervalSec = 60
                                   }
                               ]
                           }
                          );

        await service.RefreshStatusPillsAsync(false);
        Assert.Equal(1, gateway.InvocationCount);
        Assert.Equal("Pro", service.Snapshot.Pills[0].ValueText);
        Assert.False(service.Snapshot.Pills[0].IsStale);

        await service.RefreshStatusPillsAsync(false);
        Assert.Equal(1, gateway.InvocationCount);

        timeProvider.Advance(TimeSpan.FromSeconds(59));
        await service.RefreshStatusPillsAsync(false);
        Assert.Equal(1, gateway.InvocationCount);

        timeProvider.Advance(TimeSpan.FromSeconds(1));
        await service.RefreshStatusPillsAsync(false);
        Assert.Equal(2, gateway.InvocationCount);

        await service.RefreshStatusPillsAsync(true);
        Assert.Equal(3, gateway.InvocationCount);
    }

    [Fact]
    public async Task RefreshStatusPills_EvaluatesVisibleWhenAndToneBind()
    {
        var payload = """{"plan":"Pro","tone":"warn","visible":"yes"}""";
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Json(payload)))
        };
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           timeProvider,
                           new SduiChatSlotsSpec
                           {
                               StatusPills =
                               [
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "套餐",
                                       ValueBind = "sources.usage.plan",
                                       ToneBind = "sources.usage.tone",
                                       RefreshIntervalSec = 60,
                                       VisibleWhen = new SduiCondition
                                           { Bind = "sources.usage.visible", NotEmpty = true }
                                   }
                               ]
                           }
                          );

        await service.RefreshStatusPillsAsync(false);

        var pill = Assert.Single(service.Snapshot.Pills);
        Assert.Equal("Pro", pill.ValueText);
        Assert.Equal(SduiChatPillTones.Warn, pill.Tone);
        Assert.False(pill.IsStale);

        gateway.Handler = (_, _, _) => Task.FromResult
            (Outcome<JsonElement>.Ok(Json("""{"plan":"Pro","tone":"warn","visible":""}""")));
        timeProvider.Advance(TimeSpan.FromSeconds(60));
        await service.RefreshStatusPillsAsync(false);

        Assert.Empty(service.Snapshot.Pills);
        Assert.Equal(0, service.Snapshot.OverflowPillCount);
    }

    [Fact]
    public async Task RefreshStatusPills_FailureKeepsPreviousValueAndMarksStale()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Json("""{"plan":"Pro"}""")))
        };
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           timeProvider,
                           new SduiChatSlotsSpec
                           {
                               StatusPills =
                               [
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "套餐",
                                       ValueBind = "sources.usage.plan",
                                       RefreshIntervalSec = 60
                                   }
                               ]
                           }
                          );

        await service.RefreshStatusPillsAsync(false);
        Assert.Equal("Pro", service.Snapshot.Pills[0].ValueText);

        gateway.Handler = (_, _, _) => throw new InvalidOperationException("boom");
        timeProvider.Advance(TimeSpan.FromSeconds(60));

        var exception = await Record.ExceptionAsync(() => service.RefreshStatusPillsAsync(false));
        Assert.Null(exception);
        Assert.Equal("Pro", service.Snapshot.Pills[0].ValueText);
        Assert.True(service.Snapshot.Pills[0].IsStale);
    }

    [Fact]
    public async Task RefreshStatusPills_FailureWithoutHistoryKeepsEmptyValueAndDoesNotThrow()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult
                (Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "chat-demo/unavailable"))
        };
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           null,
                           new SduiChatSlotsSpec
                           {
                               StatusPills = [Pill("套餐", "sources.usage.plan")]
                           }
                          );

        var exception = await Record.ExceptionAsync(() => service.RefreshStatusPillsAsync(false));

        Assert.Null(exception);
        var pill = Assert.Single(service.Snapshot.Pills);
        Assert.Equal(string.Empty, pill.ValueText);
        Assert.True(pill.IsStale);
    }

    [Fact]
    public async Task RefreshStatusPills_ConcurrencyNeverExceedsTwo()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(60, ct);
                return Outcome<JsonElement>.Ok(Json("""{"a":"A","b":"B","c":"C"}"""));
            }
        };
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           null,
                           new SduiChatSlotsSpec
                           {
                               StatusPills =
                               [
                                   Pill("A", "sources.usage.a"),
                                   Pill("B", "sources.usage.b"),
                                   Pill("C", "sources.usage.c")
                               ]
                           }
                          );

        await service.RefreshStatusPillsAsync(true);

        Assert.Equal(3, gateway.InvocationCount);
        Assert.InRange(gateway.MaxConcurrentInvocations, 1, 2);
        Assert.All(service.Snapshot.Pills, pill => Assert.False(pill.IsStale));
    }

    [Fact]
    public async Task RefreshStatusPills_TimeoutMarksStaleWithoutThrowing()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = async (_, _, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return Outcome<JsonElement>.Ok(Json("{}"));
            }
        };
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           null,
                           new SduiChatSlotsSpec
                           {
                               StatusPills = [Pill("套餐", "sources.usage.plan")]
                           }
                          );
        service.RpcTimeout = TimeSpan.FromMilliseconds(80);

        var exception = await Record.ExceptionAsync(() => service.RefreshStatusPillsAsync(true));

        Assert.Null(exception);
        var pill = Assert.Single(service.Snapshot.Pills);
        Assert.True(pill.IsStale);
        Assert.Equal(string.Empty, pill.ValueText);
    }

    [Fact]
    public async Task TryRenderToolCard_ExactMatchWinsAndLongestPrefixWins()
    {
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway(),
                           null,
                           new SduiChatSlotsSpec
                           {
                               ToolRenderers =
                               [
                                   ToolRenderer("mcp_*", "MCP", [Kv("路径", "result.path")]),
                                   ToolRenderer("mcp_tool", "Exact", [Kv("路径", "result.path")]),
                                   ToolRenderer("mcp_tool_*", "Longer", [Kv("路径", "result.path")])
                               ]
                           }
                          );

        var exact = service.TryRenderToolCard("mcp_tool", """{"path":"/tmp/a"}""");
        Assert.NotNull(exact);
        Assert.Equal("Exact", exact!.Title);

        var longerPrefix = service.TryRenderToolCard("mcp_tool_extra", """{"path":"/tmp/b"}""");
        Assert.NotNull(longerPrefix);
        Assert.Equal("Longer", longerPrefix!.Title);

        var shortPrefix = service.TryRenderToolCard("mcp_other", """{"path":"/tmp/c"}""");
        Assert.NotNull(shortPrefix);
        Assert.Equal("MCP", shortPrefix!.Title);

        Assert.Null(service.TryRenderToolCard("unknown_tool", """{"path":"/tmp/d"}"""));
    }

    [Fact]
    public async Task TryRenderToolCard_ReturnsNullForNonObjectOrNoValidFields()
    {
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway(),
                           null,
                           new SduiChatSlotsSpec
                           {
                               ToolRenderers = [ToolRenderer("read_file", "读取文件", [Kv("路径", "result.path")])]
                           }
                          );

        Assert.Null(service.TryRenderToolCard("read_file", "[1,2,3]"));
        Assert.Null(service.TryRenderToolCard("read_file", "not-json"));
        Assert.Null(service.TryRenderToolCard("read_file", """{"other":"value"}"""));
        Assert.Null(service.TryRenderToolCard("read_file", null));
    }

    [Fact]
    public async Task TryRenderToolCard_ComputesPercentStatusAndRedactsSecretsWithoutLoggingRawOutput()
    {
        var logs = new List<string>();
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway(),
                           null,
                           new SduiChatSlotsSpec
                           {
                               ToolRenderers =
                               [
                                   new SduiChatToolRendererSpec
                                   {
                                       ToolNamePattern = "read_file",
                                       Title = "读取文件",
                                       Items =
                                       [
                                           Kv("路径", "result.path"),
                                           Kv("令牌", "result.token")
                                       ],
                                       PercentBind = "result.percent",
                                       StatusBind = "result.status"
                                   }
                               ]
                           },
                           message => logs.Add(message)
                          );

        const string rawOutput = """{"path":"/tmp/a","token":"sk-abcdef123456","percent":150,"status":"ok"}""";
        var card = service.TryRenderToolCard("read_file", rawOutput);

        Assert.NotNull(card);
        Assert.Equal("读取文件", card!.Title);
        Assert.Equal(100, card.Percent);
        Assert.Equal("ok", card.StatusText);
        var tokenRow = Assert.Single(card.Rows, row => row.Label == "令牌");
        Assert.DoesNotContain("sk-abcdef", tokenRow.Value, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", tokenRow.Value, StringComparison.Ordinal);

        Assert.DoesNotContain(logs, message => message.Contains("sk-abcdef", StringComparison.Ordinal));
        Assert.DoesNotContain(logs, message => message.Contains(rawOutput, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TryRenderToolCard_OversizedOutputReturnsNull()
    {
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway(),
                           null,
                           new SduiChatSlotsSpec
                           {
                               ToolRenderers = [ToolRenderer("read_file", "读取文件", [Kv("路径", "result.path")])]
                           }
                          );

        var oversized = new string('x', ChatPluginSlotService.MaxToolOutputCharacters + 1);

        Assert.Null(service.TryRenderToolCard("read_file", oversized));
    }

    [Fact]
    public async Task TryRenderToolCard_DisabledSwitchReturnsNull()
    {
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, new StubPluginOperations()),
             new FakePluginExtensionGateway(),
             () => false
            );

        Assert.Null(service.TryRenderToolCard("read_file", """{"path":"/tmp/a"}"""));
    }

    [Fact]
    public async Task TryResolvePluginForTool_ExactMatchBeatsPrefixAndLongestPrefixWins()
    {
        var operations = new StubPluginOperations();
        operations.Manifests["dsh-chat-prefix"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-prefix",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers = [ToolRenderer("mcp_*", "前缀工具", [Kv("路径", "result.path")])]
                  },
                  "前缀插件"
                 )
            );
        operations.Manifests["dsh-chat-exact"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-exact",
                  "2.0.0",
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers = [ToolRenderer("mcp_tool", "精确工具", [Kv("路径", "result.path")])]
                  },
                  "精确插件"
                 )
            );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-prefix", "1.0.0"),
                 Entry("dsh-chat-exact", "2.0.0")
             ]
            );

        // 精确匹配优先于通配前缀匹配。
        var exact = service.TryResolvePluginForTool("mcp_tool");
        Assert.NotNull(exact);
        Assert.Equal("dsh-chat-exact", exact!.PackageName);
        Assert.Equal("2.0.0", exact.PluginVersion);
        Assert.Equal("精确插件", exact.Label);
        Assert.Null(exact.TabId);

        // 仅有通配前缀命中时回退到前缀渲染器所属插件。
        var prefix = service.TryResolvePluginForTool("mcp_other");
        Assert.NotNull(prefix);
        Assert.Equal("dsh-chat-prefix", prefix!.PackageName);
        Assert.Equal("前缀插件", prefix.Label);
    }

    [Fact]
    public async Task TryResolvePluginForTool_LongestPrefixWins()
    {
        var operations = new StubPluginOperations();
        operations.Manifests["dsh-chat-short"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-short",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers = [ToolRenderer("mcp_*", "短前缀工具", [Kv("路径", "result.path")])]
                  },
                  "短前缀插件"
                 )
            );
        operations.Manifests["dsh-chat-long"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-long",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers = [ToolRenderer("mcp_tool_*", "长前缀工具", [Kv("路径", "result.path")])]
                  },
                  "长前缀插件"
                 )
            );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-short", "1.0.0"),
                 Entry("dsh-chat-long", "1.0.0")
             ]
            );

        var longest = service.TryResolvePluginForTool("mcp_tool_extra");
        Assert.NotNull(longest);
        Assert.Equal("dsh-chat-long", longest!.PackageName);
        Assert.Equal("长前缀插件", longest.Label);

        var shorter = service.TryResolvePluginForTool("mcp_other");
        Assert.NotNull(shorter);
        Assert.Equal("dsh-chat-short", shorter!.PackageName);
    }

    [Fact]
    public async Task TryResolvePluginForTool_ReturnsNullWhenSwitchOffOrPluginDisabled()
    {
        var operations = new StubPluginOperations();
        operations.Manifests[PackageName] = Serialize
            (
             CreateDocument
                 (
                  PackageName,
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers = [ToolRenderer("read_file", "读取文件", [Kv("路径", "result.path")])]
                  }
                 )
            );

        // 开关关闭：快照可能仍是开启态，但开关读取为关闭时必须返回 null。
        var featureEnabled = true;
        var switchedOff = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => featureEnabled
            );
        await switchedOff.RefreshDescriptorsAsync([Entry(PackageName, "1.0.0")]);
        Assert.NotNull(switchedOff.TryResolvePluginForTool("read_file"));

        featureEnabled = false;
        Assert.True(switchedOff.Snapshot.Enabled);
        Assert.Null(switchedOff.TryResolvePluginForTool("read_file"));

        // 插件被禁用：刷新时被过滤，解析结果为空。
        var pluginDisabled = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );
        await pluginDisabled.RefreshDescriptorsAsync([Entry(PackageName, "1.0.0", false)]);

        Assert.Null(pluginDisabled.TryResolvePluginForTool("read_file"));
    }

    [Fact]
    public async Task TryResolvePluginForTool_ReturnsNullForUnknownOrBlankToolName()
    {
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway(),
                           null,
                           new SduiChatSlotsSpec
                           {
                               ToolRenderers = [ToolRenderer("read_file", "读取文件", [Kv("路径", "result.path")])]
                           }
                          );

        Assert.Null(service.TryResolvePluginForTool("unknown_tool"));
        Assert.Null(service.TryResolvePluginForTool(string.Empty));
        Assert.Null(service.TryResolvePluginForTool("   "));
        Assert.Null(service.TryResolvePluginForTool(null));
    }

    [Fact]
    public async Task RefreshDescriptors_PanelEntriesCoverAllOverflowedPillsSortedAndDeduplicated()
    {
        var operations = new StubPluginOperations();
        string[] packages =
        [
            "dsh-chat-delta", "dsh-chat-alpha", "dsh-chat-charlie", "dsh-chat-bravo", "dsh-chat-echo"
        ];
        foreach (var packageName in packages)
            operations.Manifests[packageName] = Serialize
                (
                 CreateDocument
                     (
                      packageName,
                      "1.0.0",
                      new SduiChatSlotsSpec
                      {
                          StatusPills = [Pill(packageName, "sources.usage.plan")]
                      }
                     )
                );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync(packages.Select(packageName => Entry(packageName, "1.0.0")).ToArray());

        // 展示端只保留前 3 个胶囊，其余计入 “+N”，但面板入口必须覆盖全部可见胶囊。
        Assert.Equal(ChatPluginSlotService.MaxDisplayedStatusPills, service.Snapshot.Pills.Count);
        Assert.Equal(2, service.Snapshot.OverflowPillCount);

        var entries = service.Snapshot.PanelEntries;
        Assert.NotNull(entries);
        Assert.Equal
            (
             ["dsh-chat-alpha", "dsh-chat-bravo", "dsh-chat-charlie", "dsh-chat-delta", "dsh-chat-echo"],
             entries!.Select(entry => entry.PackageName).ToArray()
            );

        // 第 4 个插件（按包名排序后的 delta）已被胶囊截断，但仍必须出现在面板入口中。
        Assert.Contains(entries, entry => entry.PackageName == "dsh-chat-delta");
        Assert.Equal
            (
             entries.Count,
             entries.Select(entry => (entry.PackageName, entry.PluginVersion)).Distinct().Count()
            );
        Assert.Equal("dsh-chat-alpha", entries[0].Label);
    }

    [Fact]
    public async Task RefreshStatusPills_HiddenPillIsExcludedButPluginWithActionStaysInPanelEntries()
    {
        var operations = new StubPluginOperations();

        // 被 visibleWhen=false 隐藏的胶囊，但同一插件还有快捷托盘动作：面板入口保留该插件。
        operations.Manifests["dsh-chat-hidden-action"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-hidden-action",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      StatusPills =
                      [
                          new SduiChatStatusPillSpec
                          {
                              Label = "隐藏胶囊",
                              ValueBind = "sources.usage.plan",
                              VisibleWhen = new SduiCondition { Bind = "sources.usage.visible", NotEmpty = true }
                          }
                      ],
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "open",
                              Label = "打开面板",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              TabId = "chat"
                          }
                      ]
                  }
                 )
            );

        // 只有一个隐藏胶囊、没有其它可见槽位：面板入口不得保留该插件。
        operations.Manifests["dsh-chat-hidden-only"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-hidden-only",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      StatusPills =
                      [
                          new SduiChatStatusPillSpec
                          {
                              Label = "仅隐藏胶囊",
                              ValueBind = "sources.usage.plan",
                              VisibleWhen = new SduiCondition { Bind = "sources.usage.visible", NotEmpty = true }
                          }
                      ]
                  }
                 )
            );

        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Json("""{"plan":"Pro","visible":""}""")))
        };
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             gateway,
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-hidden-action", "1.0.0"),
                 Entry("dsh-chat-hidden-only", "1.0.0")
             ],
             TestContext.Current.CancellationToken
            );
        await service.RefreshStatusPillsAsync(false, TestContext.Current.CancellationToken);

        Assert.Empty(service.Snapshot.Pills);
        Assert.Equal(0, service.Snapshot.OverflowPillCount);

        var entries = service.Snapshot.PanelEntries;
        Assert.NotNull(entries);
        var entry = Assert.Single(entries!);
        Assert.Equal("dsh-chat-hidden-action", entry.PackageName);
        Assert.Equal("打开面板", entry.Label);
        Assert.Equal("chat", entry.TabId);
        Assert.DoesNotContain(entries!, item => item.PackageName == "dsh-chat-hidden-only");
    }

    [Fact]
    public void DisabledSnapshot_ExposesEmptyPanelEntries()
    {
        var entries = ChatPluginSlotsSnapshot.Disabled.PanelEntries;

        Assert.NotNull(entries);
        Assert.Empty(entries!);
    }

    /// <summary>
    ///     无包内清单、无缓存时，宿主内置目录应让 <c>dsh-opencode-go</c> 仍然产出 2 个状态胶囊与 2 个快捷动作，
    ///     且内置文档只在内存中使用、不写入 <c>sdui-cache/</c>。
    /// </summary>
    [Fact]
    public async Task RefreshDescriptors_FallsBackToBuiltinCatalog_WhenManifestAndCacheMissing()
    {
        var operations = new StubPluginOperations();
        var store = new PluginSduiStore(_tempDir, operations);
        var service = new ChatPluginSlotService(store, new FakePluginExtensionGateway(), () => true);

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);

        Assert.True(service.Snapshot.Enabled);
        Assert.Equal(2, service.Snapshot.Pills.Count);
        Assert.Equal(2, service.Snapshot.ComposerActions.Count);
        Assert.Contains(service.Snapshot.Pills, pill => pill.Label == "滚动额度");
        Assert.Contains(service.Snapshot.Pills, pill => pill.Label == "本周额度");
        Assert.All
            (service.Snapshot.ComposerActions,
             action => Assert.Equal(SduiChatComposerActionKinds.OpenPanel, action.Kind));

        // 内置文档绝不落盘：缓存目录必须保持为空。
        Assert.False(store.HasCachedDocuments());
    }

    /// <summary>内置回退的胶囊刷新真实 <c>opencodeGoUsage/read</c> 载荷后，展示格式化百分比且不再陈旧。</summary>
    [Fact]
    public async Task RefreshStatusPills_BuiltinFallbackFormatsRealUsagePercent()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (endpoint, _, _) => Task.FromResult
                (
                 string.Equals(endpoint, "opencodeGoUsage/read", StringComparison.Ordinal)
                     ? Outcome<JsonElement>.Ok
                         (Json
                              ("""
                               {
                                 "rolling": {"percent": 42.5, "status": "ok", "resetsAt": "2026-12-03T00:00:00Z"},
                                 "weekly": {"percent": 12, "status": "warning", "resetsAt": "2026-12-08T00:00:00Z"},
                                 "monthly": {"percent": 3, "status": "ok", "resetsAt": null},
                                 "source": "gateway"
                               }
                               """))
                     : Outcome<JsonElement>.Fail(DshFailureCode.Unsupported, "unexpected-endpoint")
                )
        };
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 2, 0, 0, 0, TimeSpan.Zero));
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, new StubPluginOperations()),
             gateway,
             () => true,
             timeProvider
            );

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);
        await service.RefreshStatusPillsAsync(force: true, ct: TestContext.Current.CancellationToken);

        var rolling = Assert.Single(service.Snapshot.Pills, pill => pill.Label == "滚动额度");
        Assert.Equal("42.50 %", rolling.ValueText);
        Assert.False(rolling.IsStale);

        var weekly = Assert.Single(service.Snapshot.Pills, pill => pill.Label == "本周额度");
        Assert.Equal("12 %", weekly.ValueText);
        Assert.False(weekly.IsStale);
    }

    /// <summary>胶囊刷新失败时不抛异常，两个内置胶囊都只标记陈旧并保留空值。</summary>
    [Fact]
    public async Task RefreshStatusPills_BuiltinFallbackFailureMarksStaleWithoutThrowing()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult
                (Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "opencode-go/usage-unavailable"))
        };
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, new StubPluginOperations()),
             gateway,
             () => true
            );

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);
        await service.RefreshStatusPillsAsync(force: true, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, service.Snapshot.Pills.Count);
        Assert.All(service.Snapshot.Pills, pill => Assert.True(pill.IsStale));
        Assert.All(service.Snapshot.Pills, pill => Assert.Equal(string.Empty, pill.ValueText));
    }

    /// <summary>缓存文档存在但没有声明 <c>chatSlots</c> 时，仍应回退内置 <c>chatSlots</c>。</summary>
    [Fact]
    public async Task RefreshDescriptors_FallsBackToBuiltin_WhenCachedDocumentHasNoChatSlots()
    {
        WriteCacheDocument
            (BuiltinPackageName, "0.5.3", CreateDocument(BuiltinPackageName, "0.5.3", null));

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, new StubPluginOperations()),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);

        Assert.Equal(2, service.Snapshot.Pills.Count);
        Assert.Equal(2, service.Snapshot.ComposerActions.Count);
    }

    /// <summary>包内清单自带合法 <c>chatSlots</c> 时优先使用作者声明，不被内置文档覆盖。</summary>
    [Fact]
    public async Task RefreshDescriptors_PrefersManifestChatSlots_OverBuiltinFallback()
    {
        var operations = new StubPluginOperations();
        operations.Manifests[BuiltinPackageName] = Serialize
            (
             CreateDocument
                 (
                  BuiltinPackageName,
                  "0.5.3",
                  new SduiChatSlotsSpec
                  {
                      StatusPills = [Pill("包内胶囊", "sources.usage.plan")]
                  }
                 )
            );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);

        var pill = Assert.Single(service.Snapshot.Pills);
        Assert.Equal("包内胶囊", pill.Label);
        Assert.Empty(service.Snapshot.ComposerActions);
    }

    /// <summary>包内清单非法时保持 fail-closed，绝不用内置文档掩盖作者错误。</summary>
    [Fact]
    public async Task RefreshDescriptors_InvalidManifestKeepsFailClosed_WithoutBuiltinFallback()
    {
        var operations = new StubPluginOperations();
        operations.Manifests[BuiltinPackageName] = Serialize
            (
             CreateDocument
                 (
                  BuiltinPackageName,
                  "0.5.3",
                  new SduiChatSlotsSpec
                  {
                      // 非法 tone 会让整份文档 fail-closed。
                      StatusPills =
                      [
                          new SduiChatStatusPillSpec
                          {
                              Label = "坏胶囊",
                              ValueBind = "sources.usage.plan",
                              Tone = "purple"
                          }
                      ]
                  }
                 )
            );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync([Entry(BuiltinPackageName, "0.5.3")]);

        Assert.Empty(service.Snapshot.Pills);
        Assert.Empty(service.Snapshot.ComposerActions);
    }

    /// <summary>
    ///     单个插件的多个胶囊应合并成一个 <see cref="ChatPluginGroupSummary" />：
    ///     摘要按 “标签 值 · 标签 值” 连接，色调取最严重语义色，陈旧态按“全部胶囊陈旧”归并。
    /// </summary>
    [Fact]
    public async Task RefreshDescriptors_BuildsPluginGroupAndMergesSummaryToneAndStale()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult
                (Outcome<JsonElement>.Ok(Json("""{"rolling":"42%","weekly":"12%","monthly":"3%"}""")))
        };
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           gateway,
                           null,
                           new SduiChatSlotsSpec
                           {
                               StatusPills =
                               [
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "滚动额度",
                                       ValueBind = "sources.usage.rolling",
                                       Tone = SduiChatPillTones.Info,
                                       TabId = "chat"
                                   },
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "本周额度",
                                       ValueBind = "sources.usage.weekly",
                                       Tone = SduiChatPillTones.Success
                                   },
                                   new SduiChatStatusPillSpec
                                   {
                                       Label = "本月额度",
                                       ValueBind = "sources.usage.monthly",
                                       Tone = SduiChatPillTones.Warn
                                   }
                               ]
                           },
                           title: "分组插件"
                          );

        // 冷启动：尚未取到任何值，摘要回退标题，胶囊全部陈旧，色调仍按声明归并。
        var coldGroup = Assert.Single(service.Snapshot.PluginGroups!);
        Assert.Equal("分组插件", coldGroup.Title);
        Assert.Equal(3, coldGroup.Pills.Count);
        Assert.Equal("分组插件", coldGroup.SummaryText);
        Assert.Equal(SduiChatPillTones.Warn, coldGroup.Tone);
        Assert.True(coldGroup.IsStale);
        Assert.Equal("chat", coldGroup.DefaultTabId);
        Assert.Empty(coldGroup.Actions);

        await service.RefreshStatusPillsAsync(force: true, ct: TestContext.Current.CancellationToken);

        var group = Assert.Single(service.Snapshot.PluginGroups!);
        Assert.Equal("滚动额度 42% · 本周额度 12% · 本月额度 3%", group.SummaryText);
        Assert.Equal(SduiChatPillTones.Warn, group.Tone);
        Assert.False(group.IsStale);
        Assert.Equal
            (
             ["滚动额度", "本周额度", "本月额度"],
             group.Pills.Select(pill => pill.Label).ToArray()
            );
        Assert.Equal("chat", group.DefaultTabId);
    }

    /// <summary>
    ///     多插件分组按包名稳定升序，且每个分组保留完整胶囊/动作——即使全局只展示前 3 个胶囊、前 4 个动作。
    /// </summary>
    [Fact]
    public async Task RefreshDescriptors_GroupsKeepAllPillsAndActionsBeyondGlobalCaps()
    {
        var operations = new StubPluginOperations();
        string[] packages =
            ["dsh-chat-alpha", "dsh-chat-bravo", "dsh-chat-charlie", "dsh-chat-delta", "dsh-chat-echo"];
        foreach (var packageName in packages)
            operations.Manifests[packageName] = Serialize
                (
                 CreateDocument
                     (
                      packageName,
                      "1.0.0",
                      new SduiChatSlotsSpec
                      {
                          StatusPills = [Pill(packageName, "sources.usage.plan")],
                          ComposerActions =
                          [
                              new SduiChatComposerActionSpec
                              {
                                  Id = "open",
                                  Label = "打开",
                                  Kind = SduiChatComposerActionKinds.OpenPanel,
                                  TabId = "chat"
                              },
                              new SduiChatComposerActionSpec
                              {
                                  Id = "status",
                                  Label = "状态",
                                  Kind = SduiChatComposerActionKinds.SlashCommand,
                                  Command = "/status"
                              }
                          ]
                      }
                     )
                );

        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             new FakePluginExtensionGateway(),
             () => true
            );

        await service.RefreshDescriptorsAsync
            (packages.Select(packageName => Entry(packageName, "1.0.0")).ToArray(), TestContext.Current.CancellationToken);

        // 既有全局截断行为保持不变。
        Assert.Equal(ChatPluginSlotService.MaxDisplayedStatusPills, service.Snapshot.Pills.Count);
        Assert.Equal(2, service.Snapshot.OverflowPillCount);
        Assert.Equal(ChatPluginSlotService.MaxComposerActions, service.Snapshot.ComposerActions.Count);

        var groups = service.Snapshot.PluginGroups!;
        Assert.Equal(packages, groups.Select(group => group.PackageName).ToArray());
        Assert.All
            (groups,
             group =>
             {
                 // 每个插件只声明 1 个胶囊，但第 4+ 个插件同样完整保留；动作受单插件上限 2 约束。
                 Assert.Single(group.Pills);
                 Assert.Equal(2, group.Actions.Count);
                 Assert.True(group.Actions.Count <= PluginSduiValidator.MaxChatComposerActionsPerPlugin);
             }
            );

        // 全局已被截断的 delta / echo 仍必须出现在分组内。
        var deltaGroup = Assert.Single(groups, group => group.PackageName == "dsh-chat-delta");
        Assert.Equal("dsh-chat-delta", Assert.Single(deltaGroup.Pills).Label);
        Assert.Equal("chat", deltaGroup.DefaultTabId);
        Assert.Contains(groups, group => group.PackageName == "dsh-chat-echo");
    }

    /// <summary>
    ///     <c>visibleWhen=false</c> 隐藏的胶囊应从分组移除；若该插件仍声明快捷动作则分组保留，否则整个分组消失。
    /// </summary>
    [Fact]
    public async Task RefreshStatusPills_HiddenPillsLeaveGroupButActionsKeepPlugin()
    {
        var operations = new StubPluginOperations();
        operations.Manifests["dsh-chat-hidden-action"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-hidden-action",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      StatusPills =
                      [
                          new SduiChatStatusPillSpec
                          {
                              Label = "隐藏胶囊",
                              ValueBind = "sources.usage.plan",
                              VisibleWhen = new SduiCondition { Bind = "sources.usage.visible", NotEmpty = true }
                          }
                      ],
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "open",
                              Label = "打开面板",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              TabId = "chat"
                          }
                      ]
                  },
                  "隐藏胶囊插件"
                 )
            );
        operations.Manifests["dsh-chat-hidden-only"] = Serialize
            (
             CreateDocument
                 (
                  "dsh-chat-hidden-only",
                  "1.0.0",
                  new SduiChatSlotsSpec
                  {
                      StatusPills =
                      [
                          new SduiChatStatusPillSpec
                          {
                              Label = "仅隐藏胶囊",
                              ValueBind = "sources.usage.plan",
                              VisibleWhen = new SduiCondition { Bind = "sources.usage.visible", NotEmpty = true }
                          }
                      ]
                  },
                  "仅隐藏胶囊"
                 )
            );

        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Json("""{"plan":"Pro","visible":""}""")))
        };
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             gateway,
             () => true
            );

        await service.RefreshDescriptorsAsync
            (
             [
                 Entry("dsh-chat-hidden-action", "1.0.0"),
                 Entry("dsh-chat-hidden-only", "1.0.0")
             ],
             TestContext.Current.CancellationToken
            );
        await service.RefreshStatusPillsAsync(false, TestContext.Current.CancellationToken);

        var group = Assert.Single(service.Snapshot.PluginGroups!);
        Assert.Equal("dsh-chat-hidden-action", group.PackageName);
        Assert.Empty(group.Pills);
        Assert.Single(group.Actions);
        Assert.Equal("隐藏胶囊插件", group.SummaryText);
        Assert.Equal(SduiChatPillTones.Neutral, group.Tone);
        Assert.False(group.IsStale);
        Assert.Equal("chat", group.DefaultTabId);
        Assert.DoesNotContain(service.Snapshot.PluginGroups!, item => item.PackageName == "dsh-chat-hidden-only");
    }

    /// <summary>底栏摘要在禁用或没有任何插件分组时返回 <see langword="null" />。</summary>
    [Fact]
    public void BuildFooterSummary_ReturnsNullForDisabledOrEmptyGroups()
    {
        var group = Group("dsh-chat-alpha", "Alpha");

        Assert.Null(ChatPluginSlotService.BuildFooterSummary(ChatPluginSlotsSnapshot.Disabled));

        var disabledWithGroups = new ChatPluginSlotsSnapshot(false, [], 0, [], 1, [], [group]);
        Assert.Null(ChatPluginSlotService.BuildFooterSummary(disabledWithGroups));

        var enabledWithoutGroups = new ChatPluginSlotsSnapshot(true, [], 0, [], 1);
        Assert.Null(ChatPluginSlotService.BuildFooterSummary(enabledWithoutGroups));

        var enabledWithEmptyGroups = new ChatPluginSlotsSnapshot(true, [], 0, [], 1, [], []);
        Assert.Null(ChatPluginSlotService.BuildFooterSummary(enabledWithEmptyGroups));
    }

    /// <summary>单插件时 <c>OtherPluginCount</c> 为 0，多插件时为 <c>N - 1</c>，主插件字段原样复制。</summary>
    [Fact]
    public void BuildFooterSummary_CopiesPrimaryAndCountsOtherPlugins()
    {
        var alphaPill = PillItem("dsh-chat-alpha", "额度", "42%", SduiChatPillTones.Warn, tabId: "chat");
        var alpha = Group
            (
             "dsh-chat-alpha",
             "Alpha",
             [alphaPill],
             tone: SduiChatPillTones.Warn,
             isStale: true,
             pluginVersion: "2.0.0"
            );

        var singleFooter = ChatPluginSlotService.BuildFooterSummary(GroupSnapshot([alpha]));
        Assert.NotNull(singleFooter);
        Assert.Equal("dsh-chat-alpha", singleFooter!.PrimaryPackageName);
        Assert.Equal("2.0.0", singleFooter.PrimaryPluginVersion);
        Assert.Equal("Alpha", singleFooter.PrimaryTitle);
        Assert.Equal("chat", singleFooter.PrimaryDefaultTabId);
        Assert.Equal("Alpha", singleFooter.SummaryText);
        Assert.Equal(SduiChatPillTones.Warn, singleFooter.Tone);
        Assert.True(singleFooter.IsStale);
        Assert.Equal(1, singleFooter.TotalPluginCount);
        Assert.Equal(0, singleFooter.OtherPluginCount);

        var bravo = Group("dsh-chat-bravo", "Bravo");
        var charlie = Group("dsh-chat-charlie", "Charlie");
        var multiFooter = ChatPluginSlotService.BuildFooterSummary(GroupSnapshot([alpha, bravo, charlie]));
        Assert.NotNull(multiFooter);
        Assert.Equal(3, multiFooter!.TotalPluginCount);
        Assert.Equal(2, multiFooter.OtherPluginCount);
    }

    /// <summary>主插件选择优先级：告警态 &gt; 首选包名 &gt; 首个含可见胶囊 &gt; 首个插件。</summary>
    [Fact]
    public void BuildFooterSummary_SelectsPrimaryByAlertPreferredPillsThenFirst()
    {
        var alpha = Group
            ("dsh-chat-alpha", "Alpha", [PillItem("dsh-chat-alpha", "额度", "42%")]);
        var bravo = Group
            (
             "dsh-chat-bravo",
             "Bravo",
             [PillItem("dsh-chat-bravo", "额度", "12%", SduiChatPillTones.Warn)],
             tone: SduiChatPillTones.Warn
            );
        var charlie = Group
            (
             "dsh-chat-charlie",
             "Charlie",
             actions: [ActionItem("dsh-chat-charlie")],
             tone: SduiChatPillTones.Danger
            );
        var delta = Group
            (
             "dsh-chat-delta",
             "Delta",
             actions: [ActionItem("dsh-chat-delta")]
            );

        // danger 优先于 warn，也优先于用户首选包名。
        Assert.Equal
            (
             "dsh-chat-charlie",
             ChatPluginSlotService.BuildFooterSummary
                 (GroupSnapshot([alpha, bravo, charlie, delta]), "dsh-chat-delta")!.PrimaryPackageName
            );

        // 没有 danger 时 warn 胜出，即使首选包名指向无告警插件。
        Assert.Equal
            (
             "dsh-chat-bravo",
             ChatPluginSlotService.BuildFooterSummary
                 (GroupSnapshot([alpha, bravo, delta]), "dsh-chat-delta")!.PrimaryPackageName
            );

        // 无告警时优先命中首选包名；未传首选则回退到首个含可见胶囊的插件。
        var neutralBravo = bravo with { Tone = SduiChatPillTones.Neutral };
        var preferredDeltaSnapshot = GroupSnapshot([alpha, neutralBravo, delta]);
        Assert.Equal
            (
             "dsh-chat-delta",
             ChatPluginSlotService.BuildFooterSummary(preferredDeltaSnapshot, "dsh-chat-delta")!.PrimaryPackageName
            );
        Assert.Equal
            (
             "dsh-chat-alpha",
             ChatPluginSlotService.BuildFooterSummary(preferredDeltaSnapshot)!.PrimaryPackageName
            );

        // 所有插件都没有胶囊且没有告警态时，回退到第一个插件（列表顺序）。
        var alphaWithoutPills = alpha with { Pills = [] };
        var bravoWithoutPills = neutralBravo with { Pills = [] };
        Assert.Equal
            (
             "dsh-chat-alpha",
             ChatPluginSlotService.BuildFooterSummary
                 (GroupSnapshot([alphaWithoutPills, bravoWithoutPills, delta]))!.PrimaryPackageName
            );

        // 同严重度：无首选按包名字典序；有首选且命中告警插件则选首选。
        var alphaDanger = alpha with { Tone = SduiChatPillTones.Danger };
        var tieSnapshot = GroupSnapshot([alphaDanger, charlie]);
        Assert.Equal
            (
             "dsh-chat-alpha",
             ChatPluginSlotService.BuildFooterSummary(tieSnapshot)!.PrimaryPackageName
            );
        Assert.Equal
            (
             "dsh-chat-charlie",
             ChatPluginSlotService.BuildFooterSummary(tieSnapshot, "dsh-chat-charlie")!.PrimaryPackageName
            );
    }

    /// <summary>
    ///     连续发布内容完全相同的快照时，即便每次重新投影的 <c>Pills</c> / <c>Actions</c> 列表引用不同，
    ///     也不得触发多余的 <see cref="ChatPluginSlotService.StateChanged" />。
    /// </summary>
    [Fact]
    public async Task RepublishCurrentState_DoesNotRaiseStateChangedForEquivalentPluginGroups()
    {
        var service = await CreateServiceWithDescriptorsAsync
                          (
                           new FakePluginExtensionGateway
                           {
                               Handler = (_, _, _) => Task.FromResult
                                   (Outcome<JsonElement>.Ok(Json("""{"plan":"Pro"}""")))
                           },
                           null,
                           new SduiChatSlotsSpec
                           {
                               StatusPills = [Pill("套餐", "sources.usage.plan")]
                           }
                          );
        await service.RefreshStatusPillsAsync(force: true, ct: TestContext.Current.CancellationToken);

        var stateChangedCount = 0;
        service.StateChanged += () => stateChangedCount++;

        var groupsBefore = service.Snapshot.PluginGroups;
        Assert.NotNull(groupsBefore);
        var groupBefore = Assert.Single(groupsBefore!);
        var valuesBefore = groupBefore.Pills.Select(pill => pill.ValueText).ToArray();

        service.RepublishCurrentStateIfChanged();
        service.RepublishCurrentStateIfChanged();

        Assert.Equal(0, stateChangedCount);
        Assert.NotSame(groupsBefore, service.Snapshot.PluginGroups);

        var groupAfter = Assert.Single(service.Snapshot.PluginGroups!);
        Assert.Equal(groupBefore.PackageName, groupAfter.PackageName);
        Assert.Equal(groupBefore.SummaryText, groupAfter.SummaryText);
        Assert.Equal(valuesBefore, groupAfter.Pills.Select(pill => pill.ValueText).ToArray());
    }

    /// <summary>
    ///     带首选包名刷新时，在全局 3 个胶囊预算内优先纳入该插件的到期胶囊，
    ///     避免排序靠后的常用插件长期得不到刷新。
    /// </summary>
    [Fact]
    public async Task RefreshStatusPills_PreferredPackageIsRefreshedWithinGlobalBudget()
    {
        string[] packages =
            ["dsh-chat-alpha", "dsh-chat-bravo", "dsh-chat-charlie", "dsh-chat-delta", "dsh-chat-zeta"];
        var operations = new StubPluginOperations();
        foreach (var packageName in packages)
        {
            var suffix = packageName["dsh-chat-".Length..];
            operations.Manifests[packageName] = Serialize
                (
                 CreateDocument
                     (
                      packageName,
                      "1.0.0",
                      new SduiChatSlotsSpec
                      {
                          StatusPills = [Pill(packageName, "sources.usage.plan")]
                      },
                      packageName,
                      $"chatDemo/usage-{suffix}"
                     )
                );
        }

        var invokedEndpoints = new List<string>();
        var invocationGate = new object();
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (endpoint, _, _) =>
            {
                lock (invocationGate) invokedEndpoints.Add(endpoint);
                return Task.FromResult(Outcome<JsonElement>.Ok(Json("""{"plan":"Pro"}""")));
            }
        };
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero));
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             gateway,
             () => true,
             timeProvider
            );

        await service.RefreshDescriptorsAsync
            (packages.Select(packageName => Entry(packageName, "1.0.0")).ToArray(), TestContext.Current.CancellationToken);
        await service.RefreshStatusPillsAsync(true, "dsh-chat-zeta", TestContext.Current.CancellationToken);

        // 仍严格受全局 3 个预算约束：zeta 挤入，charlie / delta 被挤出。
        Assert.Equal(ChatPluginSlotService.MaxDisplayedStatusPills, invokedEndpoints.Count);
        Assert.Contains("chatDemo/usage-zeta", invokedEndpoints);
        Assert.Contains("chatDemo/usage-alpha", invokedEndpoints);
        Assert.Contains("chatDemo/usage-bravo", invokedEndpoints);
        Assert.DoesNotContain("chatDemo/usage-charlie", invokedEndpoints);
        Assert.DoesNotContain("chatDemo/usage-delta", invokedEndpoints);

        var groups = service.Snapshot.PluginGroups!;
        var zetaGroup = Assert.Single(groups, group => group.PackageName == "dsh-chat-zeta");
        Assert.Equal("Pro", Assert.Single(zetaGroup.Pills).ValueText);
        Assert.False(zetaGroup.IsStale);

        var charlieGroup = Assert.Single(groups, group => group.PackageName == "dsh-chat-charlie");
        Assert.Equal(string.Empty, Assert.Single(charlieGroup.Pills).ValueText);
        Assert.True(charlieGroup.IsStale);
    }

    /// <summary>直接写入版本化缓存文件，用于构造“缓存命中但文档缺少 chatSlots”的场景。</summary>
    private void WriteCacheDocument(string packageName, string version, PluginSduiDocument document)
    {
        var directory = Path.Combine(_tempDir, PluginSduiStore.CacheDirectoryName);
        Directory.CreateDirectory(directory);
        File.WriteAllText
            (Path.Combine(directory, $"{packageName}@{version}.json"), Serialize(document));
    }

    private async Task<ChatPluginSlotService> CreateServiceWithDescriptorsAsync
    (
        FakePluginExtensionGateway gateway,
        TimeProvider? timeProvider,
        SduiChatSlotsSpec chatSlots,
        Action<string>? log = null,
        string title = "对话插件槽"
    )
    {
        var operations = new StubPluginOperations();
        operations.Manifests[PackageName] = Serialize(CreateDocument(PackageName, "1.0.0", chatSlots, title));
        var service = new ChatPluginSlotService
            (
             new PluginSduiStore(_tempDir, operations),
             gateway,
             () => true,
             timeProvider,
             log
            );
        await service.RefreshDescriptorsAsync([Entry(PackageName, "1.0.0")], TestContext.Current.CancellationToken);
        Assert.True(service.Snapshot.Enabled);
        return service;
    }

    private static PluginSduiDocument CreateDocument
    (
        string packageName,
        string version,
        SduiChatSlotsSpec? chatSlots,
        string title = "对话插件槽",
        string endpoint = "chatDemo/usage"
    )
    {
        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = packageName,
            PluginVersion = version,
            Title = title,
            Sources =
            [
                new SduiDataSource
                {
                    Id = "usage",
                    Kind = SduiDataSourceKinds.Rpc,
                    Endpoint = endpoint,
                    ArgsTemplate = Json("""{"input":{}}"""),
                    AutoLoad = true
                },
                new SduiDataSource
                {
                    Id = "prefs",
                    Kind = SduiDataSourceKinds.Settings,
                    Namespace = "chat-demo"
                }
            ],
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "chat",
                    Label = "对话",
                    Blocks =
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.KeyValueList,
                            Items = [new SduiMetricOrKvItem { Label = "套餐", ValueBind = "sources.usage.plan" }]
                        }
                    ]
                }
            ],
            ChatSlots = chatSlots
        };
    }

    /// <summary>构造一个插件分组快照，供底栏摘要纯函数测试直接使用。</summary>
    private static ChatPluginGroupSummary Group
    (
        string packageName,
        string title,
        IReadOnlyList<ChatPluginPillItem>? pills = null,
        IReadOnlyList<ChatPluginComposerActionItem>? actions = null,
        string tone = SduiChatPillTones.Neutral,
        bool isStale = false,
        string? pluginVersion = "1.0.0",
        string? defaultTabId = "chat",
        string? summaryText = null
    )
    {
        return new ChatPluginGroupSummary
            (
             packageName,
             pluginVersion,
             title,
             defaultTabId,
             pills ?? [],
             actions ?? [],
             summaryText ?? title,
             tone,
             isStale
            );
    }

    /// <summary>构造一个胶囊快照，供分组/底栏纯函数测试直接使用。</summary>
    private static ChatPluginPillItem PillItem
    (
        string packageName,
        string label,
        string valueText,
        string tone = SduiChatPillTones.Info,
        bool isStale = false,
        string? tabId = null,
        string? pluginVersion = "1.0.0"
    )
    {
        return new ChatPluginPillItem(packageName, pluginVersion, tabId, label, valueText, tone, isStale);
    }

    /// <summary>构造一个快捷托盘动作快照，供分组/底栏纯函数测试直接使用。</summary>
    private static ChatPluginComposerActionItem ActionItem
    (
        string packageName,
        string actionId = "open",
        string label = "打开",
        string kind = SduiChatComposerActionKinds.OpenPanel,
        string? command = null,
        string? tabId = "chat"
    )
    {
        return new ChatPluginComposerActionItem
            (
             packageName,
             "1.0.0",
             actionId,
             label,
             kind,
             command,
             tabId
            );
    }

    /// <summary>构造一个启用且携带指定插件分组的快照。</summary>
    private static ChatPluginSlotsSnapshot GroupSnapshot(IReadOnlyList<ChatPluginGroupSummary> groups)
    {
        return new ChatPluginSlotsSnapshot(true, [], 0, [], 1, [], groups);
    }

    private static SduiChatStatusPillSpec Pill(string label, string valueBind)
    {
        return new SduiChatStatusPillSpec
        {
            Label = label,
            ValueBind = valueBind
        };
    }

    private static SduiChatToolRendererSpec ToolRenderer
    (
        string pattern,
        string title,
        IReadOnlyList<SduiMetricOrKvItem> items
    )
    {
        return new SduiChatToolRendererSpec
        {
            ToolNamePattern = pattern,
            Title = title,
            Items = items
        };
    }

    private static SduiMetricOrKvItem Kv(string label, string valueBind)
    {
        return new SduiMetricOrKvItem
        {
            Label = label,
            ValueBind = valueBind
        };
    }

    private static PluginEntryView Entry
    (
        string packageName,
        string version,
        bool enabled = true,
        bool trimmed = false
    )
    {
        return new PluginEntryView
            (
             packageName,
             packageName,
             packageName,
             packageName,
             version,
             enabled,
             "active",
             null,
             false,
             true,
             false,
             true,
             true,
             IsTrimmedByNativeMode: trimmed
            );
    }

    private static string Serialize(PluginSduiDocument document)
    {
        return JsonSerializer.Serialize(document, PluginSduiJsonContext.Default.PluginSduiDocument);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>只实现本地 SDUI 清单读取，其余操作按 fail-closed 默认值处理。</summary>
    private sealed class StubPluginOperations : IPluginOperations
    {
        public Dictionary<string, string> Manifests { get; } = new(StringComparer.Ordinal);

        public int ManifestReadCount { get; private set; }

        public Task<Outcome<string>> ReadLocalSduiManifestAsync(string packageName, CancellationToken ct = default)
        {
            ManifestReadCount++;
            return Task.FromResult
                (
                 Manifests.TryGetValue(packageName, out var json)
                     ? Outcome<string>.Ok(json)
                     : Outcome<string>.Fail(DshFailureCode.Unsupported, "plugins.local_sdui_unavailable")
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

    private sealed class FakePluginExtensionGateway : IPluginExtensionGateway
    {
        private int _concurrentInvocations;
        private int _maxConcurrentInvocations;

        public Func<string, JsonElement, CancellationToken, Task<Outcome<JsonElement>>>? Handler { get; set; }

        public int InvocationCount { get; private set; }

        public int DescribeCallCount { get; private set; }

        public int MaxConcurrentInvocations => Volatile.Read(ref _maxConcurrentInvocations);

        public async Task<Outcome<JsonElement>> InvokePluginRpcAsync
        (
            string endpoint,
            JsonElement args,
            CancellationToken ct = default
        )
        {
            InvocationCount++;
            var concurrent = Interlocked.Increment(ref _concurrentInvocations);
            UpdateMaxConcurrent(concurrent);
            try
            {
                return Handler is null
                           ? Outcome<JsonElement>.Fail(DshFailureCode.Unsupported, "chat-demo/unavailable")
                           : await Handler(endpoint, args, ct).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref _concurrentInvocations);
            }
        }

        public Task<Outcome<SduiDescribeResult>> DescribePluginContractAsync
        (
            string packageName,
            CancellationToken ct = default
        )
        {
            DescribeCallCount++;
            return Task.FromResult(Outcome<SduiDescribeResult>.Fail(DshFailureCode.Unsupported));
        }

        private void UpdateMaxConcurrent(int concurrent)
        {
            int current;
            do
            {
                current = Volatile.Read(ref _maxConcurrentInvocations);
                if (concurrent <= current) return;
            }
            while (Interlocked.CompareExchange(ref _maxConcurrentInvocations, concurrent, current) != current);
        }
    }
}
