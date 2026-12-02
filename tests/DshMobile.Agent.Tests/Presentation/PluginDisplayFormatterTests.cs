#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Presentation;

#endregion

namespace DshMobile.Agent.Tests.Presentation;

public sealed class PluginDisplayFormatterTests
{
    [Fact]
    public void Format_ExtractsShortTitle_PreservesDescription_DeduplicatesMeta()
    {
        var entry = new PluginEntryView
            (
             "hmr",
             "@deepseek-ai/dsh-hmr",
             "@deepseek-ai/dsh-hmr",
             "热重载服务（开发期自动重启）",
             "1.2.3",
             true,
             "active",
             null,
             false,
             true,
             true,
             false,
             false
            );

        var formatted = PluginDisplayFormatter.Format(entry);
        Assert.Equal("dsh-hmr", formatted.ShortTitle);
        Assert.Equal("热重载服务（开发期自动重启）", formatted.Description);
        Assert.Equal("@deepseek-ai/dsh-hmr", formatted.Meta);
    }

    [Fact]
    public void Format_HidesRedundantDescriptionAndSubpathDuplicates()
    {
        var subEntry = new PluginEntryView
            (
             "custom-ui",
             "@example/plugin/client",
             "@example/plugin",
             "@example/plugin/client",
             null,
             false,
             "inactive",
             null,
             true,
             true,
             false,
             true,
             true
            );

        var formatted = PluginDisplayFormatter.Format(subEntry);
        Assert.Equal("plugin/client", formatted.ShortTitle);
        Assert.Null(formatted.Description);
        Assert.Equal("@example/plugin/client", formatted.Meta);
    }

    [Fact]
    public void FormatCatalog_ExtractsShortTitle_VersionMeta_AndOptionalDescription()
    {
        var catalogEntry = new PluginCatalogEntryView
            (
             "@deepseek-ai/dsh-timer",
             "1.4.0",
             "  定时提醒与延时触发  ",
             ["timer"],
             "deepseek",
             1_700_000_000_000,
             "https://www.npmjs.com/package/@deepseek-ai/dsh-timer",
             true,
             false,
             null,
             "@deepseek-ai/dsh-timer@1.4.0"
            );

        var formatted = PluginDisplayFormatter.FormatCatalog(catalogEntry);
        Assert.Equal("dsh-timer", formatted.ShortTitle);
        Assert.Equal("定时提醒与延时触发", formatted.Description);
        Assert.Equal("@deepseek-ai/dsh-timer · v1.4.0", formatted.Meta);
    }
}
