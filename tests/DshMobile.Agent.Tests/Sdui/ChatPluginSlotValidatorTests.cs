#region

using DshMobile.Agent.Sdui;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>ADR-0046 C1–C8：对话插件槽 SDUI 扩展的 fail-closed 校验规则。</summary>
public sealed class ChatPluginSlotValidatorTests
{
    private const string PackageName = "dsh-chat-slots-demo";

    [Fact]
    public void LegacyDocumentWithoutChatSlots_StillPasses()
    {
        var result = PluginSduiValidator.Validate(BuildDocument(null));

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    [Fact]
    public void ValidChatSlots_PassesAndRoundTripsThroughSourceGenContext()
    {
        var document = BuildDocument(BuildValidChatSlots());

        var validation = PluginSduiValidator.Validate(document);
        Assert.True(validation.IsValid, string.Join("；", validation.Errors));

        var json = JsonSerializer.Serialize(document, PluginSduiJsonContext.Default.PluginSduiDocument);
        Assert.Contains("\"chatSlots\"", json, StringComparison.Ordinal);
        Assert.Contains("\"statusPills\"", json, StringComparison.Ordinal);
        Assert.Contains("\"composerActions\"", json, StringComparison.Ordinal);
        Assert.Contains("\"toolRenderers\"", json, StringComparison.Ordinal);

        var roundTrip = JsonSerializer.Deserialize(json, PluginSduiJsonContext.Default.PluginSduiDocument);
        Assert.NotNull(roundTrip);
        Assert.NotNull(roundTrip!.ChatSlots);
        Assert.Single(roundTrip.ChatSlots!.StatusPills);
        Assert.Equal(2, roundTrip.ChatSlots.ComposerActions.Count);
        Assert.Single(roundTrip.ChatSlots.ToolRenderers);
        Assert.True(PluginSduiValidator.Validate(roundTrip).IsValid);
    }

    [Fact]
    public void StatusPillReferencingSettingsSource_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills = [new SduiChatStatusPillSpec { Label = "配置", ValueBind = "sources.prefs.plan" }]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("kind=rpc", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillReferencingManualSource_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills = [new SduiChatStatusPillSpec { Label = "手动", ValueBind = "sources.manual.plan" }]
             },
             true
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("autoLoad=true", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillValueBindOutsideSourcesRoot_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills = [new SduiChatStatusPillSpec { Label = "结果", ValueBind = "result.plan" }]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("valueBind 必须为 sources", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillToneBindToDifferentSource_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills =
                 [
                     new SduiChatStatusPillSpec
                     {
                         Label = "套餐",
                         ValueBind = "sources.usage.plan",
                         ToneBind = "sources.other.tone"
                     }
                 ]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("同一数据源", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillRefreshIntervalBelowMinimum_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills =
                 [
                     new SduiChatStatusPillSpec
                     {
                         Label = "套餐",
                         ValueBind = "sources.usage.plan",
                         RefreshIntervalSec = PluginSduiValidator.MinChatPillRefreshIntervalSec - 1
                     }
                 ]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("refreshIntervalSec", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillUnknownTabId_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills =
                 [
                     new SduiChatStatusPillSpec
                     {
                         Label = "套餐",
                         ValueBind = "sources.usage.plan",
                         TabId = "missing-tab"
                     }
                 ]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("未命中文档 tabs", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillLabelTooLong_Fails()
    {
        var document = BuildDocument
            (
             new SduiChatSlotsSpec
             {
                 StatusPills =
                 [
                     new SduiChatStatusPillSpec
                     {
                         Label = new string('长', PluginSduiValidator.MaxChatPillLabelLength + 1),
                         ValueBind = "sources.usage.plan"
                     }
                 ]
             }
            );

        var result = PluginSduiValidator.Validate(document);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("label 长度", StringComparison.Ordinal));
    }

    [Fact]
    public void StatusPillCountAbovePerPluginLimit_Fails()
    {
        var pills = Enumerable.Range(0, PluginSduiValidator.MaxChatStatusPillsPerPlugin + 1)
                              .Select
                                   (index => new SduiChatStatusPillSpec
                                    {
                                        Label = $"胶囊{index}",
                                        ValueBind = "sources.usage.plan"
                                    }
                                   )
                              .ToArray();

        var result = PluginSduiValidator.Validate(BuildDocument(new SduiChatSlotsSpec { StatusPills = pills }));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("statusPills 数量", StringComparison.Ordinal));
    }

    [Fact]
    public void ComposerActionCountAbovePerPluginLimit_Fails()
    {
        var actions = Enumerable.Range(0, PluginSduiValidator.MaxChatComposerActionsPerPlugin + 1)
                                .Select
                                     (index => new SduiChatComposerActionSpec
                                      {
                                          Id = $"action-{index}",
                                          Label = "动作",
                                          Kind = SduiChatComposerActionKinds.OpenPanel,
                                          TabId = "chat"
                                      }
                                     )
                                .ToArray();

        var result = PluginSduiValidator.Validate(BuildDocument(new SduiChatSlotsSpec { ComposerActions = actions }));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("composerActions 数量", StringComparison.Ordinal));
    }

    [Fact]
    public void SlashCommandWithoutLeadingSlash_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "status",
                              Label = "状态",
                              Kind = SduiChatComposerActionKinds.SlashCommand,
                              Command = "status"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("必须以 / 开头", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/sta\ntus")]
    [InlineData("/sta\rtus")]
    [InlineData("/sta\u0001tus")]
    public void SlashCommandWithControlCharacter_Fails(string command)
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "status",
                              Label = "状态",
                              Kind = SduiChatComposerActionKinds.SlashCommand,
                              Command = command
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("控制字符", StringComparison.Ordinal));
    }

    [Fact]
    public void SlashCommandTooLong_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "status",
                              Label = "状态",
                              Kind = SduiChatComposerActionKinds.SlashCommand,
                              Command = "/" + new string('a', PluginSduiValidator.MaxChatComposerCommandLength)
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("command 长度", StringComparison.Ordinal));
    }

