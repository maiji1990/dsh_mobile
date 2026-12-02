#region

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     派生结果：<see cref="IsEmpty" /> 表示契约可读但没有可展示端点；<see cref="ValidationErrors" /> 为校验器给出的可展示原因。
///     派生器绝不伪造数据：为空或未过校验时调用方必须失败关闭（ADR-0038 决策 3/6）。
/// </summary>
public sealed record SduiDerivationResult
(
    bool IsEmpty,
    PluginSduiDocument Document,
    IReadOnlyList<string> ValidationErrors,
    IReadOnlyList<string>? Diagnostics = null
)
{
    /// <summary>非空且通过 <see cref="PluginSduiValidator" /> 时为真。</summary>
    public bool IsValid => !IsEmpty && ValidationErrors.Count == 0;

    /// <summary>非致命诊断：被跳过的端点与原因（不含插件内容，可展示）。</summary>
    public IReadOnlyList<string> NonFatalDiagnostics => Diagnostics ?? [];
}

/// <summary>
///     契约派生器（ADR-0038 B3）：把 <see cref="PluginContract" /> 确定性地映射为 SDUI v1 文档。
///     <para>
///         纯函数、无网络、无模型：同一输入永远得到同一输出。规则按 ADR-0038 决策 3 固定：
///         namespace→tab（≤8）、只读动词→sources(autoLoad)、变更动词→action_bar+confirm、对象标量→key_value_list、
///         数值且名称含 percent/quota/limit/usage→quota_bar、数组→list_section、输入对象→open_form、
///         字段名含 key/token/secret/password→password、required+enum→select+首项默认值、
///         数值/时间/cents 命名→format；settingsNamespace 非空时挂 settings 数据源与 settings_bridge。
///     </para>
///     <para>未知动词、无法安全写进绑定路径的字段、缺失的 JSON Schema 一律跳过，绝不猜造。</para>
/// </summary>
public static class PluginSduiDeriver
{
    /// <summary>
    ///     派生规则版本；规则变更时递增，供缓存失效与黄金向量核对。
    ///     v2（2026-11-29）：只读端点按「入参可确定性合成」分级，含无默认值必填参数的端点不再自动加载。
    ///     v3（2026-11-30）：Tier 2 端点生成「手动源 + 查询表单 + 结果区块」。
    /// </summary>
    public const int DeriverVersion = 3;

    private const int MaxKeyValueItems = 8;
    private const int MaxQuotaBarsPerEndpoint = 3;
    private const int MaxListSectionsPerEndpoint = 2;
    private const int MaxFormFields = 12;
    private const int MaxTitleLength = 80;
    private const int MaxFieldLabelLength = 40;
    private const int MaxPlaceholderLength = 60;
    private const int MaxConfirmMessageLength = 120;

    private static readonly string[] ReadOnlyVerbs = ["list", "get", "read", "probe", "info", "describe", "status"];
    private static readonly string[] MutatingVerbs = ["add", "create", "set", "update", "delete", "remove"];
    private static readonly string[] SecretNameHints = ["key", "token", "secret", "password"];
    private static readonly string[] PercentNameHints = ["percent", "quota", "limit", "usage"];
    private static readonly string[] TitlePropertyCandidates = ["label", "name", "title", "id"];
    private static readonly string[] SubtitlePropertyCandidates = ["description", "summary", "subtitle", "detail"];
    private static readonly string[] BadgePropertyCandidates = ["status", "state", "health", "tone"];
    private static readonly string[] ProgressPropertyCandidates = ["percent", "progress"];

    private static readonly string[] ResetPropertyCandidates =
        ["resetat", "resetsat", "reset_at", "resets_at", "reset"];

    /// <summary>
    ///     派生并校验整份文档。返回的文档即使校验失败也会带上全部可展示错误，调用方据此 fail-closed。
    /// </summary>
    /// <param name="contract">契约输入。</param>
    /// <param name="settingsNamespace">插件官方配置命名空间；非空时挂载 settings 数据源与 settings_bridge。</param>
    public static SduiDerivationResult Derive(PluginContract? contract, string? settingsNamespace = null)
    {
        var builder = new Builder();
        if (contract is null || string.IsNullOrWhiteSpace(contract.Package))
            return Finish(contract, builder, settingsNamespace);

        foreach (var group in contract.Endpoints
                                      .Where(endpoint => endpoint is not null)
                                      .GroupBy(endpoint => endpoint.Namespace, StringComparer.Ordinal))
        {
            if (builder.Tabs.Count >= PluginSduiValidator.MaxTabs) break;

            var readEndpoints = group.Where(endpoint => IsReadOnlyVerb(endpoint.Method)).ToArray();
            var mutatingEndpoints = group.Where(endpoint => IsMutatingVerb(endpoint.Method)).ToArray();
            if (readEndpoints.Length == 0 && mutatingEndpoints.Length == 0)
                // 动词既不是只读也不是变更：不猜它的语义，直接跳过。
                continue;

            var blocks = new List<SduiBlockSpec>();
            var tabSourceIds = new List<string>();
            var skippedFields = new List<string>();
            var bannerText = readEndpoints
                            .Select(endpoint => endpoint.Description)
                            .FirstOrDefault(description => !string.IsNullOrWhiteSpace(description))
                          ?? mutatingEndpoints
                            .Select(endpoint => endpoint.Description)
                            .FirstOrDefault(description => !string.IsNullOrWhiteSpace(description));
            if (!string.IsNullOrWhiteSpace(bannerText))
                builder.TryAddBlock
                    (
                     blocks, new SduiBlockSpec
                     {
                         Type = SduiBlockTypes.StatusBanner,
                         Tone = "info",
                         Title = Shorten(bannerText, MaxTitleLength)
                     }
                    );

            foreach (var endpoint in readEndpoints)
                AddReadEndpoint(builder, endpoint, blocks, tabSourceIds, skippedFields);

            foreach (var endpoint in mutatingEndpoints) AddMutatingEndpoint(builder, endpoint, blocks, tabSourceIds);

            // 该 namespace 只有需要参数的只读端点：保留一页说明，而不是让 Tab 静默消失。
            if (skippedFields.Count > 0 && tabSourceIds.Count == 0)
                builder.TryAddBlock
                    (
                     blocks, new SduiBlockSpec
                     {
                         Type = SduiBlockTypes.StatusBanner,
                         Tone = "info",
                         Title = "此页数据需要额外参数",
                         Subtitle = Shorten
                             (
                              string.Concat
                                  (
                                   "需要：",
                                   string.Join("、", skippedFields.Distinct(StringComparer.Ordinal)),
                                   "；当前版本暂不支持按需查询。"
                                  ),
                              240
                             )
                     }
                    );

            if (blocks.Count == 0)
                // 契约存在但没有任何可安全展示的区块：整页空面板没有意义。
                continue;

            var tabId = builder.NextTabId(group.Key);
            builder.Tabs.Add
                (
                 new SduiTabSpec
                 {
                     Id = tabId,
                     Label = Shorten(group.Key, MaxTitleLength),
                     Blocks = blocks
                 }
                );
            builder.BlockCount += blocks.Count;
        }

        return Finish(contract, builder, settingsNamespace);
    }

