namespace DshMobile.Agent.Sdui;

/// <summary>
///     宿主内置的只读 SDUI 文档目录（ADR-0046 / ADR-0048）：
///     当宿主已知插件既没有可用的包内 <c>dshmobile.sdui.json</c> 也没有可读缓存时，
///     提供一份最小的内存文档，让对话页插件槽仍能展示只读状态胶囊与面板入口。
///     这里的文档只在内存中使用，绝不写入 <c>sdui-cache/</c>，也不冒充插件作者的真实声明。
/// </summary>
public static class BuiltinPluginSduiCatalog
{
    /// <summary>内置文档来源标记；仅用于界面展示与诊断，不会落盘。</summary>
    public const string BuiltinSource = "builtin";

    /// <summary>唯一支持内置回退的 npm 包名。</summary>
    private const string OpenCodeGoPackage = "dsh-opencode-go";

    /// <summary>用量数据源 ID，供胶囊与页签绑定复用。</summary>
    private const string UsageSourceId = "usage";

    /// <summary>模型数据源 ID。</summary>
    private const string ModelsSourceId = "models";

    /// <summary>
    ///     为宿主已知的插件构造一份全新的只读 SDUI 文档；未知包名、空包名或大小写不匹配时返回 <see langword="null" />。
    ///     每次调用都返回独立实例，调用方可把它当作一次性快照安全使用。
    /// </summary>
    /// <param name="packageName">目标 npm 包名，会先去除首尾空白再按序数比较。</param>
    /// <param name="pluginVersion">插件版本；为空时使用 <c>0.0.0</c> 占位，避免伪造真实版本。</param>
    public static PluginSduiDocument? TryCreateDocument(string? packageName, string? pluginVersion = null)
    {
        var normalizedPackage = packageName?.Trim();
        if (!string.Equals(normalizedPackage, OpenCodeGoPackage, StringComparison.Ordinal)) return null;

        var version = string.IsNullOrWhiteSpace(pluginVersion) ? "0.0.0" : pluginVersion.Trim();

        return new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = OpenCodeGoPackage,
            PluginVersion = version,
            Title = "OpenCode Go",
            Source = BuiltinSource,
            Sources =
            [
                new SduiDataSource
                {
                    Id = UsageSourceId,
                    Kind = SduiDataSourceKinds.Rpc,
                    Endpoint = "opencodeGoUsage/read",
                    AutoLoad = true
                },
                new SduiDataSource
                {
                    Id = ModelsSourceId,
                    Kind = SduiDataSourceKinds.Rpc,
                    Endpoint = "opencodeGoModels/read",
                    AutoLoad = true
                }
            ],
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = UsageSourceId,
                    Label = "用量",
                    Blocks =
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.MetricGrid,
                            Title = "用量概览",
                            Items =
                            [
                                PercentItem("滚动窗口使用率", "sources.usage.rolling.percent"),
                                PercentItem("本周额度使用率", "sources.usage.weekly.percent"),
                                PercentItem("本月额度使用率", "sources.usage.monthly.percent")
                            ]
                        },
                        QuotaBar("滚动窗口", "rolling"),
                        QuotaBar("本周额度", "weekly"),
                        QuotaBar("本月额度", "monthly"),
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.KeyValueList,
                            Title = "用量来源",
                            Items =
                            [
                                new SduiMetricOrKvItem
                                {
                                    Label = "数据来源",
                                    ValueBind = "sources.usage.source"
                                }
                            ]
                        }
                    ]
                },
                new SduiTabSpec
                {
                    Id = ModelsSourceId,
                    Label = "模型",
                    Blocks =
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.ListSection,
                            Title = "模型",
                            ItemsBind = "sources.models.models",
                            ItemTitleBind = "item.id",
                            ItemSubtitleBind = "item.name",
                            ItemBadgeBind = "item.source",
                            EmptyText = "暂无可展示模型"
                        }
                    ]
                }
            ],
            ChatSlots = new SduiChatSlotsSpec
            {
                StatusPills =
                [
                    PercentPill("滚动额度", "sources.usage.rolling.percent", UsageSourceId),
                    PercentPill("本周额度", "sources.usage.weekly.percent", UsageSourceId)
                ],
                ComposerActions =
                [
                    new SduiChatComposerActionSpec
                    {
                        Id = "open-usage",
                        Label = "OpenCode 用量",
                        Kind = SduiChatComposerActionKinds.OpenPanel,
                        TabId = UsageSourceId
                    },
                    new SduiChatComposerActionSpec
                    {
                        Id = "open-models",
                        Label = "OpenCode 模型",
                        Kind = SduiChatComposerActionKinds.OpenPanel,
                        TabId = ModelsSourceId
                    }
                ]
            }
        };
    }

    /// <summary>构造百分比指标项：数字格式 + <c>%</c> 单位。</summary>
    private static SduiMetricOrKvItem PercentItem(string label, string valueBind)
    {
        return new SduiMetricOrKvItem
        {
            Label = label,
            ValueBind = valueBind,
            Format = SduiValueFormats.Number,
            Unit = "%"
        };
    }

    /// <summary>
    ///     构造一个额度进度条：标签、百分比、状态文本与重置时间都绑定到同一数据源分组。
    ///     标题必须写在 <see cref="SduiBlockSpec.Label" />——<c>PluginSduiViewModel.BuildQuotaBar</c> 只读它，
    ///     写到 <see cref="SduiBlockSpec.Title" /> 会被静默忽略。
    /// </summary>
    private static SduiBlockSpec QuotaBar(string label, string period)
    {
        return new SduiBlockSpec
        {
            Type = SduiBlockTypes.QuotaBar,
            Label = label,
            PercentBind = $"sources.usage.{period}.percent",
            StatusBind = $"sources.usage.{period}.status",
            ResetAtBind = $"sources.usage.{period}.resetsAt"
        };
    }

    /// <summary>构造状态胶囊：只读百分比，默认 120 秒冷却，点击直达用量页签。</summary>
    private static SduiChatStatusPillSpec PercentPill(string label, string valueBind, string tabId)
    {
        return new SduiChatStatusPillSpec
        {
            Label = label,
            ValueBind = valueBind,
            Format = SduiValueFormats.Number,
            Unit = "%",
            Tone = SduiChatPillTones.Info,
            RefreshIntervalSec = 120,
            TabId = tabId
        };
    }
}