    [Fact]
    public void OpenPanelWithUnknownTab_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "open",
                              Label = "打开",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              TabId = "missing-tab"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("未命中文档 tabs", StringComparison.Ordinal));
    }

    [Fact]
    public void OpenPanelWithCommand_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "open",
                              Label = "打开",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              Command = "/status"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("open_panel 动作中必须为空", StringComparison.Ordinal));
    }

    [Fact]
    public void SlashCommandWithTabId_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "status",
                              Label = "状态",
                              Kind = SduiChatComposerActionKinds.SlashCommand,
                              Command = "/status",
                              TabId = "chat"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("tabId 只允许出现在 open_panel", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateComposerActionId_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ComposerActions =
                      [
                          new SduiChatComposerActionSpec
                          {
                              Id = "same",
                              Label = "一",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              TabId = "chat"
                          },
                          new SduiChatComposerActionSpec
                          {
                              Id = "same",
                              Label = "二",
                              Kind = SduiChatComposerActionKinds.OpenPanel,
                              TabId = "chat"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("id 重复", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("*")]
    [InlineData("*tool")]
    [InlineData("tool*extra")]
    [InlineData("tool**")]
    [InlineData("tool name")]
    public void InvalidToolNamePattern_Fails(string pattern)
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = pattern,
                              Title = "工具",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }]
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("toolNamePattern", StringComparison.Ordinal));
    }

    [Fact]
    public void ExactToolPattern_Passes()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "读取文件",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }]
                          }
                      ]
                  }
                 )
            );

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    [Fact]
    public void ToolRendererCountAboveLimit_Fails()
    {
        var renderers = Enumerable.Range(0, PluginSduiValidator.MaxChatToolRenderersPerPlugin + 1)
                                  .Select
                                       (index => new SduiChatToolRendererSpec
                                        {
                                            ToolNamePattern = $"tool_{index}",
                                            Title = "工具",
                                            Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }]
                                        }
                                       )
                                  .ToArray();

        var result = PluginSduiValidator.Validate(BuildDocument(new SduiChatSlotsSpec { ToolRenderers = renderers }));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("toolRenderers 数量", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolRendererWithoutItems_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "读取文件",
                              Items = []
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("items 数量", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolRendererItemsAboveLimit_Fails()
    {
        var items = Enumerable.Range(0, PluginSduiValidator.MaxChatToolRendererItems + 1)
                              .Select
                                   (index => new SduiMetricOrKvItem { Label = $"行{index}", ValueBind = "result.path" })
                              .ToArray();

        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "读取文件",
                              Items = items
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("items 数量", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolRendererItemValueBindOutsideResultRoot_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "读取文件",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "sources.usage.plan" }]
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("result.*", StringComparison.Ordinal));
    }

    [Fact]
    public void ToolRendererPercentAndStatusBindOutsideResultRoot_Fail()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "读取文件",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }],
                              PercentBind = "sources.usage.percent",
                              StatusBind = "ui.status"
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("percentBind 必须为 result.*", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("statusBind 必须为 result.*", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateToolNamePattern_Fails()
    {
        var result = PluginSduiValidator.Validate
            (
             BuildDocument
                 (
                  new SduiChatSlotsSpec
                  {
                      ToolRenderers =
                      [
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "一",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }]
                          },
                          new SduiChatToolRendererSpec
                          {
                              ToolNamePattern = "read_file",
                              Title = "二",
                              Items = [new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" }]
                          }
                      ]
                  }
                 )
            );

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains("toolNamePattern 重复", StringComparison.Ordinal));
    }

    private static SduiChatSlotsSpec BuildValidChatSlots()
    {
        return new SduiChatSlotsSpec
        {
            StatusPills =
            [
                new SduiChatStatusPillSpec
                {
                    Label = "套餐",
                    ValueBind = "sources.usage.plan",
                    Tone = SduiChatPillTones.Info,
                    RefreshIntervalSec = 60,
                    TabId = "chat",
                    VisibleWhen = new SduiCondition { Bind = "sources.usage.plan", NotEmpty = true }
                }
            ],
            ComposerActions =
            [
                new SduiChatComposerActionSpec
                {
                    Id = "open-panel",
                    Label = "打开面板",
                    Kind = SduiChatComposerActionKinds.OpenPanel,
                    TabId = "chat"
                },
                new SduiChatComposerActionSpec
                {
                    Id = "status-command",
                    Label = "状态",
                    Kind = SduiChatComposerActionKinds.SlashCommand,
                    Command = "/status"
                }
            ],
            ToolRenderers =
            [
                new SduiChatToolRendererSpec
                {
                    ToolNamePattern = "read_file",
                    Title = "读取文件",
                    Items =
                    [
                        new SduiMetricOrKvItem { Label = "路径", ValueBind = "result.path" },
                        new SduiMetricOrKvItem
                        {
                            Label = "次数",
                            ValueBind = "result.count",
                            Format = SduiValueFormats.Number
                        }
                    ],
                    PercentBind = "result.percent",
                    StatusBind = "result.status"
                }
            ]
        };
    }

    private static PluginSduiDocument BuildDocument
    (
        SduiChatSlotsSpec? chatSlots,
        bool includeManualSource = false
    )
    {
        var sources = new List<SduiDataSource>
        {
            new()
            {
                Id = "usage",
                Kind = SduiDataSourceKinds.Rpc,
                Endpoint = "chatDemo/usage",
                ArgsTemplate = Json("""{"input":{}}"""),
                AutoLoad = true
            },
            new()
            {
                Id = "other",
                Kind = SduiDataSourceKinds.Rpc,
                Endpoint = "chatDemo/other",
                ArgsTemplate = Json("""{"input":{}}"""),
                AutoLoad = true
            },
            new()
            {
                Id = "prefs",
                Kind = SduiDataSourceKinds.Settings,
                Namespace = "chat-demo"
            }
        };

        var actions = new List<SduiActionSpec>();
        var blocks = new List<SduiBlockSpec>
        {
            new() { Type = SduiBlockTypes.StatusBanner, TitleBind = "sources.usage.plan" },
            new()
            {
                Type = SduiBlockTypes.KeyValueList,
                Items = [new SduiMetricOrKvItem { Label = "套餐", ValueBind = "sources.usage.plan" }]
            }
        };

        if (includeManualSource)
        {
            sources.Add
                (
                 new SduiDataSource
                 {
                     Id = "manual",
                     Kind = SduiDataSourceKinds.Rpc,
                     Endpoint = "chatDemo/manual",
                     ArgsTemplate = Json("""{"ref":{"$bind":"form.ref"}}"""),
                     AutoLoad = false
                 }
                );
            actions.Add
                (
                 new SduiActionSpec
                 {
                     Id = "query",
                     Kind = SduiActionKinds.OpenForm,
                     Title = "查询",
                     SubmitSource = "manual",
                     Fields =
                     [
                         new SduiFormField
                             { Key = "ref", Label = "Ref", Type = SduiFormFieldTypes.Text, Required = true }
                     ]
                 }
                );
            blocks.Add
                (
                 new SduiBlockSpec
                 {
                     Type = SduiBlockTypes.ActionBar,
                     Actions = [new SduiButtonItem { Label = "查询", ActionId = "query" }]
                 }
                );
            blocks.Add
                (
                 new SduiBlockSpec
                 {
                     Type = SduiBlockTypes.KeyValueList,
                     Items = [new SduiMetricOrKvItem { Label = "手动套餐", ValueBind = "sources.manual.plan" }]
                 }
                );
        }

        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = PackageName,
            PluginVersion = "1.0.0",
            Title = "对话插件槽",
            Sources = sources,
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "chat",
                    Label = "对话",
                    Blocks = blocks
                }
            ],
            Actions = actions,
            ChatSlots = chatSlots
        };
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
