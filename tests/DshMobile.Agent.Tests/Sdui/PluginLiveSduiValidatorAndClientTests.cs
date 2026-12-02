using System.Text.Json;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
/// ADR-0047 切片 3.5：Live SDUI 校验器 L1–L6、发现声明规整与 Host 侧客户端的单元测试。
/// 覆盖合法放行与各类 fail-closed 反向用例，并锁定稳定诊断键。
/// </summary>
public sealed class PluginLiveSduiValidatorAndClientTests
{
    private const string PackageName = "dsh-live-demo";

    /// <summary>L1：inline 数据源在 Live 上下文中合法时应放行。</summary>
    [Fact]
    public void Validate_InlineSource_InLiveContext_Passes()
    {
        var document = CreateDocument(sources: [InlineSource()]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L1：inline 数据源缺少 data 时必须拒绝。</summary>
    [Fact]
    public void Validate_InlineSource_MissingData_Rejected()
    {
        var document = CreateDocument(
            sources:
            [
                new SduiDataSource
                {
                    Id = "inlineData",
                    Kind = SduiDataSourceKinds.Inline,
                    AutoLoad = true,
                },
            ]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        AssertRejected(result, "data");
    }

    /// <summary>L1：inline 数据超过 128 KiB 时必须拒绝。</summary>
    [Fact]
    public void Validate_InlineSource_Over128KiB_Rejected()
    {
        var oversized = JsonSerializer.SerializeToElement(new string('a', LiveSduiDiagnostics.MaxInlineDataBytes));
        var document = CreateDocument(sources: [InlineSource(oversized)]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        AssertRejected(result, "字节上限");
    }

    /// <summary>L1：inline 混用 endpoint/namespace/refreshIntervalSec 或关闭 autoLoad 时必须拒绝。</summary>
    [Fact]
    public void Validate_InlineSource_MixedLocalFields_Rejected()
    {
        var document = CreateDocument(
            sources:
            [
                new SduiDataSource
                {
                    Id = "inlineData",
                    Kind = SduiDataSourceKinds.Inline,
                    Data = ParseElement("""{"value":1}"""),
                    Endpoint = "demoLive/read",
                    Namespace = "demo-live",
                    RefreshIntervalSec = 30,
                    AutoLoad = false,
                },
            ]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains(".endpoint", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains(".namespace", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("refreshIntervalSec", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains("autoLoad", StringComparison.Ordinal));
    }

    /// <summary>L1：inline 数据源在静态上下文中必须拒绝。</summary>
    [Fact]
    public void Validate_InlineSource_InStaticContext_Rejected()
    {
        var document = CreateDocument(sources: [InlineSource()]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: false);

        AssertRejected(result, "只允许在 Live 上下文中使用");
    }

    /// <summary>L1：rpc 与 settings 数据源携带 data 时必须拒绝。</summary>
    [Fact]
    public void Validate_RpcAndSettingsSources_WithData_Rejected()
    {
        var rpcDocument = CreateDocument(
            sources:
            [
                new SduiDataSource
                {
                    Id = "rpcData",
                    Kind = SduiDataSourceKinds.Rpc,
                    Endpoint = "demoLive/read",
                    Data = ParseElement("""{"value":1}"""),
                },
            ]);
        var settingsDocument = CreateDocument(
            sources:
            [
                new SduiDataSource
                {
                    Id = "settingsData",
                    Kind = SduiDataSourceKinds.Settings,
                    Namespace = "demo-live",
                    Data = ParseElement("""{"value":1}"""),
                },
            ]);

        AssertRejected(PluginSduiValidator.Validate(rpcDocument), "data 只允许出现在 inline");
        AssertRejected(PluginSduiValidator.Validate(settingsDocument), "data 只允许出现在 inline");
    }

    /// <summary>L2：live_dispatch 动作在静态文档中必须拒绝。</summary>
    [Fact]
    public void Validate_LiveDispatchAction_InStaticContext_Rejected()
    {
        var document = CreateDocument(actions: [LiveDispatchAction()]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: false);

        AssertRejected(result, "只允许在 Live 上下文中使用");
    }

    /// <summary>L2：live_dispatch 动作在 Live 上下文中合法时应放行。</summary>
    [Fact]
    public void Validate_LiveDispatchAction_InLiveContext_Passes()
    {
        var document = CreateDocument(actions: [LiveDispatchAction()]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L2：live_dispatch 混用 endpoint/url/fields 等本地动作字段时必须拒绝。</summary>
    [Fact]
    public void Validate_LiveDispatchAction_MixedLocalFields_Rejected()
    {
        var document = CreateDocument(
            actions:
            [
                new SduiActionSpec
                {
                    Id = "submit",
                    Kind = SduiActionKinds.LiveDispatch,
                    Endpoint = "demoLive/read",
                    Url = "https://example.com",
                    Fields = [new SduiFormField { Key = "name", Label = "名称", Type = SduiFormFieldTypes.Text }],
                    StateKey = "draft",
                },
            ]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains(".endpoint", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains(".url", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains(".fields", StringComparison.Ordinal));
        Assert.Contains(result.Errors, error => error.Contains(".stateKey", StringComparison.Ordinal));
    }

    /// <summary>L2：open_form.SubmitAction 指向 live_dispatch 在 Live 上下文中合法。</summary>
    [Fact]
    public void Validate_OpenFormSubmitAction_TargetingLiveDispatch_PassesInLiveContext()
    {
        var document = CreateDocument(
            actions:
            [
                new SduiActionSpec
                {
                    Id = "editForm",
                    Kind = SduiActionKinds.OpenForm,
                    Title = "编辑",
                    Fields = [new SduiFormField { Key = "name", Label = "名称", Type = SduiFormFieldTypes.Text }],
                    SubmitAction = "submit",
                },
                LiveDispatchAction(),
            ]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: true);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L2：open_form.SubmitAction 指向 live_dispatch 在静态上下文中必须拒绝。</summary>
    [Fact]
    public void Validate_OpenFormSubmitAction_TargetingLiveDispatch_RejectedInStaticContext()
    {
        var document = CreateDocument(
            actions:
            [
                new SduiActionSpec
                {
                    Id = "editForm",
                    Kind = SduiActionKinds.OpenForm,
                    Title = "编辑",
                    Fields = [new SduiFormField { Key = "name", Label = "名称", Type = SduiFormFieldTypes.Text }],
                    SubmitAction = "submit",
                },
                LiveDispatchAction(),
            ]);

        var result = PluginSduiValidator.Validate(document, allowLiveContext: false);

        AssertRejected(result, "live_dispatch");
    }

    /// <summary>L3：合法的 Live 发现声明应放行。</summary>
    [Theory]
    [InlineData("demoLive")]
    [InlineData("demo-live")]
    [InlineData("demo_live")]
    public void ValidateLiveDiscovery_ValidDescriptor_Passes(string liveNamespace)
    {
        var discovery = new SduiLiveDiscoveryDescriptor(liveNamespace, LiveSduiDiagnostics.ProtocolVersion, "/");

        var result = PluginSduiValidator.ValidateLiveDiscovery(discovery);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L3：protocolVersion 不为 1 时必须拒绝。</summary>
    [Fact]
    public void ValidateLiveDiscovery_WrongProtocolVersion_Rejected()
    {
        var discovery = new SduiLiveDiscoveryDescriptor("demoLive", 2, "/");

        var result = PluginSduiValidator.ValidateLiveDiscovery(discovery);

        AssertRejected(result, "protocolVersion");
    }

    /// <summary>L3：保留命名空间不得作为 Live 扩展命名空间。</summary>
    [Theory]
    [InlineData("sduiDescribe")]
    [InlineData("pluginManager")]
    [InlineData("settings")]
    [InlineData("session")]
    public void ValidateLiveDiscovery_ReservedNamespace_Rejected(string liveNamespace)
    {
        var discovery = new SduiLiveDiscoveryDescriptor(liveNamespace, LiveSduiDiagnostics.ProtocolVersion, "/");

        var result = PluginSduiValidator.ValidateLiveDiscovery(discovery);

        AssertRejected(result, "不是允许的插件扩展命名空间");
    }

    /// <summary>L4：合法 Live 路由应放行。</summary>
    [Theory]
    [InlineData("/")]
    [InlineData("/accounts/new")]
    [InlineData("/a_b/c-d.e")]
    public void ValidateLiveRoute_ValidRoute_Passes(string route)
    {
        var result = PluginSduiValidator.ValidateLiveRoute(route);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L4：路径穿越、缺少前导斜杠、空白或控制字符路由必须拒绝。</summary>
    [Theory]
    [InlineData("/../etc/passwd")]
    [InlineData("accounts/new")]
    [InlineData("/accounts new")]
    [InlineData("/accounts\nnew")]
    public void ValidateLiveRoute_InvalidRoute_Rejected(string route)
    {
        var result = PluginSduiValidator.ValidateLiveRoute(route);

        Assert.False(result.IsValid);
    }

    /// <summary>L4：超过 128 字符的路由必须拒绝。</summary>
    [Fact]
    public void ValidateLiveRoute_TooLong_Rejected()
    {
        var route = string.Concat("/", new string('a', LiveSduiDiagnostics.MaxRouteLength));

        var result = PluginSduiValidator.ValidateLiveRoute(route);

        AssertRejected(result, "长度");
    }

    /// <summary>L5：包名一致、含 inline 数据源的合法一屏响应应放行。</summary>
    [Fact]
    public void ValidateLiveScreen_ValidScreen_Passes()
    {
        var screen = CreateScreen();

        var result = PluginSduiValidator.ValidateLiveScreen(screen, PackageName);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L5：屏幕文档包名与发现包名不一致时必须拒绝。</summary>
    [Fact]
    public void ValidateLiveScreen_CrossPackage_Rejected()
    {
        var screen = CreateScreen(documentPackage: "other-package");

        var result = PluginSduiValidator.ValidateLiveScreen(screen, PackageName);

        AssertRejected(result, "pluginPackage");
    }

    /// <summary>L5：缺少 stateToken 时必须拒绝。</summary>
    [Fact]
    public void ValidateLiveScreen_MissingStateToken_Rejected()
    {
        var screen = CreateScreen() with { StateToken = string.Empty };

        var result = PluginSduiValidator.ValidateLiveScreen(screen, PackageName);

        AssertRejected(result, "stateToken");
    }

    /// <summary>L6：合法的 dispatch 响应应放行。</summary>
    [Fact]
    public void ValidateLiveDispatchResponse_ValidResponse_Passes()
    {
        var response = new LiveSduiDispatchResponse(
            LiveSduiOutcomes.Ok,
            Effect: new LiveSduiEffect(LiveSduiEffectKinds.Push, "/details"));

        var result = PluginSduiValidator.ValidateLiveDispatchResponse(response, PackageName);

        Assert.True(result.IsValid, string.Join("；", result.Errors));
    }

    /// <summary>L6：非法 outcome 必须拒绝。</summary>
    [Fact]
    public void ValidateLiveDispatchResponse_InvalidOutcome_Rejected()
    {
        var response = new LiveSduiDispatchResponse("unknown");

        var result = PluginSduiValidator.ValidateLiveDispatchResponse(response, PackageName);

        AssertRejected(result, "outcome");
    }

    /// <summary>L6：非法 effect.kind 必须拒绝。</summary>
    [Fact]
    public void ValidateLiveDispatchResponse_InvalidEffectKind_Rejected()
    {
        var response = new LiveSduiDispatchResponse(
            LiveSduiOutcomes.Ok,
            Effect: new LiveSduiEffect("teleport"));

        var result = PluginSduiValidator.ValidateLiveDispatchResponse(response, PackageName);

        AssertRejected(result, "effect.kind");
    }

    /// <summary>L6：push 效果缺少 route 必须拒绝。</summary>
    [Fact]
    public void ValidateLiveDispatchResponse_PushWithoutRoute_Rejected()
    {
        var response = new LiveSduiDispatchResponse(
            LiveSduiOutcomes.Ok,
            Effect: new LiveSduiEffect(LiveSduiEffectKinds.Push));

        var result = PluginSduiValidator.ValidateLiveDispatchResponse(response, PackageName);

        AssertRejected(result, "必须提供 route");
    }

    /// <summary>L6：effect.screen 本身不合法时必须拒绝。</summary>
    [Fact]
    public void ValidateLiveDispatchResponse_InvalidEffectScreen_Rejected()
    {
        var response = new LiveSduiDispatchResponse(
            LiveSduiOutcomes.Ok,
            Effect: new LiveSduiEffect(
                LiveSduiEffectKinds.Replace,
                Screen: CreateScreen(documentPackage: "other-package")));

        var result = PluginSduiValidator.ValidateLiveDispatchResponse(response, PackageName);

        AssertRejected(result, "pluginPackage");
    }

    /// <summary>发现声明规整：合法 liveSdui 应透传并去除两端空白。</summary>
    [Fact]
    public void PluginContract_FromDescribe_ValidLiveSdui_IsNormalized()
    {
        var describe = new SduiDescribeResult
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            Package = PackageName,
            LiveSdui = new SduiLiveDiscoveryDescriptor(" demoLive ", 1, "/accounts"),
        };

        var contract = PluginContract.FromDescribe(describe, PackageName);

        Assert.NotNull(contract.LiveSdui);
        Assert.Equal("demoLive", contract.LiveSdui!.Namespace);
        Assert.Equal(1, contract.LiveSdui.ProtocolVersion);
        Assert.Equal("/accounts", contract.LiveSdui.InitialRoute);
    }

    /// <summary>发现声明规整：非法 liveSdui 必须被忽略，按不支持 Live 处理。</summary>
    [Fact]
    public void PluginContract_FromDescribe_InvalidLiveSdui_IsIgnored()
    {
        var reservedNamespace = new SduiDescribeResult
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            Package = PackageName,
            LiveSdui = new SduiLiveDiscoveryDescriptor("settings", 1, "/"),
        };
        var wrongVersion = new SduiDescribeResult
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            Package = PackageName,
            LiveSdui = new SduiLiveDiscoveryDescriptor("demoLive", 2, "/"),
        };

        Assert.Null(PluginContract.FromDescribe(reservedNamespace, PackageName).LiveSdui);
        Assert.Null(PluginContract.FromDescribe(wrongVersion, PackageName).LiveSdui);
    }

    /// <summary>客户端：正常 render 应调用 namespace/render 并返回屏幕。</summary>
    [Fact]
    public async Task RenderAsync_ValidResponse_ReturnsScreen()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Serialize(CreateScreen()))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.True(outcome.IsOk);
        Assert.Equal("demoLive/render", gateway.LastEndpoint);
        Assert.Equal("/", gateway.LastArgs.GetProperty("route").GetString());
        Assert.Equal("state-token-1", outcome.Value!.StateToken);
    }

    /// <summary>客户端：正常 dispatch 应调用 namespace/dispatch 并返回结果。</summary>
    [Fact]
    public async Task DispatchAsync_ValidResponse_ReturnsResponse()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(
                    Serialize(new LiveSduiDispatchResponse(
                        LiveSduiOutcomes.Ok,
                        Effect: new LiveSduiEffect(LiveSduiEffectKinds.Noop))))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "state-token-1"));

        Assert.True(outcome.IsOk);
        Assert.Equal("demoLive/dispatch", gateway.LastEndpoint);
        Assert.Equal("submit", gateway.LastArgs.GetProperty("actionId").GetString());
        Assert.Equal(LiveSduiOutcomes.Ok, outcome.Value!.Outcome);
    }

    /// <summary>客户端：render 的 wire 字段必须是 packageName，绝不能出现 ESM 保留字 package。</summary>
    [Fact]
    public async Task RenderAsync_SerializesPackageName_NotPackage()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(Outcome<JsonElement>.Ok(Serialize(CreateScreen()))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(
            ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.True(outcome.IsOk);
        Assert.True(gateway.LastArgs.TryGetProperty("packageName", out var wirePackage));
        Assert.Equal(PackageName, wirePackage.GetString());
        Assert.False(gateway.LastArgs.TryGetProperty("package", out _));
    }

    /// <summary>客户端：dispatch 的 wire 字段必须是 packageName，绝不能出现 ESM 保留字 package。</summary>
    [Fact]
    public async Task DispatchAsync_SerializesPackageName_NotPackage()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(
                    Serialize(new LiveSduiDispatchResponse(
                        LiveSduiOutcomes.Ok,
                        Effect: new LiveSduiEffect(LiveSduiEffectKinds.Noop))))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "state-token-1"));

        Assert.True(outcome.IsOk);
        Assert.True(gateway.LastArgs.TryGetProperty("packageName", out var wirePackage));
        Assert.Equal(PackageName, wirePackage.GetString());
        Assert.False(gateway.LastArgs.TryGetProperty("package", out _));
    }

    /// <summary>
    /// 客户端：render 与 dispatch 的 wire 字段都必须是 packageName，绝不能出现 ESM 保留字 package。
    /// 使用同一个伪网关连续调用，逐次检查网关实际收到的实参。
    /// </summary>
    [Fact]
    public async Task RenderAndDispatchRequests_SerializePackageNameInsteadOfReservedKeyword()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (endpoint, _, _) => endpoint.EndsWith("/render", StringComparison.Ordinal)
                ? Task.FromResult(Outcome<JsonElement>.Ok(Serialize(CreateScreen())))
                : Task.FromResult(
                    Outcome<JsonElement>.Ok(
                        Serialize(new LiveSduiDispatchResponse(
                            LiveSduiOutcomes.Ok,
                            Effect: new LiveSduiEffect(LiveSduiEffectKinds.Noop))))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var renderOutcome = await client.RenderAsync(
            ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.True(renderOutcome.IsOk);
        AssertPackageNameWireArg(gateway.LastArgs);

        var dispatchOutcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "state-token-1"));

        Assert.True(dispatchOutcome.IsOk);
        AssertPackageNameWireArg(gateway.LastArgs);
    }

    /// <summary>客户端：网关返回超时失败时应归一为 LiveTimeout。</summary>
    [Fact]
    public async Task RenderAsync_GatewayTimeout_MapsLiveTimeout()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Timeout, "gateway/timeout")),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.Timeout, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveTimeout, outcome.Error.DiagnosticKey);
        Assert.True(outcome.Error.Retryable);
    }