    private static SduiDerivationResult Finish(PluginContract? contract, Builder builder, string? settingsNamespace)
    {
        var packageName = contract?.Package?.Trim() ?? string.Empty;
        var version = contract?.Version?.Trim() ?? string.Empty;

        // settings 仅在已有可展示端点时挂载：没有端点的插件应如实 derive_empty，而不是造一个纯设置页。
        if (!string.IsNullOrWhiteSpace(settingsNamespace) &&
            builder.Tabs.Count > 0 &&
            builder.Sources.Count < PluginSduiValidator.MaxSources)
        {
            var namespaceValue = settingsNamespace.Trim();
            var settingsId = builder.NextSourceId("settings");
            builder.Sources.Add
                (
                 new SduiDataSource
                 {
                     Id = settingsId,
                     Kind = SduiDataSourceKinds.Settings,
                     Namespace = namespaceValue,
                     AutoLoad = true
                 }
                );

            var firstTab = builder.Tabs[0];
            var blocks = firstTab.Blocks.ToList();
            if (builder.BlockCount < PluginSduiValidator.MaxBlocksPerDocument)
            {
                blocks.Add
                    (
                     new SduiBlockSpec
                     {
                         Type = SduiBlockTypes.SettingsBridge,
                         Title = "配置",
                         Namespace = namespaceValue
                     }
                    );
                builder.BlockCount++;
            }

            builder.Tabs[0] = new SduiTabSpec
            {
                Id = firstTab.Id,
                Label = firstTab.Label,
                Blocks = blocks
            };
        }

        var document = new PluginSduiDocument
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = packageName,
            PluginVersion = version,
            Title = packageName,
            SettingsNamespace = string.IsNullOrWhiteSpace(settingsNamespace) ? null : settingsNamespace.Trim(),
            Sources = builder.Sources,
            Tabs = builder.Tabs,
            Actions = builder.Actions
        };

        var diagnostics = builder.Diagnostics.Count == 0 ? null : builder.Diagnostics.ToArray();
        // 只剩说明横幅、没有任何可展示数据或动作时，按空面板处理（避免落一份“什么都看不到”的缓存）。
        var hasContentBlock = builder.Tabs.Any
            (tab => tab.Blocks.Any(block => block.Type != SduiBlockTypes.StatusBanner));
        var isEmpty = builder.Tabs.Count == 0 || !hasContentBlock;
        if (isEmpty) return new SduiDerivationResult(true, document, [], diagnostics);

