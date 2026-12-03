#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
///     ADR-0038 输入 B：<c>.d.ts</c> 受限语法子集解析的单元测试。
///     用 <c>dsh-opencode-go@0.5.2</c> 的结构等价声明锁定真实形状，并覆盖畸形、缺失命名空间、
///     不可确定类型与 describe/.d.ts 合并边界（describe 的 wire 永远是权威）。
/// </summary>
public sealed class PluginDtsContractReaderTests
{
    private const string PackageName = "dsh-opencode-go";
    private const string PackageVersion = "0.5.2";

    [Fact]
    public void Parse_OpenCodeGo052EquivalentDeclarations_ExtractsAllSevenEndpoints()
    {
        var result = Parse(SduiDtsFixtures.OpenCodeGo052Contracts);

        Assert.True(result.FoundTypertNamespace);
        Assert.Empty(result.Diagnostics);
        Assert.Equal
            (
             new[]
             {
                 "opencodeGoModels/read",
                 "opencodeGoModels/probe",
                 "opencodeGoUsage/read",
                 "opencodeGoUsage/readAccount",
                 "opencodeGoAccounts/execute",
                 "opencodeGoAnalytics/read",
                 "opencodeGoAnalytics/exportCsv"
             },
             result.Contract.Endpoints.Select(endpoint => endpoint.Endpoint).ToArray()
            );

        Assert.All(result.Contract.Endpoints, endpoint => Assert.NotNull(endpoint.Result));

        var models = Assert.Single
            (
             result.Contract.Endpoints,
             endpoint => endpoint.Endpoint == "opencodeGoModels/read"
            );
        Assert.Equal(JsonValueKind.Object, models.Result!.Value.ValueKind);
        var modelItems = models.Result.Value.GetProperty("properties")
                               .GetProperty("models")
                               .GetProperty("items");
        Assert.Equal("object", modelItems.GetProperty("type").GetString());
        Assert.Equal
            ("string", modelItems.GetProperty("properties").GetProperty("name").GetProperty("type").GetString());
        Assert.Equal("string", modelItems.GetProperty("properties").GetProperty("id").GetProperty("type").GetString());

        var readAccount = Assert.Single
            (
             result.Contract.Endpoints,
             endpoint => endpoint.Endpoint == "opencodeGoUsage/readAccount"
            );
        var reference = Assert.Single(readAccount.Parameters);
        Assert.Equal("ref", reference.Name);
        Assert.Equal("ref", reference.Wire);
        Assert.False(reference.Opaque);
        Assert.True(reference.Required);
        Assert.Equal("string", reference.JsonSchema!.Value.GetProperty("type").GetString());

        var analytics = Assert.Single
            (
             result.Contract.Endpoints,
             endpoint => endpoint.Endpoint == "opencodeGoAnalytics/read"
            );
        var query = Assert.Single(analytics.Parameters);
        Assert.Equal("query", query.Wire);
        Assert.False(query.Opaque);
        var querySchema = query.JsonSchema!.Value;
        Assert.Equal
            (
             new[] { "accountRef", "range" },
             querySchema.GetProperty("required").EnumerateArray().Select(item => item.GetString()).ToArray()
            );
        Assert.Equal
            (
             new[] { "today", "7d", "30d", "90d" },
             querySchema.GetProperty("properties").GetProperty("range").GetProperty("enum")
                        .EnumerateArray().Select(item => item.GetString()).ToArray()
            );
        Assert.False(querySchema.GetProperty("properties").TryGetProperty("signal", out _));

        var analyticsReport = analytics.Result!.Value;
        Assert.Equal
            (
             "object",
             analyticsReport.GetProperty("properties").GetProperty("totals").GetProperty("type").GetString()
            );
        Assert.Equal
            (
             "array",
             analyticsReport.GetProperty("properties").GetProperty("byModel").GetProperty("type").GetString()
            );
        Assert.Equal
            (
             "string",
             analyticsReport.GetProperty("properties").GetProperty("byModel")
                            .GetProperty("items").GetProperty("properties").GetProperty("provider").GetProperty
                                 ("type").GetString()
            );
    }

    [Fact]
    public void Parse_NoTypertNamespace_ReportsMissingPublicDeclaration()
    {
        var result = Parse
            (
             """
             export interface SomeConfig {
               enabled: boolean;
             }
             """
            );

        Assert.False(result.FoundTypertNamespace);
        Assert.Empty(result.Contract.Endpoints);
        Assert.Contains("dts_typert_namespace_missing", result.Diagnostics);
    }