    /// <summary>客户端：内部硬超时（外部未取消的取消异常）应映射为 LiveTimeout。</summary>
    [Fact]
    public async Task RenderAsync_InternalCancellation_MapsLiveTimeout()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = static (_, _, _) => throw new OperationCanceledException(),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.Timeout, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveTimeout, outcome.Error.DiagnosticKey);
    }

    /// <summary>客户端：无法反序列化的 render 响应应映射为 LiveInvalidDocument。</summary>
    [Fact]
    public async Task RenderAsync_InvalidJson_MapsInvalidDocument()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(ParseElement("\"not-a-screen\""))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        AssertInvalidDocument(outcome.Error);
    }

    /// <summary>客户端：跨包的 render 响应应映射为 LiveInvalidDocument。</summary>
    [Fact]
    public async Task RenderAsync_CrossPackage_MapsInvalidDocument()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(Serialize(CreateScreen(documentPackage: "other-package")))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        AssertInvalidDocument(outcome.Error);
    }

    /// <summary>客户端：校验失败的 render 响应应映射为 LiveInvalidDocument。</summary>
    [Fact]
    public async Task RenderAsync_ValidationFailure_MapsInvalidDocument()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(Serialize(CreateScreen() with { ProtocolVersion = 2 }))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        AssertInvalidDocument(outcome.Error);
    }

    /// <summary>客户端：普通 render 失败应映射为 LiveRenderFailed。</summary>
    [Fact]
    public async Task RenderAsync_OrdinaryFailure_MapsRenderFailed()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "demo/unavailable")),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.RenderAsync(ValidDiscovery(), new LiveSduiRenderRequest(PackageName, "/"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.Unavailable, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveRenderFailed, outcome.Error.DiagnosticKey);
    }

    /// <summary>客户端：dispatch 响应为 conflict 时应映射为 LiveDispatchConflict。</summary>
    [Fact]
    public async Task DispatchAsync_ConflictOutcome_MapsLiveDispatchConflict()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(Serialize(new LiveSduiDispatchResponse(LiveSduiOutcomes.Conflict)))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "stale-token"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.StaleRequest, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveDispatchConflict, outcome.Error.DiagnosticKey);
    }

    /// <summary>客户端：网关返回陈旧请求失败时同样映射为 LiveDispatchConflict。</summary>
    [Fact]
    public async Task DispatchAsync_StaleGatewayFailure_MapsLiveDispatchConflict()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.StaleRequest, "demo/stale")),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "stale-token"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.StaleRequest, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveDispatchConflict, outcome.Error.DiagnosticKey);
    }

    /// <summary>客户端：dispatch 响应结构非法（非法 outcome）应映射为 LiveInvalidDocument。</summary>
    [Fact]
    public async Task DispatchAsync_InvalidResponse_MapsInvalidDocument()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Ok(Serialize(new LiveSduiDispatchResponse("unknown")))),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "state-token-1"));

        AssertInvalidDocument(outcome.Error);
    }

    /// <summary>客户端：普通 dispatch 失败应映射为 LiveRenderFailed。</summary>
    [Fact]
    public async Task DispatchAsync_OrdinaryFailure_MapsRenderFailed()
    {
        var gateway = new FakePluginExtensionGateway
        {
            Handler = (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "demo/unavailable")),
        };
        var client = new PluginLiveSduiClient(gateway);

        var outcome = await client.DispatchAsync(
            ValidDiscovery(),
            new LiveSduiDispatchRequest(PackageName, "/", "submit", "state-token-1"));

        Assert.False(outcome.IsOk);
        Assert.Equal(DshFailureCode.Unavailable, outcome.Error!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveRenderFailed, outcome.Error.DiagnosticKey);
    }

    /// <summary>构造合法的 Live 发现声明。</summary>
    private static SduiLiveDiscoveryDescriptor ValidDiscovery() =>
        new("demoLive", LiveSduiDiagnostics.ProtocolVersion, "/");

    /// <summary>构造只含必要字段的合法文档，便于聚焦单个校验规则。</summary>
    private static PluginSduiDocument CreateDocument(
        string documentPackage = PackageName,
        IReadOnlyList<SduiDataSource>? sources = null,
        IReadOnlyList<SduiActionSpec>? actions = null) =>
        new()
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = documentPackage,
            PluginVersion = "1.0.0",
            Title = "Live 演示",
            Sources = sources ?? [],
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "home",
                    Label = "首页",
                    Blocks = [],
                },
            ],
            Actions = actions ?? [],
        };

    /// <summary>构造合法的 inline 数据源。</summary>
    private static SduiDataSource InlineSource(JsonElement? data = null) =>
        new()
        {
            Id = "inlineData",
            Kind = SduiDataSourceKinds.Inline,
            Data = data ?? ParseElement("""{"value":1}"""),
            AutoLoad = true,
        };

    /// <summary>构造合法的 live_dispatch 动作。</summary>
    private static SduiActionSpec LiveDispatchAction() =>
        new()
        {
            Id = "submit",
            Kind = SduiActionKinds.LiveDispatch,
        };

    /// <summary>构造合法的 Live 一屏响应；默认文档内含 inline 数据源以验证 Live 上下文。</summary>
    private static LiveSduiScreenResponse CreateScreen(string documentPackage = PackageName) =>
        new(
            LiveSduiDiagnostics.ProtocolVersion,
            "/",
            "Live 演示",
            "state-token-1",
            CreateDocument(documentPackage, sources: [InlineSource()]));

    /// <summary>按源生成上下文序列化 Live 模型，供伪网关返回 JsonElement。</summary>
    private static JsonElement Serialize(LiveSduiScreenResponse value) =>
        JsonSerializer.SerializeToElement(value, PluginSduiJsonContext.Default.LiveSduiScreenResponse);

    private static JsonElement Serialize(LiveSduiDispatchResponse value) =>
        JsonSerializer.SerializeToElement(value, PluginSduiJsonContext.Default.LiveSduiDispatchResponse);

    /// <summary>解析测试用 JSON 文本为独立的 JsonElement。</summary>
    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>断言网关实参含 packageName（值等于包名）且不含 ESM 保留字 package 属性。</summary>
    private static void AssertPackageNameWireArg(JsonElement args)
    {
        Assert.True(args.TryGetProperty("packageName", out var wirePackage));
        Assert.Equal(PackageName, wirePackage.GetString());
        Assert.False(args.TryGetProperty("package", out _));
    }

    /// <summary>断言校验失败且错误列表中包含指定片段。</summary>
    private static void AssertRejected(SduiValidationResult result, string fragment)
    {
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, error => error.Contains(fragment, StringComparison.Ordinal));
    }

    /// <summary>断言失败被归一为 LiveInvalidDocument 且使用非成功失败码。</summary>
    private static void AssertInvalidDocument(DshFailure? failure)
    {
        Assert.NotNull(failure);
        Assert.Equal(DshFailureCode.InvalidState, failure!.Code);
        Assert.Equal(LiveSduiDiagnostics.LiveInvalidDocument, failure.DiagnosticKey);
    }

    /// <summary>只实现扩展 RPC 调用的伪网关，按测试注入的处理器返回结果。</summary>
    private sealed class FakePluginExtensionGateway : IPluginExtensionGateway
    {
        public Func<string, JsonElement, CancellationToken, Task<Outcome<JsonElement>>> Handler { get; init; } =
            static (_, _, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Unsupported, "test/unavailable"));

        public string? LastEndpoint { get; private set; }

        public JsonElement LastArgs { get; private set; }

        public Task<Outcome<JsonElement>> InvokePluginRpcAsync(
            string endpoint,
            JsonElement args,
            CancellationToken ct = default)
        {
            LastEndpoint = endpoint;
            LastArgs = args;
            return Handler(endpoint, args, ct);
        }

        public Task<Outcome<SduiDescribeResult>> DescribePluginContractAsync(
            string packageName,
            CancellationToken ct = default) =>
            Task.FromResult(Outcome<SduiDescribeResult>.Fail(DshFailureCode.Unsupported));
    }
}
