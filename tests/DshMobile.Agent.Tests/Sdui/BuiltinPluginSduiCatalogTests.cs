#region

using DshMobile.Agent.Sdui;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     宿主内置 SDUI 文档目录（ADR-0046 / ADR-0048）的托管测试：
///     锁定唯一支持包名、文档可通过静态校验（含 C1–C8 对话槽规则）、版本归一化与实例独立性。
///     本组测试只覆盖托管逻辑，不代表真机验收。
/// </summary>
public sealed class BuiltinPluginSduiCatalogTests
{
    private const string PackageName = "dsh-opencode-go";

    [Fact]
    public void TryCreateDocument_OpenCodeGo_ProducesDocumentPassingFullValidation()
    {
        var document = BuiltinPluginSduiCatalog.TryCreateDocument(PackageName, "0.5.3");

        Assert.NotNull(document);
        var validation = PluginSduiValidator.Validate(document, allowLiveContext: false);
        Assert.True(validation.IsValid, string.Join(" | ", validation.Errors));

        Assert.Equal(PluginSduiValidator.CurrentSchemaVersion, document.SchemaVersion);
        Assert.Equal(PackageName, document.PluginPackage);
        Assert.Equal("0.5.3", document.PluginVersion);
        Assert.Equal(BuiltinPluginSduiCatalog.BuiltinSource, document.Source);

        // 页签 ID 必须与 runtime-bundle/plugins/dshmobile-sdui-adapters 对齐。
        Assert.Equal(["usage", "models"], document.Tabs.Select(tab => tab.Id));

        Assert.Collection
            (document.Sources,
             source => Assert.Equal("opencodeGoUsage/read", source.Endpoint),
             source => Assert.Equal("opencodeGoModels/read", source.Endpoint));

        Assert.NotNull(document.ChatSlots);
        Assert.Equal(2, document.ChatSlots!.StatusPills.Count);
        Assert.Equal(2, document.ChatSlots.ComposerActions.Count);
        Assert.Empty(document.ChatSlots.ToolRenderers);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("opencode-go")]
    [InlineData("dsh-opencode")]
    [InlineData("DSH-opencode-go")]
    [InlineData("@dshmobile/sdui-adapters")]
    public void TryCreateDocument_UnknownPackage_ReturnsNull(string? packageName)
    {
        Assert.Null(BuiltinPluginSduiCatalog.TryCreateDocument(packageName));
    }

    [Fact]
    public void TryCreateDocument_TrimsPackageNameBeforeComparison()
    {
        var document = BuiltinPluginSduiCatalog.TryCreateDocument("  dsh-opencode-go  ");

        Assert.NotNull(document);
        Assert.Equal(PackageName, document.PluginPackage);
    }

    [Theory]
    [InlineData(null, "0.0.0")]
    [InlineData("", "0.0.0")]
    [InlineData("   ", "0.0.0")]
    [InlineData("0.5.3", "0.5.3")]
    [InlineData("  0.5.3  ", "0.5.3")]
    public void TryCreateDocument_NormalizesPluginVersion(string? pluginVersion, string expected)
    {
        var document = BuiltinPluginSduiCatalog.TryCreateDocument(PackageName, pluginVersion);

        Assert.NotNull(document);
        Assert.Equal(expected, document.PluginVersion);
    }

    [Fact]
    public void TryCreateDocument_QuotaBarsCarryLabelAndDoNotMisuseTitle()
    {
        var document = BuiltinPluginSduiCatalog.TryCreateDocument(PackageName, "0.5.3");

        Assert.NotNull(document);
        var quotaBars = document.Tabs
                                .SelectMany(tab => tab.Blocks)
                                .Where(block => string.Equals(block.Type, SduiBlockTypes.QuotaBar, StringComparison.Ordinal))
                                .ToList();

        // 内置用量页签固定 3 条额度进度条；数量变化必须同步更新本断言。
        Assert.Equal(3, quotaBars.Count);

        // PluginSduiViewModel.BuildQuotaBar 只读 block.Label，Title 不参与进度条渲染：
        // 标题写错字段不会编译失败，只会在界面上静默变成空标题。
        Assert.All
            (quotaBars,
             block =>
             {
                 Assert.False(string.IsNullOrWhiteSpace(block.Label));
                 Assert.True(string.IsNullOrEmpty(block.Title));
             });

        Assert.Equal(["滚动窗口", "本周额度", "本月额度"], quotaBars.Select(block => block.Label ?? string.Empty));
    }

    [Fact]
    public void TryCreateDocument_ReturnsIndependentInstances()
    {
        var first = BuiltinPluginSduiCatalog.TryCreateDocument(PackageName, "0.5.3");
        var second = BuiltinPluginSduiCatalog.TryCreateDocument(PackageName, "0.5.3");

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotSame(first, second);
        Assert.NotSame(first.Sources, second.Sources);
        Assert.NotSame(first.Tabs, second.Tabs);
        Assert.NotSame(first.ChatSlots, second.ChatSlots);
        Assert.NotSame(first.ChatSlots!.StatusPills, second.ChatSlots!.StatusPills);
        Assert.NotSame(first.ChatSlots.ComposerActions, second.ChatSlots.ComposerActions);
    }
}
