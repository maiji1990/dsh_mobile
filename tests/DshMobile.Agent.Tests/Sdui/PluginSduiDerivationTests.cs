#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using System.Diagnostics;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     ADR-0038 B3/B4：契约派生器、只读试跑与派生编排的单元测试。
///     黄金向量使用 dsh-opencode-go 风格的 describe fixture，锁定「describe → PluginContract → SDUI v1 文档」的确定性映射；
///     另覆盖单端点失败降级、全失败 fail-closed、describe 缺失/未激活与缓存命中不回源。
/// </summary>
public sealed class PluginSduiDerivationTests : IDisposable
{
    private const string PackageName = "dsh-opencode-go";
    private const string PackageVersion = "0.5.2";

    /// <summary>真实的 describe 响应形状（camelCase，与 Host 插件输出一致）。</summary>
    private const string DescribeFixtureJson = """
                                               {
                                                 "schemaVersion": 1,
                                                 "package": "dsh-opencode-go",
                                                 "version": "0.5.2",
                                                 "services": [ "openCodeGoModels", "openCodeGoUsage", "openCodeGoAccounts" ],
                                                 "diagnostics": [],
                                                 "endpoints": [
                                                   {
                                                     "namespace": "openCodeGoModels",
                                                     "method": "probe",
                                                     "exportName": "probe",
                                                     "description": "Probe the model catalog.",
                                                     "parameters": [
                                                       {
                                                         "name": "input",
                                                         "wire": "input",
                                                         "source": "json",
                                                         "required": true,
                                                         "opaque": false,
                                                         "jsonSchema": {
                                                           "type": "object",
                                                           "properties": { "refresh": { "type": "boolean" } }
                                                         }
                                                       }
                                                     ],
                                                     "result": {
                                                       "type": "object",
                                                       "properties": {
                                                         "items": {
                                                           "type": "array",
                                                           "items": {
                                                             "type": "object",
                                                             "properties": {
                                                               "id": { "type": "string" },
                                                               "label": { "type": "string" },
                                                               "percent": { "type": "number" }
                                                             }
                                                           }
                                                         }
                                                       }
                                                     }
                                                   },
                                                   {
                                                     "namespace": "openCodeGoUsage",
                                                     "method": "read",
                                                     "exportName": "read",
                                                     "description": "Read the current usage snapshot.",
                                                     "parameters": [],
                                                     "result": {
                                                       "type": "object",
                                                       "properties": {
                                                         "plan": { "type": "string" },
                                                         "limitMicros": { "type": "number" },
                                                         "usedPercent": { "type": "number" },
                                                         "resetAt": { "type": "number" },
                                                         "status": { "type": "string" },
                                                         "items": {
                                                           "type": "array",
                                                           "items": {
                                                             "type": "object",
                                                             "properties": {
                                                               "label": { "type": "string" },
                                                               "percent": { "type": "number" },
                                                               "status": { "type": "string" }
                                                             }
                                                           }
                                                         }
                                                       }
                                                     }
                                                   },
                                                   {
                                                     "namespace": "openCodeGoUsage",
                                                     "method": "readAccount",
                                                     "exportName": "readAccount",
                                                     "description": "Read usage for one account.",
                                                     "parameters": [
                                                       {
                                                         "name": "ref",
                                                         "wire": "ref",
                                                         "source": "json",
                                                         "required": true,
                                                         "jsonSchema": { "type": "string", "pattern": "^[A-Za-z_][A-Za-z0-9_]*$" }
                                                       }
                                                     ],
                                                     "result": {
                                                       "type": "object",
                                                       "properties": {
                                                         "plan": { "type": "string" },
                                                         "usedPercent": { "type": "number" }
                                                       }
                                                     }
                                                   },
                                                   {
                                                     "namespace": "openCodeGoAccounts",
                                                     "method": "addAccount",
                                                     "exportName": "addAccount",
                                                     "description": "Add an account and store its API key.",
                                                     "parameters": [
                                                       {
                                                         "name": "input",
                                                         "wire": "input",
                                                         "source": "json",
                                                         "required": true,
                                                         "jsonSchema": {
                                                           "type": "object",
                                                           "required": [ "apiKey", "accountRef" ],
                                                           "properties": {
                                                             "apiKey": {
                                                               "type": "string",
                                                               "maxLength": 512,
                                                               "description": "Provider API key."
                                                             },
                                                             "accountRef": { "type": "string", "enum": [ "default", "work" ] },
                                                             "label": { "type": "string" }
                                                           }
                                                         }
                                                       }
                                                     ],
                                                     "result": {
                                                       "type": "object",
                                                       "properties": { "message": { "type": "string" } }
                                                     }
                                                   },
                                                   {
                                                     "namespace": "openCodeGoAccounts",
                                                     "method": "deleteAccount",
                                                     "exportName": "deleteAccount",
                                                     "description": "Delete one account.",
                                                     "parameters": [
                                                       {
                                                         "name": "accountRef",
                                                         "wire": "accountRef",
                                                         "source": "json",
                                                         "required": true,
                                                         "jsonSchema": { "type": "string" }
                                                       }
                                                     ],
                                                     "result": {
                                                       "type": "object",
                                                       "properties": { "message": { "type": "string" } }
                                                     }
                                                   }
                                                 ]
                                               }
                                               """;

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"dshm-sdui-derive-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
    }

    [Fact]
    public void Deriver_DescribeFixture_ProducesValidGoldenDocument()
    {
        var contract = LoadFixtureContract();

        var derivation = PluginSduiDeriver.Derive(contract, "opencode-go");

        Assert.False(derivation.IsEmpty);
        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        var document = derivation.Document;
        Assert.Equal(1, document.SchemaVersion);
        Assert.Equal(PackageName, document.PluginPackage);
        Assert.Equal(PackageVersion, document.PluginVersion);
        Assert.Equal(PackageName, document.Title);
        Assert.Equal("opencode-go", document.SettingsNamespace);

        // namespace → tab（顺序稳定），settings 数据源照旧挂载，但不再自动追加 settings_bridge 区块。
        Assert.Equal
            (
             new[] { "openCodeGoModels", "openCodeGoUsage", "openCodeGoAccounts" },
             document.Tabs.Select(tab => tab.Label).ToArray()
            );
        Assert.Equal
            (
             new[]
             {
                 "openCodeGoModels_probe",
                 "openCodeGoUsage_read",
                 "openCodeGoUsage_readAccount",
                 "settings"
             },
             document.Sources.Select(source => source.Id).ToArray()
            );
        Assert.Equal("openCodeGoUsage/read", document.Sources[1].Endpoint);
        Assert.Null(document.Sources[1].ArgsTemplate);
        Assert.Equal("settings", document.Sources[3].Id);

        // Tier 2（readAccount）不再自动加载，改为「手动源 + 查询表单 + 结果区块」。
        var readAccount = document.Sources[2];
        Assert.Equal("openCodeGoUsage/readAccount", readAccount.Endpoint);
        Assert.False(readAccount.AutoLoad);
        Assert.Equal
            (
             """{"ref":{"$bind":"form.ref","$default":""}}""",
             readAccount.ArgsTemplate!.Value.GetRawText()
            );
        var queryForm = Assert.Single
            (
             document.Actions,
             action => action.Kind == SduiActionKinds.OpenForm &&
                       action.SubmitSource == readAccount.Id
            );
        Assert.Equal(readAccount.Id, queryForm.SubmitSource);
        Assert.Null(queryForm.SubmitAction);
        var refField = Assert.Single(queryForm.Fields!);
        Assert.Equal("ref", refField.Key);
        Assert.True(refField.Required);
        Assert.Empty(derivation.NonFatalDiagnostics);

        // 外层必填对象、内层全可选（probe 同款）：合成为空对象，绝不写 optional 的假值。
        var probeArgs = document.Sources[0].ArgsTemplate!.Value;
        var probeInput = probeArgs.GetProperty("input");
        Assert.Equal(JsonValueKind.Object, probeInput.ValueKind);
        Assert.Empty(probeInput.EnumerateObject());

        var usageBlocks = document.Tabs[1].Blocks;
        Assert.Equal(SduiBlockTypes.StatusBanner, usageBlocks[0].Type);
        Assert.Equal("Read the current usage snapshot.", usageBlocks[0].Title);

        // 数值 + percent/limit 命名 → quota_bar，并带上同级的 reset/status 绑定。
        // 手动源 readAccount 也有自己的结果区块，这里只看 usage/read 的绑定。
        var quotaBars = usageBlocks
                       .Where
                            (block => block.Type == SduiBlockTypes.QuotaBar &&
                                      block.PercentBind?.StartsWith
                                          ("sources.openCodeGoUsage_read.", StringComparison.Ordinal) == true
                            )
                       .ToArray();
        Assert.Equal(2, quotaBars.Length);
        Assert.Contains
            (
             quotaBars,
             block => block.PercentBind == "sources.openCodeGoUsage_read.usedPercent" &&
                      block.ResetAtBind == "sources.openCodeGoUsage_read.resetAt" &&
                      block.StatusBind == "sources.openCodeGoUsage_read.status"
            );

        // 数组 → list_section，行标题/进度取 item.* 相对绑定。
        var list = Assert.Single(usageBlocks.Where(block => block.Type == SduiBlockTypes.ListSection));
        Assert.Equal("sources.openCodeGoUsage_read.items", list.ItemsBind);
        Assert.Equal("item.label", list.ItemTitleBind);
        Assert.Equal("item.percent", list.ItemProgressBind);
        Assert.Equal("item.status", list.ItemBadgeBind);

        // 对象标量 → key_value_list，format 按命名映射（*Micros → microCentsUsd，*At → relativeTime）。
        var keyValues = Assert.Single
            (
             usageBlocks.Where
                 (block =>
                      block.Type == SduiBlockTypes.KeyValueList &&
                      block.Items?.Any
                          (item =>
                               item.ValueBind?.StartsWith
                                   ("sources.openCodeGoUsage_read.", StringComparison.Ordinal) == true
                          ) == true
                 )
            );
        var kvItems = keyValues.Items!;
        Assert.Contains(kvItems, item => item.Label == "Plan" && item.ValueBind == "sources.openCodeGoUsage_read.plan");
        Assert.Contains
            (
             kvItems,
             item => item.ValueBind == "sources.openCodeGoUsage_read.limitMicros" &&
                     item.Format == SduiValueFormats.MicroCentsUsd
            );
        Assert.Contains
            (
             kvItems,
             item => item.ValueBind == "sources.openCodeGoUsage_read.resetAt" &&
                     item.Format == SduiValueFormats.RelativeTime
            );

        // 模型目录：对象里只有数组 → 只有 list_section。
        var modelsList = Assert.Single
            (document.Tabs[0].Blocks.Where(block => block.Type == SduiBlockTypes.ListSection));
        Assert.Equal("sources.openCodeGoModels_probe.items", modelsList.ItemsBind);
        Assert.Equal("item.label", modelsList.ItemTitleBind);

        // 变更动词 → action_bar + confirm；delete 用 danger。
        var accountsBlocks = document.Tabs[2].Blocks;
        var actionBars = accountsBlocks.Where(block => block.Type == SduiBlockTypes.ActionBar).ToArray();
        Assert.Equal(2, actionBars.Length);
        var addButtons = actionBars[0].Actions!;
        Assert.Equal(2, addButtons.Count);
        Assert.True(addButtons[0].Confirm);
        Assert.Equal("primary", addButtons[0].Style);
        Assert.Equal("填写表单", addButtons[1].Label);
        var deleteButton = Assert.Single(actionBars[1].Actions!);
        Assert.True(deleteButton.Confirm);
        Assert.Equal("danger", deleteButton.Style);

        // 输入对象 → open_form；submitAction 指回同一端点；密码字段 + required 枚举 select。
        var form = Assert.Single
            (
             document.Actions.Where
                 (action =>
                      action.Kind == SduiActionKinds.OpenForm && action.SubmitAction is not null
                 )
            );
        Assert.Equal("openCodeGoAccounts_addAccount_form", form.Id);
        Assert.Equal(new[] { "apiKey", "accountRef", "label" }, form.Fields!.Select(field => field.Key).ToArray());
        Assert.Equal(SduiFormFieldTypes.Password, form.Fields![0].Type);
        Assert.True(form.Fields[0].Required);
        Assert.Equal(512, form.Fields[0].MaxLength);
        Assert.Equal(SduiFormFieldTypes.Select, form.Fields[1].Type);
        Assert.True(form.Fields[1].Required);
        Assert.Equal("default", form.Fields[1].DefaultValue);
        Assert.Equal(new[] { "default", "work" }, form.Fields[1].Options!.Select(option => option.Value).ToArray());
        Assert.Equal(SduiFormFieldTypes.Text, form.Fields[2].Type);
        Assert.False(form.Fields[2].Required);

        var submit = Assert.Single(document.Actions.Where(action => action.Id == form.SubmitAction));
        Assert.Equal(SduiActionKinds.Rpc, submit.Kind);
        Assert.Equal("openCodeGoAccounts/addAccount", submit.Endpoint);
        var inputTemplate = submit.PayloadTemplate!.Value.GetProperty("input");
        Assert.Equal("form.apiKey", inputTemplate.GetProperty("apiKey").GetProperty("$bind").GetString());

        // 表单动作与 rpc 动作都指向同一端点；P0 收口后常规派生 Tab 不再追加 settings_bridge。
        Assert.Contains
            (
             document.Actions,
             action => action.Kind == SduiActionKinds.Rpc &&
                       action.Endpoint == "openCodeGoAccounts/addAccount"
            );
        Assert.DoesNotContain
            (
             document.Tabs.SelectMany(tab => tab.Blocks),
             block => block.Type == SduiBlockTypes.SettingsBridge
            );

        Assert.Equal(3, document.Tabs.Count);
        Assert.True(document.Sources.Count <= PluginSduiValidator.MaxSources);
        Assert.True(document.Actions.Count <= PluginSduiValidator.MaxActions);
        Assert.True(document.Tabs.Sum(tab => tab.Blocks.Count) <= PluginSduiValidator.MaxBlocksPerDocument);
    }

    [Fact]
    public void Deriver_SameContract_IsDeterministic()
    {
        var first = PluginSduiDeriver.Derive(LoadFixtureContract(), "opencode-go");
        var second = PluginSduiDeriver.Derive(LoadFixtureContract(), "opencode-go");

        Assert.Equal(Serialize(first.Document), Serialize(second.Document));
    }

    [Fact]
    public void ContractFingerprint_IsStableAndOnlyHashesContractInput()
    {
        var first = PluginContractFingerprint.Compute(LoadFixtureContract());
        var second = PluginContractFingerprint.Compute(LoadFixtureContract());
        Assert.Equal(first, second);
        Assert.Matches("^[0-9a-f]{64}$", first);

        var changed = Contract
            (
             Endpoint
                 (
                  "openCodeGoUsage",
                  "read",
                  """{ "type": "object", "properties": { "usedPercent": { "type": "number" } } }"""
                 )
            );
        Assert.NotEqual(first, PluginContractFingerprint.Compute(changed));
        Assert.DoesNotContain("usedPercent", first, StringComparison.Ordinal);
    }

    [Fact]
    public void Deriver_UnknownVerbsAndOpaqueSchemas_ProduceEmptyDocumentInsteadOfFakeBlocks()
    {
        var contract = Contract
            (
             Endpoint
                 (
                  "openCodeGoMisc", "reroll",
                  """{ "type": "object", "properties": { "value": { "type": "string" } } }"""
                 ),
             Endpoint("openCodeGoMisc", "listThings", null)
            );

        var derivation = PluginSduiDeriver.Derive(contract, "opencode-go");

        Assert.True(derivation.IsEmpty);
        Assert.Empty(derivation.Document.Tabs);
        // 即使为空也不得挂 settings，避免造出「只有设置页」的假面板。
        Assert.DoesNotContain(derivation.Document.Sources, source => source.Kind == SduiDataSourceKinds.Settings);
    }

    [Fact]
    public void Contract_FromDescribe_DropsReservedNamespacesAndUnsafeSegments()
    {
        const string json = """
                            {
                              "schemaVersion": 1,
                              "package": "dsh-opencode-go",
                              "version": "0.5.2",
                              "services": [],
                              "diagnostics": [ "truncated" ],
                              "truncated": true,
                              "endpoints": [
                                { "namespace": "settings", "method": "mutate", "parameters": [], "result": { "type": "object" } },
                                { "namespace": "bad namespace", "method": "read", "parameters": [], "result": { "type": "object" } },
                                {
                                  "namespace": "openCodeGoUsage",
                                  "method": "read",
                                  "parameters": [
                                    { "name": "account", "wire": "account", "source": "lookup", "required": true },
                                    {
                                      "name": "query",
                                      "wire": "query",
                                      "source": "json",
                                      "required": true,
                                      "opaque": true,
                                      "jsonSchemaError": "unsupported"
                                    }
                                  ],
                                  "result": { "type": "object", "properties": { "plan": { "type": "string" } } }
                                }
                              ]
                            }
                            """;
        var describe = JsonSerializer.Deserialize(json, PluginSduiJsonContext.Default.SduiDescribeResult);
        Assert.NotNull(describe);

        var contract = PluginContract.FromDescribe(describe, PackageName, PackageVersion);

        // 保留命名空间与含空格的段被丢弃：派生出的 sources 一定过不了扩展 RPC 白名单。
        var endpoint = Assert.Single(contract.Endpoints);
        Assert.Equal("openCodeGoUsage/read", endpoint.Endpoint);
        Assert.Equal(2, endpoint.Parameters.Count);
        Assert.Equal(SduiParameterSources.Lookup, endpoint.Parameters[0].Source);
        Assert.True(endpoint.Parameters[0].Required);
        Assert.True(endpoint.Parameters[1].Opaque);
        Assert.Null(endpoint.Parameters[1].JsonSchema);
        Assert.True(contract.Truncated);
        Assert.Contains("truncated", contract.Diagnostics);
    }

    [Fact]
    public void Deriver_SkipsUnknownVerbsAndUnsafePropertyNames()
    {
        var contract = Contract
            (
             Endpoint("settings", "mutate", """{ "type": "object", "properties": { "ok": { "type": "boolean" } } }"""),
             Endpoint
                 (
                  "openCodeGoUsage",
                  "read",
                  """
                  {
                    "type": "object",
                    "properties": {
                      "plan": { "type": "string" },
                      "items[0]": { "type": "string" }
                    }
                  }
                  """
                 )
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.False(derivation.IsEmpty);
        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        Assert.DoesNotContain
            (
             derivation.Document.Sources,
             source => source.Endpoint is not null && source.Endpoint.StartsWith("settings/", StringComparison.Ordinal)
            );
        var keyValues = Assert.Single
            (derivation.Document.Tabs[0].Blocks.Where(block => block.Type == SduiBlockTypes.KeyValueList));
        Assert.Single(keyValues.Items!);
        Assert.Equal("sources.openCodeGoUsage_read.plan", keyValues.Items![0].ValueBind);
    }

    [Fact]
    public void Deriver_VerbBoundaries_DoNotMisfire()
    {
        // settle 不是变更 set、readiness 不是只读 read：没有 camelCase 边界就不算动词命中，必须跳过。
        var contract = Contract
            (
             Endpoint
                 (
                  "openCodeGoMisc", "settle",
                  """{ "type": "object", "properties": { "value": { "type": "string" } } }"""
                 ),
             Endpoint
                 (
                  "openCodeGoMisc", "readiness",
                  """{ "type": "object", "properties": { "value": { "type": "string" } } }"""
                 )
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsEmpty);
        Assert.Empty(derivation.Document.Sources);
    }

    [Fact]
    public void Deriver_TruncatesTabsBeyondValidatorLimit()
    {
        var endpoints = new List<PluginContractEndpoint>();
        for (var index = 0; index < 12; index++)
            endpoints.Add
                (
                 Endpoint
                     (
                      $"ns{index}",
                      "list",
                      """{ "type": "object", "properties": { "value": { "type": "string" } } }"""
                     )
                );

        var derivation = PluginSduiDeriver.Derive
            (
             new PluginContract
             {
                 SchemaVersion = 1,
                 Package = PackageName,
                 Version = PackageVersion,
                 Endpoints = endpoints
             }
            );

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        Assert.Equal(PluginSduiValidator.MaxTabs, derivation.Document.Tabs.Count);
        Assert.True(derivation.Document.Sources.Count <= PluginSduiValidator.MaxSources);
    }

    [Fact]
    public void Deriver_InvalidPackage_FailsValidationInsteadOfPretendingSuccess()
    {
        var contract = new PluginContract
        {
            SchemaVersion = 1,
            Package = "not a package name",
            Version = PackageVersion,
            Endpoints =
            [
                Endpoint("ns", "list", """{ "type": "object", "properties": { "value": { "type": "string" } } }""")
            ]
        };

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.False(derivation.IsEmpty);
        Assert.False(derivation.IsValid);
        Assert.Contains
            (derivation.ValidationErrors, error => error.Contains("pluginPackage", StringComparison.Ordinal));
    }

    [Fact]
    public void Deriver_RequiredObjectWithOnlyOptionalInnerProperties_IsAutoLoaded()
    {
        var contract = Contract
            (
             new PluginContractEndpoint
             {
                 Namespace = "models",
                 Method = "probe",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "input",
                         Wire = "input",
                         Required = true,
                         JsonSchema = Parse
                             (
                              """
                              {
                                "type": "object",
                                "properties": {
                                  "baseURL": { "type": "string" },
                                  "refresh": { "type": "boolean" }
                                }
                              }
                              """
                             )
                     }
                 ],
                 Result = Parse
                     (
                      """
                      {
                        "type": "object",
                        "properties": {
                          "items": {
                            "type": "array",
                            "items": { "type": "object", "properties": { "id": { "type": "string" } } }
                          }
                        }
                      }
                      """
                     )
             }
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        var source = Assert.Single(derivation.Document.Sources);
        // 外层必填对象、内层全可选：合成为空对象，不写 optional 的空字符串/假布尔值。
        Assert.Equal("""{"input":{}}""", source.ArgsTemplate!.Value.GetRawText());
        Assert.Empty(derivation.NonFatalDiagnostics);
    }

    [Fact]
    public void Deriver_RequiredEnum_SynthesizesFirstValue()
    {
        var contract = Contract
            (
             new PluginContractEndpoint
             {
                 Namespace = "analytics",
                 Method = "read",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "window",
                         Wire = "window",
                         Required = true,
                         JsonSchema = Parse("""{ "type": "string", "enum": [ "24h", "7d", "30d" ] }""")
                     }
                 ],
                 Result = Parse("""{ "type": "object", "properties": { "requests": { "type": "number" } } }""")
             }
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        var source = Assert.Single(derivation.Document.Sources);
        Assert.Equal("""{"window":"24h"}""", source.ArgsTemplate!.Value.GetRawText());
        Assert.Empty(derivation.NonFatalDiagnostics);
    }

    [Fact]
    public void Deriver_RequiredIdentifierWithoutDefault_CreatesOnDemandForm()
    {
        var contract = Contract
            (
             new PluginContractEndpoint
             {
                 Namespace = "usage",
                 Method = "readAccount",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "accountRef",
                         Wire = "accountRef",
                         Required = true,
                         JsonSchema = Parse("""{ "type": "string" }""")
                     }
                 ],
                 Result = Parse("""{ "type": "object", "properties": { "plan": { "type": "string" } } }""")
             }
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        Assert.False(derivation.IsEmpty);
        // 绝不合成 "" 去自动调用：生成 autoLoad=false 的源，由用户填参数后查询。
        var source = Assert.Single(derivation.Document.Sources);
        Assert.False(source.AutoLoad);
        Assert.Equal
            (
             """{"accountRef":{"$bind":"form.accountRef","$default":""}}""",
             source.ArgsTemplate!.Value.GetRawText()
            );

        var form = Assert.Single(derivation.Document.Actions);
        Assert.Equal(SduiActionKinds.OpenForm, form.Kind);
        Assert.Equal(source.Id, form.SubmitSource);
        Assert.Null(form.SubmitAction);
        var field = Assert.Single(form.Fields!);
        Assert.Equal("accountRef", field.Key);
        Assert.True(field.Required);

        var tab = Assert.Single(derivation.Document.Tabs);
        Assert.Contains(tab.Blocks, block => block.Type == SduiBlockTypes.ActionBar);
        Assert.Contains(tab.Blocks, block => block.Type == SduiBlockTypes.KeyValueList);
        Assert.Empty(derivation.NonFatalDiagnostics);
    }

    [Fact]
    public void Deriver_OptionalOpaqueParameter_StillAutoLoads()
    {
        var contract = Contract
            (
             new PluginContractEndpoint
             {
                 Namespace = "usage",
                 Method = "read",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "ref",
                         Wire = "ref",
                         Required = false,
                         Opaque = true,
                         JsonSchemaError = "codec_has_no_json_schema"
                     }
                 ],
                 Result = Parse("""{ "type": "object", "properties": { "plan": { "type": "string" } } }""")
             }
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        var source = Assert.Single(derivation.Document.Sources);
        // 可选 opaque 参数调用时省略即可，不降级端点。
        Assert.Equal("{}", source.ArgsTemplate!.Value.GetRawText());
        Assert.Empty(derivation.NonFatalDiagnostics);
    }

    [Fact]
    public void Deriver_NamespacesWithOnlyOnDemandEndpoints_CreateFormsInsteadOfExplainer()
    {
        var contract = Contract
            (
             new PluginContractEndpoint
             {
                 Namespace = "usage",
                 Method = "readAccount",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "ref",
                         Wire = "ref",
                         Required = true,
                         JsonSchema = Parse("""{ "type": "string" }""")
                     }
                 ],
                 Result = Parse("""{ "type": "object", "properties": { "plan": { "type": "string" } } }""")
             },
             new PluginContractEndpoint
             {
                 Namespace = "analytics",
                 Method = "read",
                 Parameters =
                 [
                     new PluginContractParameter
                     {
                         Name = "query",
                         Wire = "query",
                         Required = true,
                         JsonSchema = Parse
                             (
                              """
                              {
                                "type": "object",
                                "required": [ "accountRef" ],
                                "properties": { "accountRef": { "type": "string" } }
                              }
                              """
                             )
                     }
                 ],
                 Result = Parse("""{ "type": "object", "properties": { "requests": { "type": "number" } } }""")
             },
             new PluginContractEndpoint
             {
                 Namespace = "models",
                 Method = "read",
                 Result = Parse
                     (
                      """"
                      {
                        "type": "object",
                        "properties": {
                          "items": {
                            "type": "array",
                            "items": { "type": "object", "properties": { "id": { "type": "string" } } }
                          }
                        }
                      }
                      """"
                     )
             }
            );

        var derivation = PluginSduiDeriver.Derive(contract);

        Assert.True(derivation.IsValid, string.Join("；", derivation.ValidationErrors));
        Assert.False(derivation.IsEmpty);
        Assert.Equal(3, derivation.Document.Sources.Count);
        Assert.Equal(1, derivation.Document.Sources.Count(source => source.AutoLoad));
        Assert.Equal(2, derivation.Document.Sources.Count(source => !source.AutoLoad));
        Assert.Contains(derivation.Document.Sources, source => source.Endpoint == "models/read");

        // 两个只有 Tier 2 端点的 namespace 也生成查询表单，而不是只剩一条说明横幅。
        Assert.Equal(3, derivation.Document.Tabs.Count);
        var queryActions = derivation.Document.Actions
                                     .Where
                                          (action => action.Kind == SduiActionKinds.OpenForm &&
                                                     action.SubmitSource is not null
                                          )
                                     .ToArray();
        Assert.Equal(2, queryActions.Length);
        Assert.DoesNotContain
            (
             derivation.Document.Tabs.SelectMany(tab => tab.Blocks),
             block => block.Type == SduiBlockTypes.StatusBanner && block.Title == "此页数据需要额外参数"
            );
        Assert.Empty(derivation.NonFatalDiagnostics);
    }

    [Fact]
    public void Deriver_VersionIsPinnedToFour_ForCacheInvalidation()
    {
        // 缓存按 deriverVersion 失效；规则变更必须改这里并同步 ADR/黄金向量。
        Assert.Equal(4, PluginSduiDeriver.DeriverVersion);
    }

    [Fact]
    public async Task Probe_SkipsManualSources()
    {
        var document = Document
            (
             [
                 RpcSource("auto", "ns/auto"),
                 new SduiDataSource
                 {
                     Id = "manual",
                     Kind = SduiDataSourceKinds.Rpc,
                     Endpoint = "ns/manual",
                     AutoLoad = false
                 }
             ]
            );
        var gateway = new FakeDerivationGateway();

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway);

        Assert.Equal(1, probe.RpcSourceCount);
        Assert.Equal(new[] { "ns/auto" }, gateway.RpcEndpoints.ToArray());
    }

    [Fact]
    public async Task Probe_BoundedConcurrency_ProbesInParallelWithoutExceedingLimit()
    {
        var document = Document
            (
             [
                 RpcSource("s1", "ns/m1"),
                 RpcSource("s2", "ns/m2"),
                 RpcSource("s3", "ns/m3"),
                 RpcSource("s4", "ns/m4"),
                 RpcSource("s5", "ns/m5")
             ]
            );
        var gateway = new ConcurrencyGateway { Delay = TimeSpan.FromMilliseconds(40) };

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway, maxConcurrency: 3);

        Assert.Equal(5, probe.RpcSourceCount);
        Assert.Equal(0, probe.FailureCount);
        Assert.False(probe.AllFailed);
        Assert.InRange(gateway.MaxConcurrent, 2, 3);
    }

    [Fact]
    public async Task Service_WithProbeCoordinator_SavesBeforeProbeCompletes()
    {
        var store = CreateStore();
        var rpcGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gateway = new FakeDerivationGateway
        {
            DescribeResult = LoadFixtureDescribe(),
            RpcGate = rpcGate
        };
        using var coordinator = new PluginProbeCoordinator(gateway);
        var service = new PluginSduiDerivationService(gateway, store, null, coordinator);

        var result = await service.DeriveAsync(PackageName, PackageVersion).WaitAsync(TimeSpan.FromSeconds(3));

        // 首帧不等探测：落盘已完成，探测仍卡在闸门。
        Assert.True(result.Found);
        Assert.NotNull(store.TryGetCacheFilePath(PackageName, PackageVersion));
        var running = coordinator.TryGet(PackageName, PackageVersion);
        Assert.NotNull(running);
        Assert.Equal(PluginProbeState.Running, running!.State);

        rpcGate.SetResult();
        for (var attempt = 0;
             attempt < 100 && coordinator.TryGet(PackageName, PackageVersion)?.State == PluginProbeState.Running;
             attempt++)
            await Task.Delay(20);

        var completed = coordinator.TryGet(PackageName, PackageVersion);
        Assert.NotNull(completed);
        Assert.NotEqual(PluginProbeState.Running, completed!.State);
    }

    [Fact]
    public async Task Probe_SingleRpcSourceFailure_IsDiagnosticOnly()
    {
        var document = Document
            (
             [
                 RpcSource("usage", "openCodeGoUsage/read"),
                 RpcSource("models", "openCodeGoModels/probe")
             ]
            );
        var gateway = new FakeDerivationGateway
        {
            RpcResults = new Queue<Outcome<JsonElement>>
                (
                 [
                     Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid"),
                     Outcome<JsonElement>.Ok(EmptyObject())
                 ]
                )
        };

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway);

        Assert.Equal(2, probe.RpcSourceCount);
        Assert.Equal(1, probe.FailureCount);
        Assert.False(probe.AllFailed);
        var diagnostic = Assert.Single(probe.Diagnostics);
        Assert.Contains("usage", diagnostic, StringComparison.Ordinal);
        Assert.Contains("gateway/input-invalid", diagnostic, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Probe_AllRpcSourcesFail_FailsClosed()
    {
        var document = Document
            (
             [
                 RpcSource("usage", "openCodeGoUsage/read"),
                 RpcSource("analytics", "openCodeGoAnalytics/read")
             ]
            );
        var gateway = new FakeDerivationGateway
        {
            RpcResults = new Queue<Outcome<JsonElement>>
                (
                 [
                     Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid"),
                     Outcome<JsonElement>.Fail(DshFailureCode.InvalidState, "typert/input-invalid")
                 ]
                )
        };

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway);

        Assert.Equal(2, probe.FailureCount);
        Assert.True(probe.AllFailed);
        Assert.Equal(2, probe.Diagnostics.Count);
    }

    [Fact]
    public async Task Probe_SlowEndpoints_AreBoundedAndDoNotFailTheDocument()
    {
        var document = Document
            (
             [
                 RpcSource("usage", "openCodeGoUsage/read"),
                 RpcSource("models", "openCodeGoModels/probe")
             ]
            );
        var gateway = new FakeDerivationGateway { RpcDelay = TimeSpan.FromSeconds(30) };
        var clock = Stopwatch.GetTimestamp();

        var probe = await PluginSduiProbe.ProbeAsync
                        (
                         document,
                         gateway,
                         TimeSpan.FromMilliseconds(50),
                         TimeSpan.FromMilliseconds(200)
                        );

        var elapsed = Stopwatch.GetElapsedTime(clock);
        Assert.True
            (
             elapsed < TimeSpan.FromSeconds(5),
             $"probe took {elapsed.TotalMilliseconds:F0} ms despite a 200 ms budget"
            );
        Assert.Equal(2, probe.RpcSourceCount);
        // 超时与传输失败同等对待：只说明端点慢，不代表输入契约有误，文档照常可用。
        Assert.Equal(0, probe.FailureCount);
        Assert.False(probe.AllFailed);
        Assert.Empty(probe.Diagnostics);
    }

    [Fact]
    public async Task Probe_BusinessAndTransportFailures_AreSilent()
    {
        var document = Document
            (
             [
                 RpcSource("usage", "openCodeGoUsage/read"),
                 RpcSource("models", "openCodeGoModels/probe")
             ]
            );
        var gateway = new FakeDerivationGateway
        {
            RpcResults = new Queue<Outcome<JsonElement>>
                (
                 [
                     // 业务错误：端点可用但当前没有数据，不算派生契约失败。
                     Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "opencode-go/usage-unavailable"),
                     // 传输异常：更不代表输入契约有误。
                     Outcome<JsonElement>.Fail(DshFailureCode.TransportLost, "transport.connection_lost")
                 ]
                )
        };

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway);

        Assert.Equal(0, probe.FailureCount);
        Assert.False(probe.AllFailed);
        Assert.Empty(probe.Diagnostics);
    }

    [Fact]
    public async Task Probe_NeverInvokesActionEndpoints()
    {
        var document = Document
            (
             [RpcSource("usage", "openCodeGoUsage/read")],
             [
                 new SduiActionSpec
                 {
                     Id = "deleteAccount",
                     Kind = SduiActionKinds.Rpc,
                     Endpoint = "openCodeGoAccounts/deleteAccount"
                 }
             ]
            );
        var gateway = new FakeDerivationGateway();

        var probe = await PluginSduiProbe.ProbeAsync(document, gateway);

        Assert.Equal(1, probe.RpcSourceCount);
        Assert.Equal(new[] { "openCodeGoUsage/read" }, gateway.RpcEndpoints.ToArray());
    }

    [Fact]
    public async Task Service_DescribeUnavailable_ReturnsStableDiagnostic()
    {
        var gateway = new FakeDerivationGateway();
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.DescribeUnavailableDiagnostic, result.DiagnosticKey);
        Assert.Null(result.Document);
        Assert.Equal(1, gateway.DescribeCalls);
    }

    [Fact]
    public async Task Service_PackageNotActive_ReturnsDistinctDiagnostic()
    {
        var describe = LoadFixtureDescribe();
        describe = new SduiDescribeResult
        {
            SchemaVersion = describe.SchemaVersion,
            Package = describe.Package,
            Version = describe.Version,
            Endpoints = [],
            Services = [],
            Diagnostics = ["package_not_active"]
        };
        var gateway = new FakeDerivationGateway { DescribeResult = describe };
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.PackageNotActiveDiagnostic, result.DiagnosticKey);
    }

    [Fact]
    public async Task Service_EmptyContract_ReturnsDeriveEmpty()
    {
        var gateway = new FakeDerivationGateway
        {
            DescribeResult = new SduiDescribeResult
            {
                SchemaVersion = 1,
                Package = PackageName,
                Version = PackageVersion,
                Endpoints = [],
                Diagnostics = []
            }
        };
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.DeriveEmptyDiagnostic, result.DiagnosticKey);
        Assert.NotNull(result.ValidationErrors);
        Assert.NotEmpty(result.ValidationErrors!);
    }


    [Fact]
    public async Task Service_SchemaLessContract_ReportsMissingSchemasInsteadOfFakePanel()
    {
        // 真实 dsh-opencode-go 0.5.2 的 SRC codec 不投影 JSON Schema：端点存在，但无可展示结果结构。
        var gateway = new FakeDerivationGateway
        {
            DescribeResult = new SduiDescribeResult
            {
                SchemaVersion = 1,
                Package = PackageName,
                Version = PackageVersion,
                Endpoints =
                [
                    new SduiEndpointContract
                    {
                        Namespace = "opencodeGoModels",
                        Method = "read",
                        Parameters = []
                    }
                ],
                Diagnostics = []
            }
        };
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.DeriveEmptyDiagnostic, result.DiagnosticKey);
        Assert.Contains
            (
             result.ValidationErrors!,
             detail => detail.Contains("结果 Schema 0 个", StringComparison.Ordinal)
            );
    }

    [Fact]
    public async Task Service_DerivesSavesAndReportsDerivedSource()
    {
        var store = CreateStore();
        var gateway = new FakeDerivationGateway { DescribeResult = LoadFixtureDescribe() };
        var notes = new List<string>();
        var service = new PluginSduiDerivationService(gateway, store, notes.Add);

        var result = await service.DeriveAsync(PackageName, PackageVersion, "opencode-go");

        // 诊断行只含计数与稳定键，供真机 logcat 核对 describe 是否真的通了。
        var deriveLine = Assert.Single(notes);
        Assert.Contains("plugin_sdui.derive", deriveLine, StringComparison.Ordinal);
        Assert.Contains("found=True", deriveLine, StringComparison.Ordinal);
        Assert.Contains("source=derived-describe", deriveLine, StringComparison.Ordinal);
        Assert.Contains("describe=ok:", deriveLine, StringComparison.Ordinal);
        Assert.Contains("endpoints=", deriveLine, StringComparison.Ordinal);
        Assert.DoesNotContain("input", deriveLine, StringComparison.OrdinalIgnoreCase);

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.DescribeSource, result.Source);
        Assert.Equal(PackageVersion, result.Document!.PluginVersion);
        Assert.Equal(PluginSduiStore.DescribeSource, result.Document.Source);
        Assert.Equal(PluginSduiDeriver.DeriverVersion, result.Document.DeriverVersion);
        Assert.Equal(64, result.Document.ContractHash!.Length);
        // 试跑只打 rpc 数据源，且绝不执行 actions。
        Assert.Equal
            (
             new[] { "openCodeGoModels/probe", "openCodeGoUsage/read" },
             gateway.RpcEndpoints.ToArray()
            );
        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        Assert.True(File.Exists(cachePath));

        // 第二次调用命中版本化缓存，不再回源 describe；重开仍能辨认真实派生来源。
        var cached = await service.DeriveAsync(PackageName, PackageVersion, "opencode-go");
        Assert.Equal(2, notes.Count);
        Assert.Contains("source=cache", notes[^1], StringComparison.Ordinal);
        Assert.Contains("describe=skipped", notes[^1], StringComparison.Ordinal);
        Assert.True(cached.Found);
        Assert.Equal(PluginSduiStore.CacheSource, cached.Source);
        Assert.Equal(PluginSduiStore.DescribeSource, cached.Document!.Source);
        Assert.Equal(PluginSduiDeriver.DeriverVersion, cached.Document.DeriverVersion);
        Assert.Equal(result.Document.ContractHash, cached.Document.ContractHash);
        Assert.Equal(1, gateway.DescribeCalls);
    }

    [Fact]
    public async Task Service_SingleProbeFailure_StillSavesAndSurfacesDiagnostics()
    {
        var store = CreateStore();
        var gateway = new FakeDerivationGateway
        {
            DescribeResult = LoadFixtureDescribe(),
            RpcResults = new Queue<Outcome<JsonElement>>
                (
                 [
                     Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid"),
                     Outcome<JsonElement>.Ok(EmptyObject())
                 ]
                )
        };
        var service = new PluginSduiDerivationService(gateway, store);

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.DescribeSource, result.Source);
        Assert.Contains
            (
             result.ValidationErrors!,
             detail => detail.Contains("只读试跑失败", StringComparison.Ordinal)
            );
        Assert.True(File.Exists(store.TryGetCacheFilePath(PackageName, PackageVersion)!));
    }

    [Fact]
    public async Task Service_AllProbeFailed_DoesNotWriteCache()
    {
        var store = CreateStore();
        var gateway = new FakeDerivationGateway
        {
            DescribeResult = LoadFixtureDescribe(),
            RpcResults = new Queue<Outcome<JsonElement>>
                (
                 [
                     Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid"),
                     Outcome<JsonElement>.Fail(DshFailureCode.ProtocolMismatch, "gateway/input-invalid")
                 ]
                )
        };
        var service = new PluginSduiDerivationService(gateway, store);

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.ProbeFailedDiagnostic, result.DiagnosticKey);
        Assert.NotNull(result.ValidationErrors);
        Assert.Equal(2, result.ValidationErrors!.Count);
        Assert.False(File.Exists(store.TryGetCacheFilePath(PackageName, PackageVersion)!));
    }

    [Fact]
    public async Task Service_SchemaLessDescribe_EnrichesFromDtsAndMarksDerivedDts()
    {
        var store = CreateStore
            (
             dtsFiles:
             [
                 new PluginDtsSourceFile("lib/types/contracts.d.ts", SduiDtsFixtures.OpenCodeGo052Contracts)
             ]
            );
        var gateway = new FakeDerivationGateway { DescribeResult = SchemaLessDescribe() };
        var service = new PluginSduiDerivationService(gateway, store);

        var result = await service.DeriveAsync(PackageName, PackageVersion, "opencode-go");

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.DtsSource, result.Source);
        Assert.Equal(PackageVersion, result.Document!.PluginVersion);
        Assert.Equal(PluginSduiStore.DtsSource, result.Document.Source);
        Assert.Equal(PluginSduiDeriver.DeriverVersion, result.Document.DeriverVersion);
        Assert.Equal(64, result.Document.ContractHash!.Length);
        Assert.Equal
            (
             new[] { "opencodeGoModels", "opencodeGoUsage", "opencodeGoAnalytics" },
             result.Document.Tabs.Select(tab => tab.Label).ToArray()
            );

        // 只读试跑只打「入参可确定性合成」的只读端点；需要账号标识的端点被静态拦截，绝不空参硬调。
        Assert.Equal
            (
             new[]
             {
                 "opencodeGoModels/read",
                 "opencodeGoModels/probe",
                 "opencodeGoUsage/read"
             },
             gateway.RpcEndpoints.ToArray()
            );

        // 需要真实账号标识的端点不自动加载，改为手动源 + 查询表单；.d.ts 补齐的 Schema 让 probe 合成为空对象。
        var readAccountSource = Assert.Single
            (
             result.Document.Sources,
             source => source.Endpoint == "opencodeGoUsage/readAccount"
            );
        Assert.False(readAccountSource.AutoLoad);
        var analyticsSource = Assert.Single
            (
             result.Document.Sources,
             source => source.Endpoint == "opencodeGoAnalytics/read"
            );
        Assert.False(analyticsSource.AutoLoad);
        Assert.Contains
            (
             result.Document.Actions,
             action => action.Kind == SduiActionKinds.OpenForm &&
                       action.SubmitSource == readAccountSource.Id
            );
        Assert.Contains
            (
             result.Document.Actions,
             action => action.Kind == SduiActionKinds.OpenForm &&
                       action.SubmitSource == analyticsSource.Id
            );

        var cachePath = store.TryGetCacheFilePath(PackageName, PackageVersion);
        Assert.NotNull(cachePath);
        Assert.True(File.Exists(cachePath));

        // 第二次直接命中缓存，不再回源；缓存文档保留 derived-dts 元数据，UI 不会误标成普通 cache。
        var cached = await service.DeriveAsync(PackageName, PackageVersion, "opencode-go");
        Assert.True(cached.Found);
        Assert.Equal(PluginSduiStore.CacheSource, cached.Source);
        Assert.Equal(PluginSduiStore.DtsSource, cached.Document!.Source);
        Assert.Equal(PluginSduiDeriver.DeriverVersion, cached.Document.DeriverVersion);
        Assert.Equal(result.Document.ContractHash, cached.Document.ContractHash);
        Assert.Equal(1, gateway.DescribeCalls);
    }

    [Fact]
    public async Task Service_SchemaLessDescribeWithoutDts_ReportsDeclarationEvidence()
    {
        var gateway = new FakeDerivationGateway { DescribeResult = SchemaLessDescribe() };
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.DeriveEmptyDiagnostic, result.DiagnosticKey);
        Assert.Contains
            (
             result.ValidationErrors!,
             detail => detail.Contains("未能读取包内类型声明", StringComparison.Ordinal)
            );
        Assert.Contains
            (
             result.ValidationErrors!,
             detail => detail.Contains("结果 Schema 0 个", StringComparison.Ordinal)
            );
    }

    [Fact]
    public async Task Service_DescribeUnavailable_FallsBackToDts()
    {
        var store = CreateStore
            (
             dtsFiles:
             [
                 new PluginDtsSourceFile("lib/types/contracts.d.ts", SduiDtsFixtures.OpenCodeGo052Contracts)
             ]
            );
        var gateway = new FakeDerivationGateway
        {
            DescribeFailure = new DshFailure(DshFailureCode.Unavailable, "gateway/unavailable")
        };
        var service = new PluginSduiDerivationService(gateway, store);

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.DtsSource, result.Source);
        Assert.NotEmpty(result.Document!.Tabs);
    }

    [Fact]
    public void Deriver_RequiredOpaqueParameter_SkipsEndpointInsteadOfEmptyArgs()
    {
        var contract = new PluginContract
        {
            SchemaVersion = 1,
            Package = PackageName,
            Version = PackageVersion,
            Endpoints =
            [
                new PluginContractEndpoint
                {
                    Namespace = "opencodeGoUsage",
                    Method = "read",
                    Parameters =
                    [
                        new PluginContractParameter
                        {
                            Name = "ref",
                            Wire = "ref",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ],
                    Result = Parse("""{ "type": "object", "properties": { "source": { "type": "string" } } }""")
                }
            ]
        };

        var derivation = PluginSduiDeriver.Derive(contract);

        // 必填参数没有可读 Schema：不生成 autoLoad 源，也不留一个拿空参硬调的假数据源。
        Assert.True(derivation.IsEmpty);
        Assert.Empty(derivation.Document.Sources);
        var tab = Assert.Single(derivation.Document.Tabs);
        Assert.Contains
            (
             tab.Blocks,
             block => block.Type == SduiBlockTypes.StatusBanner && block.Title == "此页数据需要额外参数"
            );
        Assert.Contains
            (
             derivation.NonFatalDiagnostics,
             detail => detail.Contains("缺少可读 Schema", StringComparison.Ordinal)
            );
    }

    [Fact]
    public async Task Service_ManifestDocument_WinsWithoutCallingDescribe()
    {
        var manifest = JsonSerializer.Serialize
            (CreateMinimalDocument(), PluginSduiJsonContext.Default.PluginSduiDocument);
        var store = new PluginSduiStore(_tempDir, new StubPluginOperations { ManifestJson = manifest });
        var gateway = new FakeDerivationGateway { DescribeResult = LoadFixtureDescribe() };
        var service = new PluginSduiDerivationService(gateway, store);

        var result = await service.DeriveAsync(PackageName, PackageVersion);

        Assert.True(result.Found);
        Assert.Equal(PluginSduiStore.ManifestSource, result.Source);
        Assert.Equal(PluginSduiStore.ManifestSource, result.Document!.Source);
        Assert.Equal(0, gateway.DescribeCalls);
    }

    [Fact]
    public async Task Service_InvalidPackage_IsRejectedBeforeAnyCall()
    {
        var gateway = new FakeDerivationGateway();
        var service = new PluginSduiDerivationService(gateway, CreateStore());

        var result = await service.DeriveAsync("../escape", PackageVersion);

        Assert.False(result.Found);
        Assert.Equal(PluginSduiStore.InvalidPackageDiagnostic, result.DiagnosticKey);
        Assert.Equal(0, gateway.DescribeCalls);
    }

    private PluginSduiStore CreateStore
    (
        string? manifestJson = null,
        IReadOnlyList<PluginDtsSourceFile>? dtsFiles = null
    )
    {
        return new PluginSduiStore
            (_tempDir, new StubPluginOperations { ManifestJson = manifestJson, DtsFiles = dtsFiles });
    }

    private static SduiDescribeResult SchemaLessDescribe()
    {
        return new SduiDescribeResult
        {
            SchemaVersion = 1,
            Package = PackageName,
            Version = PackageVersion,
            Services = ["opencodeGoModels", "opencodeGoUsage", "opencodeGoAccounts", "opencodeGoAnalytics"],
            Diagnostics = [],
            Endpoints =
            [
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoModels",
                    Method = "read"
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoModels",
                    Method = "probe",
                    Parameters =
                    [
                        new SduiParameterContract
                        {
                            Name = "input",
                            Wire = "input",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoUsage",
                    Method = "read"
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoUsage",
                    Method = "readAccount",
                    Parameters =
                    [
                        new SduiParameterContract
                        {
                            Name = "ref",
                            Wire = "ref",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoAccounts",
                    Method = "execute",
                    Parameters =
                    [
                        new SduiParameterContract
                        {
                            Name = "command",
                            Wire = "command",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoAnalytics",
                    Method = "read",
                    Parameters =
                    [
                        new SduiParameterContract
                        {
                            Name = "query",
                            Wire = "query",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                },
                new SduiEndpointContract
                {
                    Namespace = "opencodeGoAnalytics",
                    Method = "exportCsv",
                    Parameters =
                    [
                        new SduiParameterContract
                        {
                            Name = "query",
                            Wire = "query",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                }
            ]
        };
    }

    private static PluginContract LoadFixtureContract()
    {
        var describe = LoadFixtureDescribe();
        return PluginContract.FromDescribe(describe, PackageName, PackageVersion);
    }

    private static SduiDescribeResult LoadFixtureDescribe()
    {
        var describe = JsonSerializer.Deserialize
            (
             DescribeFixtureJson,
             PluginSduiJsonContext.Default.SduiDescribeResult
            );
        Assert.NotNull(describe);
        return describe!;
    }

    private static PluginContract Contract(params PluginContractEndpoint[] endpoints)
    {
        return new PluginContract
        {
            SchemaVersion = 1,
            Package = PackageName,
            Version = PackageVersion,
            Endpoints = endpoints
        };
    }

    private static PluginContractEndpoint Endpoint(string namespaceName, string method, string? result)
    {
        return new PluginContractEndpoint
        {
            Namespace = namespaceName,
            Method = method,
            Description = null,
            Parameters = [],
            Result = result is null ? null : Parse(result)
        };
    }

    private static PluginSduiDocument Document
    (
        IReadOnlyList<SduiDataSource> sources,
        IReadOnlyList<SduiActionSpec>? actions = null
    )
    {
        return new PluginSduiDocument
        {
            SchemaVersion = 1,
            PluginPackage = PackageName,
            PluginVersion = PackageVersion,
            Title = PackageName,
            Sources = sources,
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "main",
                    Label = "主面板",
                    Blocks =
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.ListSection,
                            ItemsBind = "sources.usage"
                        }
                    ]
                }
            ],
            Actions = actions ?? []
        };
    }

    private static SduiDataSource RpcSource(string id, string endpoint)
    {
        return new SduiDataSource
        {
            Id = id,
            Kind = SduiDataSourceKinds.Rpc,
            Endpoint = endpoint,
            AutoLoad = true
        };
    }

    private static PluginSduiDocument CreateMinimalDocument()
    {
        return new PluginSduiDocument
        {
            SchemaVersion = 1,
            PluginPackage = PackageName,
            PluginVersion = PackageVersion,
            Title = "Manifest panel",
            Sources = [RpcSource("usage", "openCodeGoUsage/read")],
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "manifest",
                    Label = "清单面板",
                    Blocks =
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.ListSection,
                            ItemsBind = "sources.usage"
                        }
                    ]
                }
            ]
        };
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement EmptyObject()
    {
        return Parse("{}");
    }

    private static string Serialize(PluginSduiDocument document)
    {
        return JsonSerializer.Serialize(document, PluginSduiJsonContext.Default.PluginSduiDocument);
    }

    /// <summary>仅实现本组测试需要的插件操作桥接：可按需返回内置清单。</summary>
    private sealed class StubPluginOperations : IPluginOperations
    {
        public string? ManifestJson { get; init; }

        public IReadOnlyList<PluginDtsSourceFile>? DtsFiles { get; init; }

        public Task<Outcome<string>> ReadLocalSduiManifestAsync(string packageName, CancellationToken ct = default)
        {
            return Task.FromResult
                (
                 ManifestJson is null
                     ? Outcome<string>.Fail(DshFailureCode.Unsupported, "plugins.local_sdui_unavailable")
                     : Outcome<string>.Ok(ManifestJson)
                );
        }

        public Task<Outcome<IReadOnlyList<PluginDtsSourceFile>>> ReadLocalDtsContractsAsync
        (
            string packageName,
            CancellationToken ct = default
        )
        {
            return Task.FromResult
                (
                 DtsFiles is null
                     ? Outcome<IReadOnlyList<PluginDtsSourceFile>>.Fail
                         (
                          DshFailureCode.Unsupported,
                          "plugins.local_dts_unavailable"
                         )
                     : Outcome<IReadOnlyList<PluginDtsSourceFile>>.Ok(DtsFiles)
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

    /// <summary>可控的派生网关桩：固定 describe 结果、按序消费试跑响应并记录实际调用的端点。</summary>
    private sealed class ConcurrencyGateway : DefaultDshGateway
    {
        private int _current;
        private int _max;

        public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(30);

        public int MaxConcurrent => Volatile.Read(ref _max);

        public override async Task<Outcome<JsonElement>> InvokePluginRpcAsync
        (
            string endpoint,
            JsonElement args,
            CancellationToken ct = default
        )
        {
            var current = Interlocked.Increment(ref _current);
            UpdateMax(current);
            try
            {
                await Task.Delay(Delay, ct).ConfigureAwait(false);
                return Outcome<JsonElement>.Ok(Parse("{}"));
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }

        private void UpdateMax(int current)
        {
            while (true)
            {
                var observed = Volatile.Read(ref _max);
                if (current <= observed || Interlocked.CompareExchange(ref _max, current, observed) == observed) return;
            }
        }
    }

    private sealed class FakeDerivationGateway : DefaultDshGateway
    {
        public SduiDescribeResult? DescribeResult { get; init; }

        public DshFailure? DescribeFailure { get; init; }

        public Queue<Outcome<JsonElement>>? RpcResults { get; init; }

        public TimeSpan RpcDelay { get; init; }

        /// <summary>非空时 RPC 调用阻塞到测试释放，用于验证异步探测不挡首帧。</summary>
        public TaskCompletionSource? RpcGate { get; init; }

        public int DescribeCalls { get; private set; }

        public List<string> RpcEndpoints { get; } = [];

        public override Task<Outcome<SduiDescribeResult>> DescribePluginContractAsync
        (
            string packageName,
            CancellationToken ct = default
        )
        {
            DescribeCalls++;
            if (DescribeFailure is { } failure) return Task.FromResult(Outcome<SduiDescribeResult>.Fail(failure));

            return DescribeResult is { } describe
                       ? Task.FromResult(Outcome<SduiDescribeResult>.Ok(describe))
                       : base.DescribePluginContractAsync(packageName, ct);
        }

        public override async Task<Outcome<JsonElement>> InvokePluginRpcAsync
        (
            string endpoint,
            JsonElement args,
            CancellationToken ct = default
        )
        {
            RpcEndpoints.Add(endpoint);
            if (RpcDelay > TimeSpan.Zero) await Task.Delay(RpcDelay, ct).ConfigureAwait(false);

            if (RpcGate is { } gate) await gate.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);

            if (RpcResults is { Count: > 0 } results) return results.Dequeue();

            return Outcome<JsonElement>.Ok(EmptyObject());
        }
    }
}
