#region

using System.Text.Json;
using System.Text.Json.Serialization;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     插件 SDUI 文档的源生成 JSON 上下文（Slice 1B）。
///     反射序列化在 TrimMode=full / AOT 下不可用，因此全部读写只经本上下文完成。
/// </summary>
[JsonSourceGenerationOptions
    (
        PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip
    )]
[JsonSerializable(typeof(PluginSduiDocument))]
[JsonSerializable(typeof(SduiDescribeRequest))]
[JsonSerializable(typeof(SduiDescribeResult))]
[JsonSerializable(typeof(SduiLiveDiscoveryDescriptor))]
[JsonSerializable(typeof(LiveSduiRenderRequest))]
[JsonSerializable(typeof(LiveSduiScreenResponse))]
[JsonSerializable(typeof(LiveSduiDispatchRequest))]
[JsonSerializable(typeof(LiveSduiEffect))]
[JsonSerializable(typeof(LiveSduiDispatchResponse))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, JsonElement>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, string>))]
[JsonSerializable(typeof(SduiEndpointContract))]
[JsonSerializable(typeof(SduiParameterContract))]
[JsonSerializable(typeof(PluginContract))]
[JsonSerializable(typeof(PluginContractEndpoint))]
[JsonSerializable(typeof(PluginContractParameter))]
[JsonSerializable(typeof(IReadOnlyList<SduiEndpointContract>))]
[JsonSerializable(typeof(IReadOnlyList<SduiParameterContract>))]
[JsonSerializable(typeof(IReadOnlyList<PluginContractEndpoint>))]
[JsonSerializable(typeof(IReadOnlyList<PluginContractParameter>))]
[JsonSerializable(typeof(SduiDataSource))]
[JsonSerializable(typeof(SduiTabSpec))]
[JsonSerializable(typeof(SduiBlockSpec))]
[JsonSerializable(typeof(SduiMetricOrKvItem))]
[JsonSerializable(typeof(SduiOptionItem))]
[JsonSerializable(typeof(SduiButtonItem))]
[JsonSerializable(typeof(SduiCondition))]
[JsonSerializable(typeof(SduiActionSpec))]
[JsonSerializable(typeof(SduiFormField))]
[JsonSerializable(typeof(SduiChatSlotsSpec))]
[JsonSerializable(typeof(SduiChatStatusPillSpec))]
[JsonSerializable(typeof(SduiChatComposerActionSpec))]
[JsonSerializable(typeof(SduiChatToolRendererSpec))]
[JsonSerializable(typeof(IReadOnlyList<SduiChatStatusPillSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiChatComposerActionSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiChatToolRendererSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiDataSource>))]
[JsonSerializable(typeof(IReadOnlyList<SduiTabSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiBlockSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiMetricOrKvItem>))]
[JsonSerializable(typeof(IReadOnlyList<SduiOptionItem>))]
[JsonSerializable(typeof(IReadOnlyList<SduiButtonItem>))]
[JsonSerializable(typeof(IReadOnlyList<SduiActionSpec>))]
[JsonSerializable(typeof(IReadOnlyList<SduiFormField>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
[JsonSerializable(typeof(JsonElement))]
public sealed partial class PluginSduiJsonContext : JsonSerializerContext
{
}
