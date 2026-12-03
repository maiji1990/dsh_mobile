#region

using DshMobile.Agent.Sdui;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>ADR-0043：`autoLoad=false` 手动源与 `open_form.submitSource` 的校验规则。</summary>
public sealed class PluginSduiOnDemandValidatorTests
{
    [Fact]
    public void ValidOnDemandDocument_Passes()
    {
        var document = BuildDocument();
        var result = PluginSduiValidator.Validate(document);
        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    [Fact]
    public void LegacySubmitActionForm_StillPasses()
    {
        var document = BuildDocument
            (
             actions:
             [
                 new SduiActionSpec
                 {
                     Id = "run",
                     Kind = SduiActionKinds.Rpc,
                     Endpoint = "ns/run",
                     PayloadTemplate = Json("""{"value":{"$bind":"form.value"}}""")
                 },
                 new SduiActionSpec
                 {
                     Id = "runForm",
                     Kind = SduiActionKinds.OpenForm,
                     Title = "Run",
                     SubmitAction = "run",
                     Fields = [Field("value")]
                 }
             ],
             sources: [AutoSource("models", "ns/models")]
            );

        var result = PluginSduiValidator.Validate(document);
        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    [Fact]
    public void SubmitActionAndSubmitSource_Together_Fails()
    {
        var document = BuildDocument(actions: [QueryForm("run")]);
        Assert.Contains
            (PluginSduiValidator.Validate(document).Errors, error => error.Contains("必须且只能", StringComparison.Ordinal));
    }

    [Fact]
    public void MissingSubmitTarget_Fails()
    {
        var document = BuildDocument(actions: [QueryForm(null, null)]);
        Assert.Contains
            (PluginSduiValidator.Validate(document).Errors, error => error.Contains("必须且只能", StringComparison.Ordinal));
    }

    [Fact]
    public void SubmitSourceToAutoLoadSource_Fails()
    {
        var document = BuildDocument(actions: [QueryForm(submitSource: "models")]);
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("autoLoad=false", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void SubmitSourceToSettingsSource_Fails()
    {
        var document = BuildDocument
            (
             [
                 AutoSource("models", "ns/models"),
                 new SduiDataSource { Id = "prefs", Kind = SduiDataSourceKinds.Settings, Namespace = "ns" }
             ],
             [QueryForm(submitSource: "prefs")]
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("autoLoad=false", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void MissingFormFieldForTemplateBind_Fails()
    {
        var document = BuildDocument
            (
             manualArgs: """{"ref":{"$bind":"form.ref"},"extra":{"$bind":"form.missing"}}"""
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("未声明参数 missing", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void SelectDefaultOutsideOptions_Fails()
    {
        var document = BuildDocument
            (
             actions:
             [
                 QueryForm
                     (
                      fields:
                      [
                          new SduiFormField
                          {
                              Key = "ref",
                              Label = "Ref",
                              Type = SduiFormFieldTypes.Select,
                              Required = true,
                              Options = [new SduiOptionItem { Value = "a", Label = "A" }],
                              DefaultValue = "b"
                          }
                      ]
                     )
             ]
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("必须命中 options", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void SecretFieldWithoutPasswordType_Fails()
    {
        var document = BuildDocument
            (
             actions:
             [
                 QueryForm
                     (
                      fields:
                      [
                          new SduiFormField
                              { Key = "apiToken", Label = "Token", Type = SduiFormFieldTypes.Text, Required = true }
                      ]
                     )
             ]
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("password/secret_input", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void PasswordFieldWithDefault_Fails()
    {
        var document = BuildDocument
            (
             actions:
             [
                 QueryForm
                     (
                      fields:
                      [
                          new SduiFormField
                          {
                              Key = "apiToken",
                              Label = "Token",
                              Type = SduiFormFieldTypes.Password,
                              Required = true,
                              DefaultValue = "seed"
                          }
                      ]
                     )
             ]
            );
        Assert.Contains
            (PluginSduiValidator.Validate(document).Errors, error => error.Contains("禁止默认值", StringComparison.Ordinal));
    }

    [Fact]
    public void OrphanManualSource_Fails()
    {
        var document = BuildDocument(actions: []);
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("没有任何 open_form.submitSource", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void AutoLoadSourceBindingManualSource_Fails()
    {
        var document = BuildDocument
            (
             [
                 AutoSource("models", "ns/models", """{"ref":{"$bind":"sources.q.plan"}}"""),
                 ManualSource()
             ]
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("不能引用手动数据源", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void SubmitSourceWithoutResultBindingInSameTab_Fails()
    {
        var document = BuildDocument
            (
             tabs:
             [
                 new SduiTabSpec
                 {
                     Id = "main",
                     Label = "Main",
                     Blocks =
                     [
                         new SduiBlockSpec
                         {
                             Type = SduiBlockTypes.ActionBar,
                             Actions = [new SduiButtonItem { Label = "查询", ActionId = "query" }]
                         }
                     ]
                 }
             ]
            );
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors, error => error.Contains("没有在同一页签", StringComparison.Ordinal)
            );
    }

    [Fact]
    public void ManualSourceWithRefreshInterval_Fails()
    {
        var document = BuildDocument(manualRefresh: 30);
        Assert.Contains
            (
             PluginSduiValidator.Validate(document).Errors,
             error => error.Contains("不能设置 refreshIntervalSec", StringComparison.Ordinal)
            );
    }

    private static PluginSduiDocument BuildDocument
    (
        IReadOnlyList<SduiDataSource>? sources = null,
        IReadOnlyList<SduiActionSpec>? actions = null,
        IReadOnlyList<SduiTabSpec>? tabs = null,
        string manualArgs = """{"ref":{"$bind":"form.ref"}}""",
        int? manualRefresh = null
    )
    {
        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = "dsh-opencode-go",
            PluginVersion = "1.0.0",
            Title = "On-demand",
            Sources = sources ??
                      [
                          AutoSource("models", "ns/models"),
                          ManualSource(manualArgs, manualRefresh)
                      ],
            Actions = actions ?? [QueryForm()],
            Tabs = tabs ??
                   [
                       new SduiTabSpec
                       {
                           Id = "main",
                           Label = "Main",
                           Blocks =
                           [
                               new SduiBlockSpec
                               {
                                   Type = SduiBlockTypes.ActionBar,
                                   Actions = [new SduiButtonItem { Label = "查询", ActionId = "query" }]
                               },
                               new SduiBlockSpec
                               {
                                   Type = SduiBlockTypes.KeyValueList,
                                   Items = [new SduiMetricOrKvItem { Label = "套餐", ValueBind = "sources.q.plan" }]
                               }
                           ]
                       }
                   ]
        };
    }

    private static SduiDataSource AutoSource(string id, string endpoint, string? args = null)
    {
        return new SduiDataSource
        {
            Id = id,
            Kind = SduiDataSourceKinds.Rpc,
            Endpoint = endpoint,
            ArgsTemplate = args is null ? null : Json(args),
            AutoLoad = true
        };
    }

    private static SduiDataSource ManualSource
    (
        string args = """{"ref":{"$bind":"form.ref"}}""",
        int? refresh = null
    )
    {
        return new SduiDataSource
        {
            Id = "q",
            Kind = SduiDataSourceKinds.Rpc,
            Endpoint = "ns/q",
            ArgsTemplate = Json(args),
            AutoLoad = false,
            RefreshIntervalSec = refresh
        };
    }

    private static SduiActionSpec QueryForm
    (
        string? submitAction = null,
        string? submitSource = "q",
        IReadOnlyList<SduiFormField>? fields = null
    )
    {
        return new SduiActionSpec
        {
            Id = "query",
            Kind = SduiActionKinds.OpenForm,
            Title = "查询",
            SubmitAction = submitAction,
            SubmitSource = submitSource,
            Fields = fields ?? [Field("ref")]
        };
    }

    private static SduiFormField Field(string key)
    {
        return new SduiFormField
        {
            Key = key,
            Label = key,
            Type = SduiFormFieldTypes.Text,
            Required = true
        };
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