        var validation = PluginSduiValidator.Validate(document);
        return new SduiDerivationResult(false, document, validation.Errors, diagnostics);
    }

    /// <summary>只读动词：只允许作为自动加载的 sources。</summary>
    internal static bool IsReadOnlyVerb(string? method)
    {
        return StartsWithAny(method, ReadOnlyVerbs);
    }

    /// <summary>变更动词：只允许作为 action_bar 动作。</summary>
    internal static bool IsMutatingVerb(string? method)
    {
        return StartsWithAny(method, MutatingVerbs);
    }

    private static bool StartsWithAny(string? method, string[] verbs)
    {
        if (string.IsNullOrWhiteSpace(method)) return false;

        foreach (var verb in verbs)
        {
            if (!method.StartsWith(verb, StringComparison.OrdinalIgnoreCase)) continue;

            // 只在 camelCase/_/- 边界上算命中：避免 statusUpdate 被当成只读、settle 被当成 set。
            if (method.Length == verb.Length) return true;

            var next = method[verb.Length];
            if (char.IsUpper(next) || next is '_' or '-') return true;
        }

        return false;
    }

    private static void AddReadEndpoint
    (
        Builder builder,
        PluginContractEndpoint endpoint,
        List<SduiBlockSpec> blocks,
        List<string> tabSourceIds,
        List<string> skippedFields
    )
    {
        if (builder.Sources.Count >= PluginSduiValidator.MaxSources) return;

        var classification = ClassifyReadEndpoint(endpoint);
        if (classification.Tier == ReadEndpointTier.AutoLoadable)
        {
            AddAutoReadEndpoint(builder, endpoint, blocks, tabSourceIds, classification);
            return;
        }

        string? reason = null;
        if (classification.Tier == ReadEndpointTier.OnDemand &&
            TryAddOnDemandEndpoint(builder, endpoint, blocks, out reason))
            return;

        var fields = string.Join("、", classification.MissingFields);
        skippedFields.AddRange(classification.MissingFields);
        builder.Diagnostics.Add
            (
             string.Concat
                 (
                  endpoint.Endpoint,
                  " 已跳过：必填参数 ",
                  fields,
                  " ",
                  reason ?? (classification.Tier == ReadEndpointTier.Unsatisfiable
                                 ? "缺少可读 Schema"
                                 : "没有默认值且无法用表单表达"),
                  "。"
                 )
            );
    }

    private static void AddAutoReadEndpoint
    (
        Builder builder,
        PluginContractEndpoint endpoint,
        List<SduiBlockSpec> blocks,
        List<string> tabSourceIds,
        ReadEndpointClassification classification
    )
    {
        var sourceId = builder.NextSourceId(string.Concat(endpoint.Namespace, "_", endpoint.Method));
        builder.Sources.Add
            (
             new SduiDataSource
             {
                 Id = sourceId,
                 Kind = SduiDataSourceKinds.Rpc,
                 Endpoint = endpoint.Endpoint,
                 ArgsTemplate = classification.Payload,
                 AutoLoad = true
             }
            );
        tabSourceIds.Add(sourceId);
        AppendResultBlocks(builder, blocks, endpoint, sourceId);
    }

    /// <summary>
    ///     Tier 2：生成「手动源 + 查询表单 + 结果区块」三件套。配额不足时整端点原子跳过，
    ///     绝不留下有源无表单或有表单无结果块的半残文档；返回 false 时 reason 说明原因。
    /// </summary>
    private static bool TryAddOnDemandEndpoint
    (
        Builder builder,
        PluginContractEndpoint endpoint,
        List<SduiBlockSpec> blocks,
        out string? reason
    )
    {
        reason = null;
        if (builder.Actions.Count >= PluginSduiValidator.MaxActions)
        {
            reason = "动作配额不足";
            return false;
        }

        if (!TryBuildOnDemandPlan(endpoint, out var plan, out reason) || plan is null) return false;

        var sourceId = builder.NextSourceId(string.Concat(endpoint.Namespace, "_", endpoint.Method));
        var resultBlocks = BuildResultBlocks(endpoint, sourceId);
        if (resultBlocks.Count == 0)
        {
            reason = "结果契约不可读，无法展示查询结果";
            return false;
        }

        if (builder.BlockCount + blocks.Count + 1 + resultBlocks.Count >
            PluginSduiValidator.MaxBlocksPerDocument)
        {
            reason = "区块配额不足";
            return false;
        }

        builder.Sources.Add
            (
             new SduiDataSource
             {
                 Id = sourceId,
                 Kind = SduiDataSourceKinds.Rpc,
                 Endpoint = endpoint.Endpoint,
                 ArgsTemplate = plan.ArgsTemplate,
                 AutoLoad = false
             }
            );

        var formId = builder.NextActionId(string.Concat(endpoint.Namespace, "_", endpoint.Method, "_query"));
        builder.Actions.Add
            (
             new SduiActionSpec
             {
                 Id = formId,
                 Kind = SduiActionKinds.OpenForm,
                 Title = TitleOrNull(endpoint.Description) ?? LabelFor(endpoint),
                 Fields = plan.Fields,
                 SubmitSource = sourceId
             }
            );

        builder.TryAddBlock
            (
             blocks, new SduiBlockSpec
             {
                 Type = SduiBlockTypes.ActionBar,
                 Title = TitleOrNull(endpoint.Description),
                 Actions =
                 [
                     new SduiButtonItem
                     {
                         Label = string.Concat("查询 ", LabelFor(endpoint)),
                         Style = "primary",
                         ActionId = formId
                     }
                 ]
             }
            );
        foreach (var block in resultBlocks) builder.TryAddBlock(blocks, block);

        return true;
    }

    /// <summary>Tier 2 的表单与参数模板：只覆盖顶层标量或单层对象里的必填标量，其余一律不猜。</summary>
    private static bool TryBuildOnDemandPlan
    (
        PluginContractEndpoint endpoint,
        out OnDemandPlan? plan,
        out string? reason
    )
    {
        plan = null;
        reason = null;
        var fields = new List<SduiFormField>();
        var usedKeys = new HashSet<string>(StringComparer.Ordinal);
        var args = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var parameter in endpoint.Parameters)
        {
            if (parameter.Source != SduiParameterSources.Json || !parameter.Required) continue;

            if (parameter.Opaque || parameter.JsonSchema is not { ValueKind: JsonValueKind.Object } schema)
            {
                reason = string.Concat(parameter.Wire, " 缺少可读 Schema");
                return false;
            }

            if (!IsSafeWireName(parameter.Wire))
            {
                reason = "参数名不是安全的 wire 字段";
                return false;
            }

            var type = SchemaType(schema);
            if (type is "string" or "number" or "integer" or "boolean")
            {
                var key = UniqueFieldKey(parameter.Wire!, usedKeys);
                if (!TryBuildOnDemandField(key, schema, out var field, out reason) || field is null) return false;

                fields.Add(field);
                args[parameter.Wire!] = BuildFormBind(key, schema, field.IsSecret);
                continue;
            }

            if (type != "object")
            {
                reason = string.Concat(parameter.Wire, " 不是可表单化的标量");
                return false;
            }

            var requiredNames = ReadRequiredNames(schema);
            if (requiredNames.Count == 0)
            {
                reason = string.Concat(parameter.Wire, " 没有可填写的必填属性");
                return false;
            }

            var nested = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var name in requiredNames)
            {
                if (!IsSafePropertyName(name) ||
                    FindPropertySchema(schema, name) is not { } propertySchema)
                {
                    reason = string.Concat(parameter.Wire, ".", name, " 缺少可读 Schema");
                    return false;
                }

                if (SchemaType(propertySchema) is not ("string" or "number" or "integer" or "boolean"))
                {
                    reason = string.Concat(parameter.Wire, ".", name, " 无法用表单表达");
                    return false;
                }

                var key = UniqueFieldKey(name, usedKeys);
                if (!TryBuildOnDemandField(key, propertySchema, out var field, out reason) || field is null)
                    return false;

                fields.Add(field);
                nested[name] = BuildFormBind(key, propertySchema, field.IsSecret);
            }

            args[parameter.Wire!] = SerializePayload(nested);
        }

        if (fields.Count == 0)
        {
            reason = "没有可填写的必填参数";
            return false;
        }

        plan = new OnDemandPlan(fields, SerializePayload(args));
        return true;
    }

    private static bool TryBuildOnDemandField
    (
        string key,
        JsonElement schema,
        out SduiFormField? field,
        out string? reason
    )
    {
        field = BuildFormField(key, schema, true);
        if (field is null)
        {
            reason = string.Concat(key, " 的字段类型无法用表单表达");
            return false;
        }

        reason = null;
        return true;
    }

    private static string UniqueFieldKey(string candidate, HashSet<string> used)
    {
        var key = candidate;
        for (var suffix = 2; !used.Add(key); suffix++)
            key = string.Concat(candidate, "_", suffix.ToString(CultureInfo.InvariantCulture));

        return key;
    }

    /// <summary>表单字段绑定：{"$bind":"form.&lt;key&gt;","$default":…}；敏感字段不写默认值。</summary>
    private static JsonElement BuildFormBind(string key, JsonElement schema, bool isSecret)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("$bind", string.Concat("form.", key));
            if (!isSecret)
            {
                writer.WritePropertyName("$default");
                WriteSchemaDefault(writer, schema);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void AppendResultBlocks
    (
        Builder builder,
        List<SduiBlockSpec> blocks,
        PluginContractEndpoint endpoint,
        string sourceId
    )
    {
        foreach (var block in BuildResultBlocks(endpoint, sourceId))
            if (!builder.TryAddBlock(blocks, block))
                break;
    }

    /// <summary>按结果 Schema 生成展示区块（列表/额度/键值），调用方决定是否受配额限制。</summary>
    private static List<SduiBlockSpec> BuildResultBlocks(PluginContractEndpoint endpoint, string sourceId)
    {
        var blocks = new List<SduiBlockSpec>();
        if (endpoint.Result is not { } result ||
            result.ValueKind is not (JsonValueKind.Object or JsonValueKind.Array))
            return blocks;

        if (result.ValueKind == JsonValueKind.Array)
        {
            blocks.Add(BuildListSectionBlock(sourceId, null, result, endpoint.Description));
            return blocks;
        }

        var properties = ReadProperties(result, 24);
        if (properties.Count == 0) return blocks;

        var quotaBars = 0;
        foreach (var property in properties)
        {
            if (quotaBars >= MaxQuotaBarsPerEndpoint || !IsNumeric(property.Schema) ||
                !ContainsAny(property.Name, PercentNameHints))
                continue;

            var resetProperty = FindPropertyName
                (
                 properties,
                 ResetPropertyCandidates,
                 candidate => candidate.Name != property.Name && !IsComplex(candidate.Schema)
                );
            var statusProperty = FindPropertyName
                (
                 properties,
                 BadgePropertyCandidates,
                 candidate => candidate.Name != property.Name && IsString(candidate.Schema)
                );

            blocks.Add
                (
                 new SduiBlockSpec
                 {
                     Type = SduiBlockTypes.QuotaBar,
                     Label = Humanize(property.Name),
                     PercentBind = string.Concat("sources.", sourceId, ".", property.Name),
                     StatusBind = statusProperty is null
                                      ? null
                                      : string.Concat("sources.", sourceId, ".", statusProperty),
                     ResetAtBind = resetProperty is null
                                       ? null
                                       : string.Concat("sources.", sourceId, ".", resetProperty)
                 }
                );
            quotaBars++;
        }

        var lists = 0;
        foreach (var property in properties)
        {
            if (lists >= MaxListSectionsPerEndpoint || SchemaType(property.Schema) != "array") continue;

            blocks.Add
                (
                 BuildListSectionBlock
                     (
                      sourceId,
                      property.Name,
                      ItemSchema(property.Schema),
                      endpoint.Description
                     )
                );
            lists++;
        }

        var items = new List<SduiMetricOrKvItem>();
        foreach (var property in properties)
        {
            if (items.Count >= MaxKeyValueItems || IsComplex(property.Schema)) continue;

            items.Add
                (
                 new SduiMetricOrKvItem
                 {
                     Label = Humanize(property.Name),
                     ValueBind = string.Concat("sources.", sourceId, ".", property.Name),
                     Format = FormatFor(property.Name, property.Schema)
                 }
                );
        }

        if (items.Count > 0)
            blocks.Add
                (
                 new SduiBlockSpec
                 {
                     Type = SduiBlockTypes.KeyValueList,
                     Title = TitleOrNull(endpoint.Description),
                     Items = items
                 }
                );

        return blocks;
    }


    private static SduiBlockSpec BuildListSectionBlock
    (
        string sourceId,
        string? propertyName,
        JsonElement? itemSchema,
        string? description
    )
    {
        var itemsBind = propertyName is null
                            ? string.Concat("sources.", sourceId)
                            : string.Concat("sources.", sourceId, ".", propertyName);
        var itemProperties = ReadProperties(itemSchema, 12);

        var titleProperty = FindPropertyName
            (
             itemProperties,
             TitlePropertyCandidates,
             candidate => IsStringOrNumber(candidate.Schema)
            );
        var subtitleProperty = FindPropertyName
            (
             itemProperties,
             SubtitlePropertyCandidates,
             candidate => IsScalar(candidate.Schema)
            );
        var badgeProperty = FindPropertyName
            (
             itemProperties,
             BadgePropertyCandidates,
             candidate => IsScalar(candidate.Schema)
            );
        var progressProperty = FindPropertyName
            (
             itemProperties,
             ProgressPropertyCandidates,
             candidate => IsNumeric(candidate.Schema)
            );

        return new SduiBlockSpec
        {
            Type = SduiBlockTypes.ListSection,
            Title = TitleOrNull(description) ?? (propertyName is null ? null : Humanize(propertyName)),
            ItemsBind = itemsBind,
            EmptyText = "暂无数据",
            ItemTitleBind = titleProperty is null ? null : string.Concat("item.", titleProperty),
            ItemSubtitleBind = subtitleProperty is null ? null : string.Concat("item.", subtitleProperty),
            ItemBadgeBind = badgeProperty is null ? null : string.Concat("item.", badgeProperty),
            ItemProgressBind = progressProperty is null ? null : string.Concat("item.", progressProperty)
        };
    }

    private static void AddMutatingEndpoint
    (
        Builder builder,
        PluginContractEndpoint endpoint,
        List<SduiBlockSpec> blocks,
        List<string> tabSourceIds
    )
    {
        if (builder.Actions.Count >= PluginSduiValidator.MaxActions) return;

        var rpcActionId = builder.NextActionId(string.Concat(endpoint.Namespace, "_", endpoint.Method));
        var destructive = endpoint.Method.StartsWith("delete", StringComparison.OrdinalIgnoreCase) ||
                          endpoint.Method.StartsWith("remove", StringComparison.OrdinalIgnoreCase);
        var label = LabelFor(endpoint);
        builder.Actions.Add
            (
             new SduiActionSpec
             {
                 Id = rpcActionId,
                 Kind = SduiActionKinds.Rpc,
                 Endpoint = endpoint.Endpoint,
                 PayloadTemplate = BuildDefaultPayload(endpoint),
                 OnSuccessRefresh = tabSourceIds.Count == 0 ? null : tabSourceIds.ToArray(),
                 ToastResultBind = HasStringProperty(endpoint.Result, "message") ? "result.message" : null
             }
            );

        var buttons = new List<SduiButtonItem>
        {
            new()
            {
                Label = label,
                Style = destructive ? "danger" : "primary",
                ActionId = rpcActionId,
                Confirm = true,
                ConfirmTitle = "确认执行",
                ConfirmMessage = Shorten
                    (
                     endpoint.Description ?? string.Concat("将调用 ", endpoint.Endpoint, "。"),
                     MaxConfirmMessageLength
                    )
            }
        };

        var form = BuildFormAction(builder, endpoint, tabSourceIds);
        if (form is not null)
            buttons.Add
                (
                 new SduiButtonItem
                 {
                     Label = "填写表单",
                     Style = "text",
                     ActionId = form.Id
                 }
                );

        builder.TryAddBlock
            (
             blocks, new SduiBlockSpec
             {
                 Type = SduiBlockTypes.ActionBar,
                 Title = TitleOrNull(endpoint.Description),
                 Actions = buttons
             }
            );
    }

    /// <summary>
    ///     为「唯一一个对象型 json 输入参数」生成 open_form：字段类型按名称/枚举/必填规则映射，
    ///     submitAction 指向回写同一端点的 rpc 动作。多对象参数无法用平坦表单单义表达，宁可不生成。
    /// </summary>
    private static SduiActionSpec? BuildFormAction
    (
        Builder builder,
        PluginContractEndpoint endpoint,
        List<string> tabSourceIds
    )
    {
        var objectParameters = endpoint.Parameters
                                       .Where
                                            (parameter => parameter.Source == SduiParameterSources.Json &&
                                                          !string.IsNullOrWhiteSpace(parameter.Wire) &&
                                                          !parameter.Wire.StartsWith('$', StringComparison.Ordinal) &&
                                                          SchemaType(parameter.JsonSchema) == "object"
                                            )
                                       .ToArray();
        if (objectParameters.Length != 1) return null;

        var parameter = objectParameters[0];
        var requiredProperties = ReadRequiredProperties(parameter.JsonSchema);
        var fields = new List<SduiFormField>();
        foreach (var property in ReadProperties(parameter.JsonSchema, 32))
        {
            if (fields.Count >= MaxFormFields) break;

            var field = BuildFormField
                (
                 property.Name,
                 property.Schema,
                 requiredProperties.Contains(property.Name)
                );
            if (field is not null) fields.Add(field);
        }

        if (fields.Count == 0 || builder.Actions.Count + 1 >= PluginSduiValidator.MaxActions) return null;

        var submitActionId = builder.NextActionId(string.Concat(endpoint.Namespace, "_", endpoint.Method, "_submit"));
        builder.Actions.Add
            (
             new SduiActionSpec
             {
                 Id = submitActionId,
                 Kind = SduiActionKinds.Rpc,
                 Endpoint = endpoint.Endpoint,
                 PayloadTemplate = BuildFormPayload(parameter, fields),
                 OnSuccessRefresh = tabSourceIds.Count == 0 ? null : tabSourceIds.ToArray(),
                 ToastResultBind = HasStringProperty(endpoint.Result, "message") ? "result.message" : null
             }
            );

        var formAction = new SduiActionSpec
        {
            Id = builder.NextActionId(string.Concat(endpoint.Namespace, "_", endpoint.Method, "_form")),
            Kind = SduiActionKinds.OpenForm,
            Title = TitleOrNull(endpoint.Description) ?? LabelFor(endpoint),
            Fields = fields,
            SubmitAction = submitActionId
        };
        builder.Actions.Add(formAction);
        return formAction;
    }

    private static SduiFormField? BuildFormField(string name, JsonElement schema, bool required)
    {
        var type = SchemaType(schema);
        if (type is not ("string" or "number" or "integer" or "boolean")) return null;

        var isSecretField = ContainsAny(name, SecretNameHints);
        var enumValues = ReadEnumValues(schema);
        var fieldType = SduiFormFieldTypes.Text;
        IReadOnlyList<SduiOptionItem>? options = null;
        string? defaultValue = null;

        if (isSecretField)
        {
            fieldType = SduiFormFieldTypes.Password;
        }
        else if (enumValues.Count > 0 && required)
        {
            fieldType = SduiFormFieldTypes.Select;
            options = enumValues
                     .Select(value => new SduiOptionItem { Value = value, Label = value })
                     .ToArray();
            defaultValue = enumValues[0];
        }
        else if (type == "boolean")
        {
            fieldType = SduiFormFieldTypes.Bool;
        }
        else if (type is "number" or "integer")
        {
            fieldType = SduiFormFieldTypes.Number;
        }
        else if (enumValues.Count > 0)
        {
            // 可选枚举无法用 select + 空默认值稳定表达「不填」，按文本提交值，避免伪造默认项。
            fieldType = SduiFormFieldTypes.Text;
        }

        var label = Shorten(Humanize(name), MaxFieldLabelLength);
        return new SduiFormField
        {
            Key = name,
            Label = label,
            Type = fieldType,
            Required = required,
            MaxLength = ReadMaxLength(schema),
            Options = options,
            DefaultValue = defaultValue,
            Placeholder = ShortenOrNull
                (
                 schema.TryGetProperty("description", out var description) &&
                 description.ValueKind == JsonValueKind.String
                     ? description.GetString()
                     : null, MaxPlaceholderLength
                )
        };
    }

    /// <summary>
    ///     判定只读端点的入参能否在派生期确定性合成：只写 <c>required</c> 参数，且仅接受
    ///     <c>default</c> / <c>const</c> / <c>enum</c> 或「所有必填子属性均可合成」的对象。
    ///     可选参数一律省略；绝不凭空写 <c>""</c> / <c>0</c> / <c>false</c> 冒充业务值。
    /// </summary>
    internal static ReadEndpointClassification ClassifyReadEndpoint(PluginContractEndpoint endpoint)
    {
        var required = endpoint.Parameters
                               .Where
                                    (parameter => parameter is not null &&
                                                  parameter.Source == SduiParameterSources.Json &&
                                                  parameter.Required
                                    )
                               .ToArray();
        var missing = new List<string>();
        var unsatisfiable = false;
        var payload = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var parameter in required)
        {
            var wire = parameter.Wire;
            if (!IsSafeWireName(wire))
            {
                missing.Add(wire);
                continue;
            }

            if (parameter.Opaque || parameter.JsonSchema is not { ValueKind: JsonValueKind.Object } schema)
            {
                unsatisfiable = true;
                missing.Add(wire!);
                continue;
            }

            if (!TrySynthesizeRequired(schema, wire!, out var value, out var missingPath))
            {
                // 报告最深一层缺失字段（如 query.accountRef），而不是只说外层 wire。
                missing.Add(missingPath ?? wire!);
                continue;
            }

            payload[wire!] = value;
        }

        if (missing.Count > 0)
            return new ReadEndpointClassification
                (
                 unsatisfiable ? ReadEndpointTier.Unsatisfiable : ReadEndpointTier.OnDemand,
                 null,
                 missing
                );

        if (endpoint.Parameters.All
                (parameter => parameter.Source != SduiParameterSources.Json))
            return new ReadEndpointClassification(ReadEndpointTier.AutoLoadable, null, []);

        return new ReadEndpointClassification
            (
             ReadEndpointTier.AutoLoadable,
             SerializePayload(payload),
             []
            );
    }

    /// <summary>
    ///     为必填参数合成一个「最小合法值」：只接受契约明确声明的 default / const / enum，
    ///     或递归构造只含必填子属性的对象（如 probe 的 <c>{ "input": {} }</c>）。
    /// </summary>
    private static bool TrySynthesizeRequired
    (
        JsonElement schema,
        string path,
        out JsonElement value,
        out string? missingPath,
        int depth = 0
    )
    {
        value = default;
        missingPath = path;
        if (depth > 3 || schema.ValueKind != JsonValueKind.Object) return false;

        if (schema.TryGetProperty("default", out var defaultValue) &&
            defaultValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            value = defaultValue.Clone();
            missingPath = null;
            return true;
        }

        if (schema.TryGetProperty("const", out var constValue) &&
            constValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            value = constValue.Clone();
            missingPath = null;
            return true;
        }

        if (schema.TryGetProperty("enum", out var enumValues) &&
            enumValues.ValueKind == JsonValueKind.Array)
            foreach (var candidate in enumValues.EnumerateArray())
            {
                if (candidate.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
                                                                   or JsonValueKind.Object or JsonValueKind.Array)
                    continue;

                value = candidate.Clone();
                missingPath = null;
                return true;
            }

        var type = SchemaType(schema);
        var isObject = type == "object" ||
                       (type.Length == 0 &&
                        (schema.TryGetProperty("properties", out _) || schema.TryGetProperty("required", out _)));
        if (!isObject)
            // 无默认值的 string / number / boolean / array：拒绝凭空造值。
            return false;

        var properties = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var requiredName in ReadRequiredNames(schema))
        {
            var childPath = string.Concat(path, ".", requiredName);
            if (!IsSafePropertyName(requiredName) ||
                FindPropertySchema(schema, requiredName) is not { } propertySchema)
            {
                missingPath = childPath;
                return false;
            }

            if (!TrySynthesizeRequired(propertySchema, childPath, out var childValue, out var childMissing, depth + 1))
            {
                missingPath = childMissing ?? childPath;
                return false;
            }

            properties[requiredName] = childValue;
        }

        value = SerializePayload(properties);
        missingPath = null;
        return true;
    }

    private static List<string> ReadRequiredNames(JsonElement schema)
    {
        if (!schema.TryGetProperty("required", out var required) || required.ValueKind != JsonValueKind.Array)
            return [];

        var names = new List<string>();
        foreach (var item in required.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                names.Add(name);

        return names;
    }

    private static JsonElement SerializePayload(Dictionary<string, JsonElement> payload)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in payload)
            {
                writer.WritePropertyName(name);
                value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static JsonElement? BuildDefaultPayload(PluginContractEndpoint endpoint)
    {
        var parameters = endpoint.Parameters
                                 .Where
                                      (parameter => parameter.Source == SduiParameterSources.Json &&
                                                    !parameter.Opaque &&
                                                    parameter.JsonSchema is not null &&
                                                    IsSafeWireName(parameter.Wire)
                                      )
                                 .ToArray();
        if (parameters.Length == 0) return null;

        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var parameter in parameters)
            {
                writer.WritePropertyName(parameter.Wire);
                WriteSchemaDefault(writer, parameter.JsonSchema);
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    /// <summary>表单提交模板：wire 字段对象内每个字段绑定 <c>form.&lt;field&gt;</c>，并带符合 Schema 的默认值。</summary>
    private static JsonElement? BuildFormPayload(PluginContractParameter parameter, IReadOnlyList<SduiFormField> fields)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WritePropertyName(parameter.Wire);
            writer.WriteStartObject();
            foreach (var field in fields)
            {
                var propertySchema = FindPropertySchema(parameter.JsonSchema, field.Key);
                writer.WritePropertyName(field.Key);
                writer.WriteStartObject();
                writer.WriteString("$bind", string.Concat("form.", field.Key));
                writer.WritePropertyName("$default");
                WriteSchemaDefault(writer, propertySchema);
                writer.WriteEndObject();
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    /// <summary>
    ///     按 Schema 写一个「最小合法默认值」：优先用契约声明的 <c>default</c>/<c>enum</c>，
    ///     否则按类型写空值（对象递归到第 3 层，数组写空数组）。绝不编造业务取值。
    /// </summary>
    private static void WriteSchemaDefault(Utf8JsonWriter writer, JsonElement? schema, int depth = 0)
    {
        if (schema is not { ValueKind: JsonValueKind.Object } value)
        {
            writer.WriteNullValue();
            return;
        }

        if (value.TryGetProperty("default", out var defaultValue) &&
            defaultValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
        {
            defaultValue.WriteTo(writer);
            return;
        }

        var enumValues = ReadEnumValues(value);
        if (enumValues.Count > 0)
        {
            writer.WriteStringValue(enumValues[0]);
            return;
        }

        switch (SchemaType(value))
        {
            case "object":
                writer.WriteStartObject();
                if (depth < 3)
                    foreach (var property in ReadProperties(value, 24))
                    {
                        writer.WritePropertyName(property.Name);
                        WriteSchemaDefault(writer, property.Schema, depth + 1);
                    }

                writer.WriteEndObject();
                break;
            case "array":
                writer.WriteStartArray();
                writer.WriteEndArray();
                break;
            case "boolean":
                writer.WriteBooleanValue(false);
                break;
            case "number":
            case "integer":
                writer.WriteNumberValue(0);
                break;
            case "string":
                writer.WriteStringValue(string.Empty);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static bool IsSafeWireName(string? wire)
    {
        return !string.IsNullOrWhiteSpace(wire) &&
               !wire.Contains('$', StringComparison.Ordinal) &&
               !wire.Contains('.', StringComparison.Ordinal) &&
               !wire.Contains('/', StringComparison.Ordinal);
    }

    private static bool IsSafePropertyName(string? name)
    {
        return !string.IsNullOrWhiteSpace(name) &&
               name.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }

    private static List<SchemaProperty> ReadProperties(JsonElement? schema, int max)
    {
        var properties = new List<SchemaProperty>();
        if (schema is not { ValueKind: JsonValueKind.Object } value ||
            !value.TryGetProperty("properties", out var map) ||
            map.ValueKind != JsonValueKind.Object)
            return properties;

        foreach (var property in map.EnumerateObject())
        {
            if (properties.Count >= max) break;

            if (!IsSafePropertyName(property.Name) || property.Value.ValueKind != JsonValueKind.Object) continue;

            properties.Add(new SchemaProperty(property.Name, property.Value.Clone()));
        }

        return properties;
    }

    private static HashSet<string> ReadRequiredProperties(JsonElement? schema)
    {
        var required = new HashSet<string>(StringComparer.Ordinal);
        if (schema is not { ValueKind: JsonValueKind.Object } value ||
            !value.TryGetProperty("required", out var list) ||
            list.ValueKind != JsonValueKind.Array)
            return required;

        foreach (var item in list.EnumerateArray())
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                required.Add(name);

        return required;
    }

    private static List<string> ReadEnumValues(JsonElement schema)
    {
        var values = new List<string>();
        if (!schema.TryGetProperty("enum", out var list) || list.ValueKind != JsonValueKind.Array) return values;

        foreach (var item in list.EnumerateArray())
        {
            var text = item.ValueKind switch
                       {
                           JsonValueKind.String => item.GetString(),
                           JsonValueKind.Number => item.GetRawText(),
                           _                    => null
                       };
            if (!string.IsNullOrEmpty(text) && !values.Contains(text, StringComparer.Ordinal)) values.Add(text);
        }

        return values;
    }

    private static int? ReadMaxLength(JsonElement schema)
    {
        if (schema.TryGetProperty("maxLength", out var value) &&
            value.ValueKind == JsonValueKind.Number &&
            value.TryGetInt32(out var length) &&
            length is > 0 and <= 4096)
            return length;

        return null;
    }

    private static JsonElement? FindPropertySchema(JsonElement? schema, string propertyName)
    {
        foreach (var property in ReadProperties(schema, 64))
            if (string.Equals(property.Name, propertyName, StringComparison.Ordinal))
                return property.Schema;

        return null;
    }

    private static JsonElement? ItemSchema(JsonElement schema)
    {
        return schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object
                   ? items.Clone()
                   : null;
    }

    private static bool HasStringProperty(JsonElement? schema, string propertyName)
    {
        foreach (var property in ReadProperties(schema, 24))
            if (string.Equals(property.Name, propertyName, StringComparison.Ordinal) &&
                IsString(property.Schema))
                return true;

        return false;
    }

    private static string SchemaType(JsonElement? schema)
    {
        return schema is { } value ? SchemaType(value) : string.Empty;
    }

    private static string SchemaType(JsonElement schema)
    {
        if (schema.TryGetProperty("type", out var type))
        {
            if (type.ValueKind == JsonValueKind.String) return type.GetString() ?? string.Empty;

            if (type.ValueKind == JsonValueKind.Array)
                foreach (var candidate in type.EnumerateArray())
                    if (candidate.ValueKind == JsonValueKind.String &&
                        candidate.GetString() is { Length: > 0 } name &&
                        !string.Equals(name, "null", StringComparison.Ordinal))
                        return name;
        }

        foreach (var combiner in new[] { "anyOf", "oneOf" })
            if (schema.TryGetProperty(combiner, out var variants) && variants.ValueKind == JsonValueKind.Array)
                foreach (var variant in variants.EnumerateArray())
                {
                    if (variant.ValueKind != JsonValueKind.Object) continue;

                    var name = SchemaType(variant);
                    if (name.Length > 0 && !string.Equals(name, "null", StringComparison.Ordinal)) return name;
                }

        if (schema.TryGetProperty("enum", out _)) return "string";

        return string.Empty;
    }

    private static bool IsNumeric(JsonElement schema)
    {
        return SchemaType(schema) is "number" or "integer";
    }

    private static bool IsString(JsonElement schema)
    {
        return SchemaType(schema) == "string";
    }

    private static bool IsScalar(JsonElement schema)
    {
        return SchemaType(schema) is "string" or "number" or "integer" or "boolean";
    }

    private static bool IsStringOrNumber(JsonElement schema)
    {
        return SchemaType(schema) is "string" or "number" or "integer";
    }

    private static bool IsComplex(JsonElement schema)
    {
        return SchemaType(schema) is "object" or "array";
    }

    private static string? FormatFor(string propertyName, JsonElement schema)
    {
        if (EndsWithAny(propertyName, ["Cents", "Micros"])) return SduiValueFormats.MicroCentsUsd;

        if (EndsWithAny(propertyName, ["At", "Time"])) return SduiValueFormats.RelativeTime;

        return IsNumeric(schema) ? SduiValueFormats.Number : null;
    }

    private static bool EndsWithAny(string value, string[] suffixes)
    {
        foreach (var suffix in suffixes)
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    private static bool ContainsAny(string value, string[] hints)
    {
        foreach (var hint in hints)
            if (value.Contains(hint, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }

    /// <summary>把 camelCase / snake_case 属性名变成可读标签（不翻译，保持契约原义）。</summary>
    internal static string Humanize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;

        var builder = new StringBuilder(name.Length + 8);
        for (var index = 0; index < name.Length; index++)
        {
            var current = name[index];
            if (current is '_' or '-')
            {
                AppendSpace(builder);
                continue;
            }

            if (index > 0 && char.IsUpper(current) &&
                (char.IsLower(name[index - 1]) || char.IsDigit(name[index - 1])))
                AppendSpace(builder);

            builder.Append(current);
        }

        var text = builder.ToString().Trim();
        if (text.Length == 0) return name;

        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    private static void AppendSpace(StringBuilder builder)
    {
        if (builder.Length > 0 && builder[^1] != ' ') builder.Append(' ');
    }

    private static string? TitleOrNull(string? description)
    {
        return string.IsNullOrWhiteSpace(description) ? null : Shorten(description, MaxTitleLength);
    }

    private static string Shorten(string value, int maxLength)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= maxLength ? trimmed : string.Concat(trimmed[..(maxLength - 1)], "…");
    }

    private static string? ShortenOrNull(string? value, int maxLength)
    {
        return string.IsNullOrWhiteSpace(value) ? null : Shorten(value, maxLength);
    }

    private static string LabelFor(PluginContractEndpoint endpoint)
    {
        return string.IsNullOrWhiteSpace(endpoint.Description)
                   ? Humanize(endpoint.Method)
                   : Shorten(endpoint.Description, MaxFieldLabelLength);
    }

    /// <summary>按候选名优先级查找第一个满足类型断言的属性；找不到返回 <see langword="null" />。</summary>
    private static string? FindPropertyName
    (
        IReadOnlyList<SchemaProperty> properties,
        string[] candidates,
        Func<SchemaProperty, bool> predicate
    )
    {
        foreach (var candidate in candidates)
        foreach (var property in properties)
            if (string.Equals(property.Name, candidate, StringComparison.OrdinalIgnoreCase) &&
                predicate(property))
                return property.Name;

        return null;
    }

    /// <summary>只读端点的自动加载分级。</summary>
    internal enum ReadEndpointTier
    {
        /// <summary>入参可确定性合成（无必填参数，或必填参数均有默认值/枚举/可递归合成的对象）。</summary>
        AutoLoadable,

        /// <summary>存在无默认值的必填参数：生成「手动源 + 查询表单」，不自动加载。</summary>
        OnDemand,

        /// <summary>必填参数没有可读 Schema：无法确定性构造合法入参。</summary>
        Unsatisfiable
    }

    /// <summary>分级结果；<see cref="Payload" /> 仅在 <see cref="ReadEndpointTier.AutoLoadable" /> 时非空。</summary>
    internal sealed record ReadEndpointClassification
    (
        ReadEndpointTier Tier,
        JsonElement? Payload,
        IReadOnlyList<string> MissingFields
    );

    /// <summary>Tier 2 的查询计划：表单字段与按 <c>form.*</c> 绑定的参数模板。</summary>
    private sealed record OnDemandPlan
    (
        IReadOnlyList<SduiFormField> Fields,
        JsonElement ArgsTemplate
    );

    private readonly struct SchemaProperty(string name, JsonElement schema)
    {
        public string Name { get; } = name;

        public JsonElement Schema { get; } = schema;

        public string NameLabel()
        {
            return Humanize(Name);
        }
    }

    private sealed class Builder
    {
        private readonly HashSet<string> _actionIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> _sourceIds = new(StringComparer.Ordinal);
        private readonly HashSet<string> _tabIds = new(StringComparer.Ordinal);

        public List<SduiDataSource> Sources { get; } = [];

        public List<SduiActionSpec> Actions { get; } = [];

        public List<SduiTabSpec> Tabs { get; } = [];

        /// <summary>非致命诊断：被跳过的端点与原因（可展示，不含插件内容）。</summary>
        public List<string> Diagnostics { get; } = [];

        public int BlockCount { get; set; }

        public bool TryAddBlock(List<SduiBlockSpec> blocks, SduiBlockSpec block)
        {
            if (BlockCount + blocks.Count >= PluginSduiValidator.MaxBlocksPerDocument) return false;

            blocks.Add(block);
            return true;
        }

        public string NextSourceId(string candidate)
        {
            return NextUniqueId(_sourceIds, candidate, "source");
        }

        public string NextActionId(string candidate)
        {
            return NextUniqueId(_actionIds, candidate, "action");
        }

        public string NextTabId(string candidate)
        {
            return NextUniqueId(_tabIds, candidate, "tab");
        }

        private static string NextUniqueId(HashSet<string> used, string candidate, string fallback)
        {
            var baseId = Sanitize(candidate, fallback);
            if (used.Add(baseId)) return baseId;

            for (var suffix = 2; suffix < 1000; suffix++)
            {
                var derived = string.Concat(baseId, "_", suffix.ToString(CultureInfo.InvariantCulture));
                if (used.Add(derived)) return derived;
            }

            throw new InvalidOperationException("SDUI 派生 ID 冲突无法收敛。");
        }

        /// <summary>只保留绑定路径允许的字符（<c>[A-Za-z0-9_-]</c>），并保证首字符非空。</summary>
        private static string Sanitize(string candidate, string fallback)
        {
            var builder = new StringBuilder(candidate.Length);
            foreach (var character in candidate)
                if (char.IsAsciiLetterOrDigit(character) || character is '_' or '-')
                    builder.Append(character);
                else if (character is '.' or '/') builder.Append('_');

            var text = builder.ToString().Trim('_', '-');
            return text.Length == 0 ? fallback : text;
        }
    }
}
