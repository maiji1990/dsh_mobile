using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DshMobile.Agent.Domain;

namespace DshMobile.Agent.Sdui;

/// <summary>
/// <c>.d.ts</c> 受限语法子集的解析结果。<see cref="FoundTypertNamespace"/> 为假表示声明里没有
/// <c>TypertRemoteNamespaceMap</c>，此时 <see cref="Contract"/> 端点为空，诊断说明缺了哪类公开声明。
/// </summary>
public sealed record PluginDtsParseResult(
    PluginContract Contract,
    bool FoundTypertNamespace,
    IReadOnlyList<string> Diagnostics);

/// <summary>
/// ADR-0038 决策 2 输入 B：从包内 <c>.d.ts</c> 读取公开的 Typert 远程契约（离线兜底，零模型、零网络、不执行包代码）。
/// <para>
/// 只接受 ADR 约定的受限语法子集：<c>interface</c> / <c>type</c> 别名、<c>extends</c>、可选属性、
/// 字符串字面量联合、数组、对象字面量、常见泛型（<c>Promise</c> / <c>RemoteResult</c> /
/// <c>Record</c> / <c>Array</c> / <c>Partial</c>）与 JSDoc <c>@pattern</c>/<c>@minimum</c>/<c>@maximum</c>。
/// 类型无法确定时该端点/参数保持 opaque 或整段跳过，绝不猜测 wire、默认值、读写属性或安全约束。
/// </para>
/// </summary>
public static class PluginDtsContractReader
{
    /// <summary>单次解析允许的声明文件数上限（运行时读取侧同值，超限 fail-closed）。</summary>
    public const int MaxFiles = 64;

    /// <summary>单个声明文件的字符上限（UTF-8 字节上限由运行时读取侧保证）。</summary>
    public const int MaxFileChars = 256 * 1024;

    /// <summary>单个 schema 允许的 JSON 节点数上限，防止恶意声明放大内存。</summary>
    public const int MaxSchemaNodes = 512;

    /// <summary>单个对象 schema 允许的属性数上限。</summary>
    public const int MaxPropertiesPerObject = 64;

    private const int MaxDiagnostics = 16;
    private const int MaxTypeDepth = 24;
    private const int MaxDocLength = 512;

    /// <summary>诊断码：完全没有可读声明。</summary>
    public const string DtsNotFoundDiagnostic = "dts_not_found";

    /// <summary>诊断码：声明中没有 <c>TypertRemoteNamespaceMap</c>。</summary>
    public const string TypertNamespaceMissingDiagnostic = "dts_typert_namespace_missing";

    /// <summary>诊断码：声明语法不完整/不匹配。</summary>
    public const string ParseIncompleteDiagnostic = "dts_parse_incomplete";

    /// <summary>诊断码：使用了受限子集之外的语法。</summary>
    public const string UnsupportedSyntaxDiagnostic = "dts_unsupported_syntax";

    /// <summary>诊断码：某个端点结果类型无法无损投影为 JSON Schema。</summary>
    public const string ResultSchemaUnavailableDiagnostic = "dts_result_schema_unavailable";

    /// <summary>诊断码：某个参数类型无法无损投影为 JSON Schema（参数保持 opaque）。</summary>
    public const string ParameterSchemaUnavailableDiagnostic = "dts_parameter_schema_unavailable";

    /// <summary>
    /// 解析已安装包的类型声明。文件按 <c>contracts.d.ts</c> 优先、根目录优先、路径序稳定排序；
    /// 单个文件解析失败只影响该文件，已解析的声明仍可用于诊断，但不会为失败文件补造端点。
    /// </summary>
    /// <param name="files">由运行时安全读取的声明文件；为空表示没有声明。</param>
    /// <param name="packageName">目标 npm 包名。</param>
    /// <param name="packageVersion">目标版本（仅用于文档元数据）。</param>
    public static PluginDtsParseResult Parse(
        IReadOnlyList<PluginDtsSourceFile>? files,
        string packageName,
        string? packageVersion = null)
    {
        var diagnostics = new List<string>();
        var store = new DeclarationStore();
        if (files is not { Count: > 0 })
        {
            AddDiagnostic(diagnostics, DtsNotFoundDiagnostic);
            return Empty(packageName, packageVersion, foundTypert: false, diagnostics);
        }

        var ordered = files
            .Where(file => file is not null && !string.IsNullOrWhiteSpace(file.Content))
            .OrderBy(file => IsContractsFile(file.RelativePath) ? 0 : 1)
            .ThenBy(file => file.RelativePath.Count(character => character is '/' or '\\'))
            .ThenBy(file => file.RelativePath, StringComparer.Ordinal)
            .ToArray();

        if (ordered.Length == 0)
        {
            AddDiagnostic(diagnostics, DtsNotFoundDiagnostic);
            return Empty(packageName, packageVersion, foundTypert: false, diagnostics);
        }

        foreach (var file in ordered)
        {
            if (file.Content.Length > MaxFileChars)
            {
                AddDiagnostic(diagnostics, UnsupportedSyntaxDiagnostic);
                continue;
            }

            try
            {
                var parser = new DtsParser(file.Content, diagnostics);
                store.Add(parser.ParseFile());
            }
            catch (DtsParseException)
            {
                AddDiagnostic(diagnostics, ParseIncompleteDiagnostic);
            }
        }

        var typert = store.GetInterface("TypertRemoteNamespaceMap");
        if (typert is null)
        {
            AddDiagnostic(diagnostics, TypertNamespaceMissingDiagnostic);
            return Empty(packageName, packageVersion, foundTypert: false, diagnostics);
        }

        var builder = new SchemaBuilder(store, diagnostics);
        var endpoints = new List<PluginContractEndpoint>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var namespaceMember in typert.Members.OfType<TsProperty>())
        {
            if (namespaceMember.Type is not TsObject namespaceType ||
                !IsSafeSegment(namespaceMember.Name))
            {
                continue;
            }

            foreach (var method in namespaceType.Members.OfType<TsMethod>())
            {
                var endpointName = string.Concat(namespaceMember.Name, "/", method.Name);
                if (!PluginRpcEndpointValidator.IsAllowedExtensionEndpoint(endpointName) ||
                    !seen.Add(endpointName))
                {
                    continue;
                }

                var parameters = new List<PluginContractParameter>();
                foreach (var parameter in method.Parameters)
                {
                    if (parameter.Rest ||
                        string.Equals(parameter.Name, "signal", StringComparison.Ordinal) ||
                        parameter.Type is TsRef { Name: "AbortSignal" })
                    {
                        // AbortSignal 是客户端取消通道，不是业务 wire 参数。
                        continue;
                    }

                    if (!IsSafeWireName(parameter.Name))
                    {
                        AddDiagnostic(diagnostics, ParameterSchemaUnavailableDiagnostic);
                        continue;
                    }

                    var schema = builder.Build(parameter.Type);
                    if (schema is null)
                    {
                        AddDiagnostic(diagnostics, ParameterSchemaUnavailableDiagnostic);
                    }

                    parameters.Add(new PluginContractParameter
                    {
                        Name = parameter.Name,
                        Wire = parameter.Name,
                        Source = SduiParameterSources.Json,
                        Required = !parameter.Optional,
                        Opaque = schema is null,
                        Description = SummaryOf(parameter.Doc),
                        JsonSchema = schema,
                        JsonSchemaError = schema is null ? "dts_parameter_schema_unavailable" : null,
                    });
                }

                var resultType = UnwrapResultType(method.ReturnType);
                var resultSchema = builder.Build(resultType);
                if (resultSchema is null)
                {
                    AddDiagnostic(diagnostics, ResultSchemaUnavailableDiagnostic);
                }

                endpoints.Add(new PluginContractEndpoint
                {
                    Namespace = namespaceMember.Name,
                    Method = method.Name,
                    Description = SummaryOf(method.Doc),
                    Parameters = parameters,
                    Result = resultSchema,
                    ResultSchemaError = resultSchema is null ? "dts_result_schema_unavailable" : null,
                });
            }
        }