    [Fact]
    public void Parse_MalformedDeclarations_DoesNotThrowOrInventEndpoints()
    {
        var result = Parse
            (
             """
             declare module '@deepseek-ai/dsh-typert-protocol' {
               interface TypertRemoteNamespaceMap {
                 opencodeGoModels: {
             """
            );

        Assert.Contains("dts_parse_incomplete", result.Diagnostics);
        Assert.Empty(result.Contract.Endpoints);
    }

    [Fact]
    public void Parse_UnsupportedTypes_KeepEndpointAndParameterOpaque()
    {
        var result = Parse
            (
             """
             declare module '@deepseek-ai/dsh-typert-protocol' {
               interface TypertRemoteNamespaceMap {
                 demo: {
                   read(blob: unknown): Promise<RemoteResult<keyof SomeConfig>>;
                 };
               }
             }

             interface SomeConfig {
               enabled: boolean;
             }
             """
            );

        var endpoint = Assert.Single(result.Contract.Endpoints);
        Assert.Equal("demo/read", endpoint.Endpoint);
        Assert.Null(endpoint.Result);
        Assert.Equal("dts_result_schema_unavailable", endpoint.ResultSchemaError);

        var parameter = Assert.Single(endpoint.Parameters);
        Assert.True(parameter.Opaque);
        Assert.Null(parameter.JsonSchema);
        Assert.Contains("dts_parameter_schema_unavailable", result.Diagnostics);
    }

    [Fact]
    public void Parse_JsDocPatternAndBounds_AreProjectedIntoJsonSchema()
    {
        var result = Parse
            (
             """
             declare module '@deepseek-ai/dsh-typert-protocol' {
               interface TypertRemoteNamespaceMap {
                 demo: {
                   read(): Promise<RemoteResult<DemoResult>>;
                 };
               }
             }

             interface DemoResult {
               /**
                * @pattern ^[a-z]+$
                * @minimum 1
                * @maximum 9
                */
               name: string;
             }
             """
            );

        var endpoint = Assert.Single(result.Contract.Endpoints);
        var name = endpoint.Result!.Value.GetProperty("properties").GetProperty("name");
        Assert.Equal("^[a-z]+$", name.GetProperty("pattern").GetString());
        Assert.Equal(1, name.GetProperty("minimum").GetInt32());
        Assert.Equal(9, name.GetProperty("maximum").GetInt32());
    }

    [Fact]
    public void Enrich_OnlyFillsMissingSchemasAndKeepsDescribeWireAuthority()
    {
        var describe = new PluginContract
        {
            SchemaVersion = 1,
            Package = PackageName,
            Version = PackageVersion,
            Endpoints =
            [
                new PluginContractEndpoint
                {
                    Namespace = "opencodeGoUsage",
                    Method = "readAccount",
                    Parameters =
                    [
                        new PluginContractParameter
                        {
                            Name = "ref",
                            Wire = "account",
                            Required = true,
                            Opaque = true,
                            JsonSchemaError = "codec_has_no_json_schema"
                        }
                    ]
                }
            ]
        };
        var dts = Parse
            (
             """
             declare module '@deepseek-ai/dsh-typert-protocol' {
               interface TypertRemoteNamespaceMap {
                 opencodeGoUsage: {
                   readAccount(ref: string): Promise<RemoteResult<Usage>>;
                 };
                 hiddenNamespace: {
                   read(): Promise<RemoteResult<Hidden>>;
                 };
               }
             }

             interface Usage { percent: number; }
             interface Hidden { value: string; }
             """
            ).Contract;

        var enriched = PluginDtsContractReader.Enrich(describe, dts, out var contributed);

        Assert.True(contributed);
        var endpoint = Assert.Single(enriched.Endpoints);
        Assert.Equal("opencodeGoUsage/readAccount", endpoint.Endpoint);
        var parameter = Assert.Single(endpoint.Parameters);
        Assert.Equal("account", parameter.Wire);
        Assert.True(parameter.Required);
        Assert.False(parameter.Opaque);
        Assert.Equal("string", parameter.JsonSchema!.Value.GetProperty("type").GetString());
        Assert.NotNull(endpoint.Result);
        Assert.DoesNotContain(enriched.Endpoints, item => item.Namespace == "hiddenNamespace");
    }

    private static PluginDtsParseResult Parse(string content)
    {
        return PluginDtsContractReader.Parse
            (
             [new PluginDtsSourceFile("lib/types/contracts.d.ts", content)],
             PackageName,
             PackageVersion
            );
    }
}