        if (endpoints.Count == 0)
        {
            AddDiagnostic(diagnostics, UnsupportedSyntaxDiagnostic);
        }

        return new PluginDtsParseResult(
            new PluginContract
            {
                SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
                Package = packageName,
                Version = packageVersion,
                Endpoints = endpoints,
                Diagnostics = diagnostics,
            },
            FoundTypertNamespace: true,
            diagnostics);
    }

    /// <summary>
    /// 用 <c>.d.ts</c> 契约补齐 describe 契约里缺失的参数/结果 Schema。describe 仍是端点与 wire 的权威来源：
    /// 不新增 describe 未声明的端点、不改写 wire/必填/来源，只填 <c>jsonSchema</c> 为空的字段。
    /// 返回新契约；<paramref name="contributed"/> 表示是否真的补齐了至少一个 Schema。
    /// </summary>
    public static PluginContract Enrich(
        PluginContract describeContract,
        PluginContract dtsContract,
        out bool contributed)
    {
        ArgumentNullException.ThrowIfNull(describeContract);
        ArgumentNullException.ThrowIfNull(dtsContract);
        contributed = false;

        var dtsByEndpoint = dtsContract.Endpoints
            .GroupBy(endpoint => endpoint.Endpoint, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        var endpoints = new List<PluginContractEndpoint>(describeContract.Endpoints.Count);
        foreach (var endpoint in describeContract.Endpoints)
        {
            if (!dtsByEndpoint.TryGetValue(endpoint.Endpoint, out var dtsEndpoint))
            {
                endpoints.Add(endpoint);
                continue;
            }

            var dtsParameters = dtsEndpoint.Parameters
                .GroupBy(parameter => parameter.Name, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            var dtsParametersByWire = dtsEndpoint.Parameters
                .GroupBy(parameter => parameter.Wire, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

            var parameters = new List<PluginContractParameter>(endpoint.Parameters.Count);
            foreach (var parameter in endpoint.Parameters)
            {
                if (parameter.JsonSchema is null &&
                    (dtsParameters.TryGetValue(parameter.Name, out var candidate) ||
                     dtsParametersByWire.TryGetValue(parameter.Wire, out candidate)) &&
                    candidate.JsonSchema is { } schema)
                {
                    contributed = true;
                    parameters.Add(new PluginContractParameter
                    {
                        Name = parameter.Name,
                        Wire = parameter.Wire,
                        Source = parameter.Source,
                        Required = parameter.Required,
                        Opaque = false,
                        Description = parameter.Description ?? candidate.Description,
                        JsonSchema = schema.Clone(),
                        JsonSchemaError = null,
                    });
                }
                else
                {
                    parameters.Add(parameter);
                }
            }

            var result = endpoint.Result;
            if (result is null && dtsEndpoint.Result is { } dtsResult)
            {
                contributed = true;
                result = dtsResult.Clone();
            }

            endpoints.Add(new PluginContractEndpoint
            {
                Namespace = endpoint.Namespace,
                Method = endpoint.Method,
                Description = endpoint.Description ?? dtsEndpoint.Description,
                Parameters = parameters,
                Result = result,
                ResultSchemaError = result is null ? endpoint.ResultSchemaError : null,
            });
        }

        return new PluginContract
        {
            SchemaVersion = describeContract.SchemaVersion,
            Package = describeContract.Package,
            Version = string.IsNullOrWhiteSpace(describeContract.Version)
                ? dtsContract.Version
                : describeContract.Version,
            Endpoints = endpoints,
            Diagnostics = describeContract.Diagnostics,
            Truncated = describeContract.Truncated,
        };
    }

    private static PluginDtsParseResult Empty(
        string packageName,
        string? packageVersion,
        bool foundTypert,
        IReadOnlyList<string> diagnostics) =>
        new(
            new PluginContract
            {
                SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
                Package = packageName,
                Version = packageVersion,
                Endpoints = [],
                Diagnostics = diagnostics,
            },
            foundTypert,
            diagnostics);

    private static bool IsContractsFile(string? relativePath) =>
        string.Equals(
            Path.GetFileName(relativePath ?? string.Empty),
            "contracts.d.ts",
            StringComparison.OrdinalIgnoreCase);

    private static TsType UnwrapResultType(TsType type)
    {
        var current = type;
        for (var depth = 0; depth < 8; depth++)
        {
            if (current is TsGeneric { Args.Count: 1 } generic &&
                generic.Name is "Promise" or "RemoteResult")
            {
                current = generic.Args[0];
                continue;
            }

            break;
        }

        return current;
    }

    private static bool IsSafeSegment(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= PluginRpcEndpointValidator.MaxSegmentLength &&
        value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');

    private static bool IsSafeWireName(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 64 &&
        value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-');

    private static string? SummaryOf(string? doc)
    {
        if (string.IsNullOrWhiteSpace(doc))
        {
            return null;
        }

        var summary = new StringBuilder();
        foreach (var rawLine in doc.Split('\n'))
        {
            var line = rawLine.Trim().TrimStart('*').Trim();
            if (line.Length == 0 || line.StartsWith('@'))
            {
                continue;
            }

            if (summary.Length > 0)
            {
                summary.Append(' ');
            }

            summary.Append(line);
            if (summary.Length >= 240)
            {
                break;
            }
        }

        var text = summary.ToString().Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= 240 ? text : string.Concat(text[..239], "…");
    }

    private static void AddDiagnostic(List<string> diagnostics, string diagnostic)
    {
        if (diagnostics.Count < MaxDiagnostics && !diagnostics.Contains(diagnostic, StringComparer.Ordinal))
        {
            diagnostics.Add(diagnostic);
        }
    }

    private abstract class TsType;

    private sealed class TsPrimitive(string name) : TsType
    {
        public string Name { get; } = name;
    }

    private sealed class TsLiteralString(string value) : TsType
    {
        public string Value { get; } = value;
    }

    private sealed class TsLiteralNumber(string raw) : TsType
    {
        public string Raw { get; } = raw;
    }

    private sealed class TsArray(TsType element) : TsType
    {
        public TsType Element { get; } = element;
    }

    private sealed class TsObject(IReadOnlyList<TsMember> members) : TsType
    {
        public IReadOnlyList<TsMember> Members { get; } = members;
    }

    private sealed class TsUnion(IReadOnlyList<TsType> members) : TsType
    {
        public IReadOnlyList<TsType> Members { get; } = members;
    }

    private sealed class TsIntersection(IReadOnlyList<TsType> members) : TsType
    {
        public IReadOnlyList<TsType> Members { get; } = members;
    }

    private sealed class TsRef(string name) : TsType
    {
        public string Name { get; } = name;
    }

    private sealed class TsGeneric(string name, IReadOnlyList<TsType> args) : TsType
    {
        public string Name { get; } = name;

        public IReadOnlyList<TsType> Args { get; } = args;
    }

    private sealed class TsNull : TsType
    {
    }

    private sealed class TsUnsupported(string reason) : TsType
    {
        public string Reason { get; } = reason;
    }

    private abstract class TsMember(string name, string? doc)
    {
        public string Name { get; } = name;

        public string? Doc { get; } = doc;
    }

    private sealed class TsProperty(string name, TsType type, bool optional, string? doc)
        : TsMember(name, doc)
    {
        public TsType Type { get; } = type;

        public bool Optional { get; } = optional;
    }

    private sealed class TsMethod(
        string name,
        IReadOnlyList<TsParameter> parameters,
        TsType returnType,
        string? doc) : TsMember(name, doc)
    {
        public IReadOnlyList<TsParameter> Parameters { get; } = parameters;

        public TsType ReturnType { get; } = returnType;
    }

    private sealed record TsParameter(string Name, TsType Type, bool Optional, bool Rest, string? Doc);

    private sealed class InterfaceDeclaration(string name)
    {
        public string Name { get; } = name;

        public List<string> BaseNames { get; } = [];

        public List<TsMember> Members { get; } = [];
    }

    private sealed class FileDeclarations
    {
        public List<InterfaceDeclaration> Interfaces { get; } = [];

        public List<(string Name, TsType Type)> Aliases { get; } = [];
    }

    private sealed class DeclarationStore
    {
        private readonly Dictionary<string, InterfaceDeclaration> _interfaces = new(StringComparer.Ordinal);
        private readonly Dictionary<string, TsType> _aliases = new(StringComparer.Ordinal);

        public void Add(FileDeclarations declarations)
        {
            foreach (var declaration in declarations.Interfaces)
            {
                if (_interfaces.TryGetValue(declaration.Name, out var existing))
                {
                    foreach (var baseName in declaration.BaseNames)
                    {
                        if (!existing.BaseNames.Contains(baseName, StringComparer.Ordinal))
                        {
                            existing.BaseNames.Add(baseName);
                        }
                    }

                    existing.Members.AddRange(declaration.Members);
                }
                else
                {
                    _interfaces[declaration.Name] = declaration;
                }
            }

            foreach (var alias in declarations.Aliases)
            {
                // 同名声明在包内按稳定顺序只取第一份，避免后加载文件改写已确定类型。
                _aliases.TryAdd(alias.Name, alias.Type);
            }
        }

        public InterfaceDeclaration? GetInterface(string name) =>
            _interfaces.GetValueOrDefault(name);

        public bool TryGetAlias(string name, out TsType type) =>
            _aliases.TryGetValue(name, out type!);

        public List<TsMember> ResolveInterfaceMembers(
            InterfaceDeclaration declaration,
            HashSet<string>? resolving = null)
        {
            resolving ??= new HashSet<string>(StringComparer.Ordinal);
            var members = new List<TsMember>();
            if (!resolving.Add(declaration.Name))
            {
                return members;
            }

            try
            {
                foreach (var baseName in declaration.BaseNames)
                {
                    if (GetInterface(baseName) is { } baseInterface)
                    {
                        members.AddRange(ResolveInterfaceMembers(baseInterface, resolving));
                    }
                }

                members.AddRange(declaration.Members);
                return members;
            }
            finally
            {
                resolving.Remove(declaration.Name);
            }
        }
    }

    private sealed class SchemaBuilder(DeclarationStore store, List<string> diagnostics)
    {
        private int _nodes;

        public JsonElement? Build(TsType? type)
        {
            _nodes = 0;
            var node = BuildNode(type, depth: 0, new HashSet<string>(StringComparer.Ordinal));
            if (node is null)
            {
                return null;
            }

            var buffer = new System.Buffers.ArrayBufferWriter<byte>(1024);
            using (var writer = new Utf8JsonWriter(buffer))
            {
                WriteValue(writer, node);
            }

            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            return document.RootElement.Clone();
        }

        private SchemaValue? BuildNode(TsType? type, int depth, HashSet<string> resolving)
        {
            if (type is null || depth > MaxTypeDepth || ++_nodes > MaxSchemaNodes)
            {
                return null;
            }

            return type switch
            {
                TsPrimitive primitive => BuildPrimitive(primitive.Name),
                TsLiteralString literal => Map(
                    ("type", new SchemaString("string")),
                    ("enum", new SchemaArray(new SchemaString(literal.Value)))),
                TsLiteralNumber literal => BuildNumberLiteral(literal.Raw),
                TsArray array => BuildArray(array, depth, resolving),
                TsObject obj => BuildObject(obj.Members, depth, resolving),
                TsUnion union => BuildUnion(union, depth, resolving),
                TsIntersection intersection => BuildIntersection(intersection, depth, resolving),
                TsRef reference => BuildReference(reference.Name, depth, resolving),
                TsGeneric generic => BuildGeneric(generic, depth, resolving),
                TsNull => Map(("type", new SchemaString("null"))),
                _ => null,
            };
        }

        private static SchemaMap? BuildPrimitive(string name) => name switch
        {
            "string" => Map(("type", new SchemaString("string"))),
            "number" => Map(("type", new SchemaString("number"))),
            "integer" => Map(("type", new SchemaString("integer"))),
            "boolean" => Map(("type", new SchemaString("boolean"))),
            "object" => Map(("type", new SchemaString("object"))),
            "null" => Map(("type", new SchemaString("null"))),
            // unknown/any/void/never 等无法确定形状：保持 opaque，绝不猜字段。
            _ => null,
        };

        private static SchemaMap? BuildNumberLiteral(string raw)
        {
            return double.TryParse(
                raw,
                System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture,
                out var value)
                ? Map(("type", new SchemaString("number")), ("const", new SchemaNumber(value)))
                : null;
        }

        private SchemaMap? BuildArray(TsArray array, int depth, HashSet<string> resolving)
        {
            var items = BuildNode(array.Element, depth + 1, resolving);
            var schema = Map(("type", new SchemaString("array")));
            if (items is not null)
            {
                schema.Add("items", items);
            }

            return schema;
        }

        private SchemaMap? BuildObject(IReadOnlyList<TsMember> members, int depth, HashSet<string> resolving)
        {
            var properties = new SchemaMap();
            var required = new SchemaArray();
            foreach (var property in members.OfType<TsProperty>().Take(MaxPropertiesPerObject))
            {
                if (!IsSafeWireName(property.Name))
                {
                    continue;
                }

                var schema = BuildNode(property.Type, depth + 1, resolving);
                if (schema is null)
                {
                    // 字段类型不可确定：整段省略，避免把 unknown 变成可编辑/可展示的假字段。
                    continue;
                }

                ApplyDoc(schema, property.Doc);
                properties.Add(property.Name, schema);
                if (!property.Optional && !IsNullable(property.Type))
                {
                    required.Add(new SchemaString(property.Name));
                }
            }

            var result = Map(("type", new SchemaString("object")));
            if (properties.Entries.Count > 0)
            {
                result.Add("properties", properties);
            }

            if (required.Items.Count > 0)
            {
                result.Add("required", required);
            }

            return result;
        }

        private SchemaValue? BuildUnion(TsUnion union, int depth, HashSet<string> resolving)
        {
            var nonNull = union.Members.Where(member => member is not TsNull).ToArray();
            if (nonNull.Length > 0 && nonNull.All(member => member is TsLiteralString))
            {
                var values = nonNull
                    .OfType<TsLiteralString>()
                    .Select(literal => literal.Value)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();
                return Map(
                    ("type", new SchemaString("string")),
                    ("enum", new SchemaArray(values.Select(value => (SchemaValue)new SchemaString(value)).ToArray())));
            }

            var schemas = new List<SchemaValue>();
            foreach (var member in nonNull)
            {
                var schema = BuildNode(member, depth + 1, resolving);
                if (schema is not null)
                {
                    schemas.Add(schema);
                }
            }

            if (schemas.Count == 0)
            {
                return null;
            }

            if (schemas.Count == 1)
            {
                return schemas[0];
            }

            var oneOf = schemas.All(schema => schema is SchemaMap map && map.Has("properties"));
            return Map((oneOf ? "oneOf" : "anyOf", new SchemaArray(schemas.ToArray())));
        }

        private SchemaValue? BuildIntersection(TsIntersection intersection, int depth, HashSet<string> resolving)
        {
            var schemas = intersection.Members
                .Select(member => BuildNode(member, depth + 1, resolving))
                .Where(schema => schema is not null)
                .ToArray();
            if (schemas.Length == 0)
            {
                return null;
            }

            if (schemas.Length == 1)
            {
                return schemas[0];
            }

            if (schemas.All(schema => schema is SchemaMap map && map.Has("properties")))
            {
                var properties = new SchemaMap();
                var required = new SchemaArray();
                foreach (var schema in schemas)
                {
                    var map = (SchemaMap)schema!;
                    if (map.Get("properties") is SchemaMap objectProperties)
                    {
                        foreach (var property in objectProperties.Entries)
                        {
                            properties.Add(property.Key, property.Value);
                        }
                    }

                    if (map.Get("required") is SchemaArray objectRequired)
                    {
                        foreach (var item in objectRequired.Items.OfType<SchemaString>())
                        {
                            if (!required.Items.OfType<SchemaString>().Any(
                                    existing => string.Equals(existing.Value, item.Value, StringComparison.Ordinal)))
                            {
                                required.Add(new SchemaString(item.Value));
                            }
                        }
                    }
                }

                var merged = Map(("type", new SchemaString("object")));
                if (properties.Entries.Count > 0)
                {
                    merged.Add("properties", properties);
                }

                if (required.Items.Count > 0)
                {
                    merged.Add("required", required);
                }

                return merged;
            }

            return Map(("allOf", new SchemaArray(schemas!)));
        }

        private SchemaValue? BuildReference(string name, int depth, HashSet<string> resolving)
        {
            if (string.Equals(name, "Date", StringComparison.Ordinal))
            {
                return Map(("type", new SchemaString("string")), ("format", new SchemaString("date-time")));
            }

            if (store.TryGetAlias(name, out var alias))
            {
                if (!resolving.Add(name))
                {
                    return null;
                }

                try
                {
                    return BuildNode(alias, depth + 1, resolving);
                }
                finally
                {
                    resolving.Remove(name);
                }
            }

            if (store.GetInterface(name) is { } declaration)
            {
                if (!resolving.Add(name))
                {
                    return null;
                }

                try
                {
                    return BuildObject(store.ResolveInterfaceMembers(declaration), depth + 1, resolving);
                }
                finally
                {
                    resolving.Remove(name);
                }
            }

            // 未在本包声明的外部类型（如从依赖 import 的类型）：不跨包解析、不猜形状。
            AddDiagnostic(diagnostics, UnsupportedSyntaxDiagnostic);
            return null;
        }

        private SchemaValue? BuildGeneric(TsGeneric generic, int depth, HashSet<string> resolving)
        {
            switch (generic.Name)
            {
                case "Promise":
                case "RemoteResult":
                case "Readonly":
                    return generic.Args.Count == 1 ? BuildNode(generic.Args[0], depth + 1, resolving) : null;
                case "Array":
                case "ReadonlyArray":
                {
                    if (generic.Args.Count != 1)
                    {
                        return null;
                    }

                    var array = Map(("type", new SchemaString("array")));
                    var items = BuildNode(generic.Args[0], depth + 1, resolving);
                    if (items is not null)
                    {
                        array.Add("items", items);
                    }

                    return array;
                }
                case "Record" when generic.Args.Count == 2:
                {
                    var values = BuildNode(generic.Args[1], depth + 1, resolving);
                    var schema = Map(("type", new SchemaString("object")));
                    if (values is not null)
                    {
                        schema.Add("additionalProperties", values);
                    }

                    return schema;
                }
                case "Partial" when generic.Args.Count == 1:
                {
                    var inner = BuildNode(generic.Args[0], depth + 1, resolving);
                    if (inner is SchemaMap obj)
                    {
                        obj.Remove("required");
                    }

                    return inner;
                }
                default:
                    AddDiagnostic(diagnostics, UnsupportedSyntaxDiagnostic);
                    return null;
            }
        }

        private static bool IsNullable(TsType type) => type switch
        {
            TsNull => true,
            TsUnion union => union.Members.Any(member => member is TsNull),
            _ => false,
        };

        private static void ApplyDoc(SchemaValue schema, string? doc)
        {
            if (schema is not SchemaMap obj || string.IsNullOrWhiteSpace(doc))
            {
                return;
            }

            foreach (var rawLine in doc.Split('\n'))
            {
                var line = rawLine.Trim().TrimStart('*').Trim();
                if (!line.StartsWith('@'))
                {
                    continue;
                }

                var space = line.IndexOf(' ');
                if (space <= 1)
                {
                    continue;
                }

                var tag = line[..space];
                var value = line[(space + 1)..].Trim();
                if (value.Length == 0 || value.Length > MaxDocLength)
                {
                    continue;
                }

                switch (tag)
                {
                    case "@pattern":
                        obj.Add("pattern", new SchemaString(value));
                        break;
                    case "@format":
                        obj.Add("format", new SchemaString(value));
                        break;
                    case "@minimum" when double.TryParse(value, out var minimum):
                        obj.Add("minimum", new SchemaNumber(minimum));
                        break;
                    case "@maximum" when double.TryParse(value, out var maximum):
                        obj.Add("maximum", new SchemaNumber(maximum));
                        break;
                    case "@default":
                        obj.Add("default", ParseDefault(value));
                        break;
                }
            }
        }

        private static SchemaValue ParseDefault(string value)
        {
            if (bool.TryParse(value, out var boolean))
            {
                return new SchemaBool(boolean);
            }

            if (double.TryParse(value, out var number))
            {
                return new SchemaNumber(number);
            }

            return string.Equals(value, "null", StringComparison.Ordinal)
                ? new SchemaNull()
                : new SchemaString(value);
        }

        private static SchemaMap Map(params (string Key, SchemaValue Value)[] entries)
        {
            var map = new SchemaMap();
            foreach (var (key, value) in entries)
            {
                map.Add(key, value);
            }

            return map;
        }

        private static void WriteValue(Utf8JsonWriter writer, SchemaValue value)
        {
            switch (value)
            {
                case SchemaMap map:
                    writer.WriteStartObject();
                    foreach (var entry in map.Entries)
                    {
                        writer.WritePropertyName(entry.Key);
                        WriteValue(writer, entry.Value);
                    }

                    writer.WriteEndObject();
                    break;
                case SchemaArray array:
                    writer.WriteStartArray();
                    foreach (var item in array.Items)
                    {
                        WriteValue(writer, item);
                    }

                    writer.WriteEndArray();
                    break;
                case SchemaString text:
                    writer.WriteStringValue(text.Value);
                    break;
                case SchemaNumber number:
                    writer.WriteNumberValue(number.Value);
                    break;
                case SchemaBool boolean:
                    writer.WriteBooleanValue(boolean.Value);
                    break;
                case SchemaNull:
                    writer.WriteNullValue();
                    break;
                default:
                    writer.WriteNullValue();
                    break;
            }
        }
    }

    private abstract class SchemaValue;

    private sealed class SchemaMap : SchemaValue
    {
        public List<KeyValuePair<string, SchemaValue>> Entries { get; } = [];

        public void Add(string key, SchemaValue value)
        {
            Remove(key);
            Entries.Add(new KeyValuePair<string, SchemaValue>(key, value));
        }

        public void Remove(string key) => Entries.RemoveAll(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));

        public bool Has(string key) => Entries.Any(entry => string.Equals(entry.Key, key, StringComparison.Ordinal));

        public SchemaValue? Get(string key) =>
            Entries.FirstOrDefault(entry => string.Equals(entry.Key, key, StringComparison.Ordinal)).Value;
    }

    private sealed class SchemaArray(params SchemaValue[] items) : SchemaValue
    {
        public List<SchemaValue> Items { get; } = [.. items];

        public void Add(SchemaValue item) => Items.Add(item);
    }

    private sealed class SchemaString(string value) : SchemaValue
    {
        public string Value { get; } = value;
    }

    private sealed class SchemaNumber(double value) : SchemaValue
    {
        public double Value { get; } = value;
    }

    private sealed class SchemaBool(bool value) : SchemaValue
    {
        public bool Value { get; } = value;
    }

    private sealed class SchemaNull : SchemaValue
    {
    }

    private sealed class DtsParseException : Exception
    {
    }

    private enum TokenKind
    {
        Identifier,
        String,
        Number,
        Punctuation,
        Doc,
        End,
    }

    private readonly record struct DtsToken(TokenKind Kind, string Text);

    /// <summary>只做词法切分：注释不进入语法，JSDoc 作为成员注解保留。</summary>
    private sealed class DtsLexer(string source)
    {
        private int _position;

        public List<DtsToken> Tokenize()
        {
            var tokens = new List<DtsToken>();
            while (_position < source.Length)
            {
                var current = source[_position];
                if (char.IsWhiteSpace(current))
                {
                    _position++;
                    continue;
                }

                if (current == '/' && Peek(1) == '/')
                {
                    while (_position < source.Length && source[_position] is not '\n')
                    {
                        _position++;
                    }

                    continue;
                }

                if (current == '/' && Peek(1) == '*')
                {
                    var isDoc = Peek(2) == '*';
                    var content = ReadBlockComment();
                    if (isDoc)
                    {
                        tokens.Add(new DtsToken(TokenKind.Doc, content));
                    }

                    continue;
                }

                if (current is '\'' or '"')
                {
                    tokens.Add(new DtsToken(TokenKind.String, ReadString(current)));
                    continue;
                }

                if (char.IsAsciiLetter(current) || current is '_' or '$')
                {
                    var start = _position;
                    while (_position < source.Length &&
                           (char.IsAsciiLetterOrDigit(source[_position]) || source[_position] is '_' or '$'))
                    {
                        _position++;
                    }

                    tokens.Add(new DtsToken(TokenKind.Identifier, source[start.._position]));
                    continue;
                }

                if (char.IsAsciiDigit(current) ||
                    (current == '.' && char.IsAsciiDigit(Peek(1))))
                {
                    var start = _position;
                    _position++;
                    while (_position < source.Length &&
                           (char.IsAsciiDigit(source[_position]) ||
                            source[_position] is '.' or 'e' or 'E' or '+' or '-'))
                    {
                        _position++;
                    }

                    tokens.Add(new DtsToken(TokenKind.Number, source[start.._position]));
                    continue;
                }

                tokens.Add(new DtsToken(TokenKind.Punctuation, current.ToString()));
                _position++;
            }

            tokens.Add(new DtsToken(TokenKind.End, string.Empty));
            return tokens;
        }

        private char Peek(int offset) =>
            _position + offset < source.Length ? source[_position + offset] : '\0';

        private string ReadBlockComment()
        {
            var start = _position + 2;
            var end = source.IndexOf("*/", start, StringComparison.Ordinal);
            if (end < 0)
            {
                _position = source.Length;
                return source[start..];
            }

            var content = source[start..end];
            _position = end + 2;
            if (content.StartsWith('*'))
            {
                content = content[1..];
            }

            return content;
        }

        private string ReadString(char quote)
        {
            _position++;
            var builder = new StringBuilder();
            while (_position < source.Length)
            {
                var current = source[_position++];
                if (current == quote)
                {
                    break;
                }

                if (current != '\\' || _position >= source.Length)
                {
                    builder.Append(current);
                    continue;
                }

                var escaped = source[_position++];
                builder.Append(escaped switch
                {
                    'n' => '\n',
                    'r' => '\r',
                    't' => '\t',
                    '\\' => '\\',
                    '\'' => '\'',
                    '"' => '"',
                    'u' when _position + 4 <= source.Length &&
                             int.TryParse(source.AsSpan(_position, 4), System.Globalization.NumberStyles.HexNumber,
                                 System.Globalization.CultureInfo.InvariantCulture, out var code) => AppendUnicode(code, ref _position),
                    _ => escaped,
                });
            }

            return builder.ToString();
        }

        private static char AppendUnicode(int code, ref int position)
        {
            position += 4;
            return (char)code;
        }
    }

    /// <summary>
    /// 受限语法解析器。顶层只接受 interface / type / declare module / global；遇到函数、常量、
    /// import/export 列表等一律跳过，不把它们当成可调用契约。
    /// </summary>
    private sealed class DtsParser
    {
        private readonly List<DtsToken> _tokens;
        private readonly List<string> _diagnostics;
        private int _index;
        private int _lastDocIndex = -1;
        private int _advanceCount;

        public DtsParser(string source, List<string> diagnostics)
        {
            _tokens = new DtsLexer(source).Tokenize();
            _diagnostics = diagnostics;
        }

        public FileDeclarations ParseFile()
        {
            var declarations = new FileDeclarations();
            try
            {
                ParseTopLevel(declarations, stopAtClosingBrace: false);
            }
            catch (DtsParseException)
            {
                AddDiagnostic(_diagnostics, ParseIncompleteDiagnostic);
            }

            return declarations;
        }

        private void ParseTopLevel(FileDeclarations declarations, bool stopAtClosingBrace)
        {
            while (!AtEnd)
            {
                if (stopAtClosingBrace && PeekText("}"))
                {
                    Advance();
                    return;
                }

                if (PeekKind(TokenKind.Doc))
                {
                    _lastDocIndex = _index;
                    Advance();
                    continue;
                }

                if (MatchIdentifier("export"))
                {
                    continue;
                }

                if (PeekIdentifier("declare") && PeekIdentifier("module", 1))
                {
                    Advance();
                    Advance();
                    ParseModule(declarations);
                    continue;
                }

                if (PeekIdentifier("declare") && PeekIdentifier("global", 1))
                {
                    Advance();
                    Advance();
                    if (MatchText("{"))
                    {
                        ParseTopLevel(declarations, stopAtClosingBrace: true);
                    }

                    continue;
                }

                if (MatchIdentifier("declare"))
                {
                    // declare const/function/class 等没有可派生契约，整条跳过。
                    SkipStatement();
                    continue;
                }

                if (PeekIdentifier("interface"))
                {
                    Advance();
                    ParseInterface(declarations);
                    continue;
                }

                if (PeekIdentifier("type"))
                {
                    if (PeekText("{", 1))
                    {
                        // export type { ... } from ...
                        SkipStatement();
                        continue;
                    }

                    Advance();
                    ParseTypeAlias(declarations);
                    continue;
                }

                if (PeekIdentifier("import"))
                {
                    SkipStatement();
                    continue;
                }

                // 顶层多余的 } 直接消费：SkipStatement 在 } 上会原地返回，必须由这里推进。
                if (MatchText("}"))
                {
                    continue;
                }

                if (MatchText("{"))
                {
                    SkipBalanced("{", "}");
                    continue;
                }

                SkipStatement();
            }

            if (stopAtClosingBrace)
            {
                throw new DtsParseException();
            }
        }

        private void ParseModule(FileDeclarations declarations)
        {
            if (PeekKind(TokenKind.String))
            {
                Advance();
            }
            else if (PeekKind(TokenKind.Identifier))
            {
                Advance();
                while (MatchText("."))
                {
                    ExpectIdentifier();
                }
            }

            if (!MatchText("{"))
            {
                SkipStatement();
                return;
            }

            ParseTopLevel(declarations, stopAtClosingBrace: true);
        }

        private void ParseInterface(FileDeclarations declarations)
        {
            var name = ExpectIdentifier();
            if (PeekText("<"))
            {
                SkipBalanced("<", ">");
            }

            var declaration = new InterfaceDeclaration(name);
            if (MatchIdentifier("extends"))
            {
                do
                {
                    var baseName = ExpectIdentifier();
                    while (MatchText("."))
                    {
                        baseName = ExpectIdentifier();
                    }

                    if (PeekText("<"))
                    {
                        SkipBalanced("<", ">");
                    }

                    declaration.BaseNames.Add(baseName);
                }
                while (MatchText(","));
            }

            if (!MatchText("{"))
            {
                SkipStatement();
                declarations.Interfaces.Add(declaration);
                return;
            }

            declaration.Members.AddRange(ParseMembers());
            declarations.Interfaces.Add(declaration);
        }

        private void ParseTypeAlias(FileDeclarations declarations)
        {
            var name = ExpectIdentifier();
            if (PeekText("<"))
            {
                SkipBalanced("<", ">");
            }

            if (!MatchText("="))
            {
                SkipStatement();
                return;
            }

            var type = ParseType();
            while (MatchText(";"))
            {
            }

            declarations.Aliases.Add((name, type));
        }

        private List<TsMember> ParseMembers()
        {
            var members = new List<TsMember>();
            while (!AtEnd && !PeekText("}"))
            {
                while (PeekKind(TokenKind.Doc))
                {
                    _lastDocIndex = _index;
                    Advance();
                }

                var doc = TakeDoc();
                if (MatchText(";") || MatchText(","))
                {
                    continue;
                }

                if (MatchText("readonly"))
                {
                    // readonly 只是可变性修饰，不改变 wire 形状。
                }

                if (PeekText("[") || PeekText("(") || PeekText("<"))
                {
                    SkipToMemberEnd();
                    continue;
                }

                var name = ReadMemberName();
                if (name is "new" or "get" or "set" or "constructor")
                {
                    SkipToMemberEnd();
                    continue;
                }

                var optional = MatchText("?");
                if (PeekText("(") || PeekText("<"))
                {
                    var parameters = ParseParameters();
                    if (!MatchText(":"))
                    {
                        SkipToMemberEnd();
                        continue;
                    }

                    var returnType = ParseType();
                    members.Add(new TsMethod(name, parameters, returnType, doc));
                }
                else if (MatchText(":"))
                {
                    var type = ParseType();
                    members.Add(new TsProperty(name, type, optional, doc));
                }
                else
                {
                    SkipToMemberEnd();
                    continue;
                }

                MatchText(";");
                MatchText(",");
            }

            if (!MatchText("}"))
            {
                AddDiagnostic(_diagnostics, ParseIncompleteDiagnostic);
            }

            return members;
        }

        private List<TsParameter> ParseParameters()
        {
            var parameters = new List<TsParameter>();
            if (MatchText("<"))
            {
                // 方法级泛型参数跳过，参数类型仍按受限子集解析。
                SkipBalanced("<", ">");
            }

            if (!MatchText("("))
            {
                throw new DtsParseException();
            }

            while (!AtEnd && !PeekText(")"))
            {
                while (PeekKind(TokenKind.Doc))
                {
                    _lastDocIndex = _index;
                    Advance();
                }

                var doc = TakeDoc();
                var rest = MatchText("...");
                string name;
                if (PeekKind(TokenKind.Identifier) || PeekKind(TokenKind.String))
                {
                    name = Advance().Text;
                }
                else
                {
                    // 解构参数不是受支持的公开 wire 形状：跳过该参数。
                    SkipToDelimiter(",", ")");
                    MatchText(",");
                    continue;
                }

                var optional = MatchText("?");
                TsType type = new TsUnsupported("missing_type");
                if (MatchText(":"))
                {
                    type = ParseType();
                }

                if (MatchText("="))
                {
                    SkipToDelimiter(",", ")");
                }

                parameters.Add(new TsParameter(name, type, optional, rest, doc));
                if (!MatchText(","))
                {
                    break;
                }
            }

            if (!MatchText(")"))
            {
                AddDiagnostic(_diagnostics, ParseIncompleteDiagnostic);
            }

            return parameters;
        }

        private TsType ParseType()
        {
            while (PeekKind(TokenKind.Doc))
            {
                Advance();
            }

            MatchText("|");
            var members = new List<TsType> { ParseIntersection() };
            while (MatchText("|"))
            {
                members.Add(ParseIntersection());
            }

            return members.Count == 1 ? members[0] : new TsUnion(members);
        }

        private TsType ParseIntersection()
        {
            var members = new List<TsType> { ParsePostfix() };
            while (MatchText("&"))
            {
                members.Add(ParsePostfix());
            }

            return members.Count == 1 ? members[0] : new TsIntersection(members);
        }

        private TsType ParsePostfix()
        {
            var type = ParsePrimary();
            while (PeekText("["))
            {
                Advance();
                if (MatchText("]"))
                {
                    type = new TsArray(type);
                    continue;
                }

                // 索引访问 / 元组不是可无损投影的数组形状：跳过并标记不支持。
                SkipUntilClosing("]");
                type = new TsUnsupported("indexed_access");
            }

            return type;
        }

        private TsType ParsePrimary()
        {
            while (PeekKind(TokenKind.Doc))
            {
                Advance();
            }

            if (MatchText("readonly"))
            {
                return ParsePrimary();
            }

            if (MatchText("{"))
            {
                return new TsObject(ParseMembers());
            }

            if (MatchText("("))
            {
                var inner = ParseType();
                ExpectText(")");
                return inner;
            }

            if (PeekText("["))
            {
                SkipBalanced("[", "]");
                return new TsUnsupported("tuple");
            }

            if (PeekKind(TokenKind.String))
            {
                return new TsLiteralString(Advance().Text);
            }

            if (PeekKind(TokenKind.Number))
            {
                return new TsLiteralNumber(Advance().Text);
            }

            if (MatchText("-") && PeekKind(TokenKind.Number))
            {
                return new TsLiteralNumber(string.Concat("-", Advance().Text));
            }

            if (PeekKind(TokenKind.Identifier))
            {
                var name = Advance().Text;
                switch (name)
                {
                    case "true":
                    case "false":
                        return new TsPrimitive("boolean");
                    case "null":
                        return new TsNull();
                    case "string":
                    case "number":
                    case "integer":
                    case "boolean":
                    case "object":
                    case "unknown":
                    case "any":
                    case "void":
                    case "never":
                        return new TsPrimitive(name);
                    case "undefined":
                        return new TsUnsupported("undefined");
                    case "keyof":
                    case "typeof":
                    case "unique":
                    case "infer":
                        // 不支持的类型运算符：只跳过其后的单个类型名，保留外围 <> / ; 定界符，
                        // 避免把泛型层级一起吞掉。
                        if (PeekKind(TokenKind.Identifier) || PeekKind(TokenKind.String))
                        {
                            Advance();
                        }

                        return new TsUnsupported(name);
                }

                if (PeekText("<"))
                {
                    Advance();
                    var args = new List<TsType>();
                    while (!AtEnd && !PeekText(">"))
                    {
                        args.Add(ParseType());
                        if (!MatchText(","))
                        {
                            break;
                        }
                    }

                    ExpectText(">");
                    return new TsGeneric(name, args);
                }

                return new TsRef(name);
            }

            Advance();
            return new TsUnsupported("unexpected_token");
        }

        private string ReadMemberName()
        {
            if (PeekKind(TokenKind.Identifier) || PeekKind(TokenKind.String))
            {
                return Advance().Text;
            }

            Advance();
            return string.Empty;
        }

        private string? TakeDoc()
        {
            if (_lastDocIndex >= 0 && _lastDocIndex == _index - 1)
            {
                var doc = _tokens[_lastDocIndex].Text;
                _lastDocIndex = -1;
                return doc;
            }

            return null;
        }

        private void SkipStatement()
        {
            while (!AtEnd)
            {
                var token = Current;
                if (token.Kind == TokenKind.Doc)
                {
                    Advance();
                    continue;
                }

                if (token.Text == "{")
                {
                    SkipBalanced("{", "}");
                    continue;
                }

                if (token.Text == ";")
                {
                    Advance();
                    return;
                }

                if (token.Text == "}")
                {
                    return;
                }

                if (token.Text is "(" or "[")
                {
                    SkipBalanced(token.Text, token.Text == "(" ? ")" : "]");
                    continue;
                }

                Advance();
            }
        }

        private void SkipToMemberEnd()
        {
            while (!AtEnd)
            {
                if (PeekText(";"))
                {
                    Advance();
                    return;
                }

                if (PeekText(",") || PeekText("}"))
                {
                    return;
                }

                if (PeekText("{") || PeekText("[") || PeekText("(") || PeekText("<"))
                {
                    SkipBalanced(Current.Text, Current.Text switch
                    {
                        "{" => "}",
                        "[" => "]",
                        "(" => ")",
                        _ => ">",
                    });
                    continue;
                }

                Advance();
            }
        }

        private void SkipToDelimiter(string first, string second)
        {
            while (!AtEnd && !PeekText(first) && !PeekText(second))
            {
                if (PeekText("{") || PeekText("[") || PeekText("(") || PeekText("<"))
                {
                    SkipBalanced(Current.Text, Current.Text switch
                    {
                        "{" => "}",
                        "[" => "]",
                        "(" => ")",
                        _ => ">",
                    });
                    continue;
                }

                Advance();
            }
        }

        private void SkipUntilClosing(string close)
        {
            var depth = 1;
            while (!AtEnd && depth > 0)
            {
                if (PeekText(close))
                {
                    depth--;
                    Advance();
                    continue;
                }

                Advance();
            }
        }

        private void SkipBalanced(string open, string close)
        {
            if (!MatchText(open))
            {
                return;
            }

            var depth = 1;
            while (!AtEnd && depth > 0)
            {
                if (PeekText(open))
                {
                    depth++;
                    Advance();
                    continue;
                }

                if (PeekText(close))
                {
                    depth--;
                    Advance();
                    continue;
                }

                Advance();
            }

            if (depth > 0)
            {
                AddDiagnostic(_diagnostics, ParseIncompleteDiagnostic);
            }
        }

        private bool AtEnd => Current.Kind == TokenKind.End;

        private DtsToken Current => _tokens[Math.Min(_index, _tokens.Count - 1)];

        private DtsToken Advance()
        {
            // 防御性上限：任何异常声明都不能让解析器无限消费 token。
            if (++_advanceCount > 1_000_000)
            {
                throw new DtsParseException();
            }

            var token = Current;
            if (_index < _tokens.Count - 1)
            {
                _index++;
            }

            return token;
        }

        private bool PeekKind(TokenKind kind) => Current.Kind == kind;

        private bool PeekText(string text, int offset = 0)
        {
            var index = _index + offset;
            return index < _tokens.Count && _tokens[index].Text == text;
        }

        private bool PeekIdentifier(string identifier, int offset = 0)
        {
            var index = _index + offset;
            return index < _tokens.Count &&
                   _tokens[index].Kind == TokenKind.Identifier &&
                   string.Equals(_tokens[index].Text, identifier, StringComparison.Ordinal);
        }

        private bool MatchText(string text)
        {
            if (!PeekText(text))
            {
                return false;
            }

            Advance();
            return true;
        }

        private bool MatchIdentifier(string identifier)
        {
            if (!PeekIdentifier(identifier))
            {
                return false;
            }

            Advance();
            return true;
        }

        private string ExpectIdentifier()
        {
            if (!PeekKind(TokenKind.Identifier))
            {
                throw new DtsParseException();
            }

            return Advance().Text;
        }

        private void ExpectText(string text)
        {
            if (!MatchText(text))
            {
                throw new DtsParseException();
            }
        }
    }
}
