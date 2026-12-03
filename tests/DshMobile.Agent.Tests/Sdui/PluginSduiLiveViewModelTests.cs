using System.Text.Json;
using DshMobile.Agent.Domain;
using DshMobile.Agent.Sdui;

namespace DshMobile.Agent.Tests.Sdui;

/// <summary>
/// ADR-0047 切片 4：Live SDUI 在 <see cref="PluginSduiViewModel"/> 中的运行态。
/// 覆盖 inline 直通、初始化诊断、dispatch 单飞、路由栈、冲突重刷、字段级错误与敏感字段保护。
/// 全部使用假网关，不执行任何真实插件代码。
/// </summary>
public sealed class PluginSduiLiveViewModelTests
{
    private const string PackageName = "dsh-live-demo";
    private const string LiveNamespace = "demoLive";
    private const string RenderEndpoint = LiveNamespace + "/render";
    private const string DispatchEndpoint = LiveNamespace + "/dispatch";

    /// <summary>inline 源随 Live 文档一次性到达：直接渲染，不触发 RPC 或 settings。</summary>
    [Fact]
    public async Task InitializeAsync_InlineSource_RendersDirectlyWithoutRpcOrSettings()
    {
        var gateway = new FakeLiveGateway();
        await using var viewModel = new PluginSduiViewModel(gateway);
        var document = CreateDocument(
            actions: [],
            blocks:
            [
                new SduiBlockSpec
                {
                    Type = SduiBlockTypes.KeyValueList,
                    Title = "内联数据",
                    Items =
                    [
                        new SduiMetricOrKvItem
                        {
                            Label = "值",
                            ValueBind = "sources.live.value",
                        },
                    ],
                },
            ],
            inlineData: ParseElement("""{"value":"直通"}"""));

        await viewModel.InitializeAsync(document, "inline:test");

        Assert.Equal(0, gateway.Endpoints.Count);
        Assert.Equal(0, gateway.DescribeSettingsCalls);
        var list = Assert.Single(viewModel.State.RenderItems.OfType<SduiKeyValueListRenderItem>());
        Assert.Contains(list.Items, item => item.Label == "值" && item.ValueText == "直通");
    }

    /// <summary>Live 初始化成功：进入 Live 模式、路由为 /、不能返回，且 DocumentSource 为空。</summary>
    [Fact]
    public async Task InitializeLiveAsync_Success_SetsLiveStateWithoutWritingCache()
    {
        using var cache = new TempDirectory();
        var cacheDirectory = Path.Combine(cache.Path, "sdui-cache");
        Directory.CreateDirectory(cacheDirectory);

        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) => Task.FromResult(endpoint == RenderEndpoint
                ? Outcome<JsonElement>.Ok(Serialize(CreateScreen("/", "token-root", [LiveAction("submit")])))
                : Outcome<JsonElement>.Fail(DshFailureCode.Unsupported, "test/unexpected")),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);

        var outcome = await viewModel.InitializeLiveAsync(PackageName, Discovery());

        Assert.True(outcome.IsOk, outcome.Error?.DiagnosticKey);
        Assert.True(viewModel.State.IsLiveMode);
        Assert.False(viewModel.State.CanNavigateBack);
        Assert.Equal("/", viewModel.State.LiveRoute);
        Assert.Null(viewModel.State.DocumentSource);
        Assert.Equal(1, gateway.RenderCount);
        Assert.Equal(0, gateway.DescribeSettingsCalls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(cacheDirectory));
    }

    /// <summary>非法发现声明必须 fail-closed，且不发起任何 render。</summary>
    [Fact]
    public async Task InitializeLiveAsync_InvalidDiscovery_PublishesInvalidDocument()
    {
        var gateway = new FakeLiveGateway();
        await using var viewModel = new PluginSduiViewModel(gateway);

        var outcome = await viewModel.InitializeLiveAsync(
            PackageName,
            new SduiLiveDiscoveryDescriptor("settings", LiveSduiDiagnostics.ProtocolVersion, "/"));

        Assert.False(outcome.IsOk);
        Assert.Equal(LiveSduiDiagnostics.LiveInvalidDocument, outcome.Error!.DiagnosticKey);
        Assert.False(viewModel.State.IsLiveMode);
        Assert.Null(viewModel.State.LiveRoute);
        Assert.Empty(gateway.Endpoints);
    }

    /// <summary>render 超时必须暴露稳定 LiveTimeout 诊断并退出 Live 模式。</summary>
    [Fact]
    public async Task InitializeLiveAsync_RenderTimeout_PublishesLiveTimeout()
    {
        var gateway = new FakeLiveGateway
        {
            Handler = (_, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Timeout, LiveSduiDiagnostics.LiveTimeout)),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);

        var outcome = await viewModel.InitializeLiveAsync(PackageName, Discovery());

        Assert.False(outcome.IsOk);
        Assert.Equal(LiveSduiDiagnostics.LiveTimeout, outcome.Error!.DiagnosticKey);
        Assert.False(viewModel.State.IsLiveMode);
        Assert.Null(viewModel.State.LiveRoute);
        Assert.Equal(LiveSduiDiagnostics.LiveTimeout, viewModel.State.DiagnosticKey);
    }

    /// <summary>render 普通失败必须映射为 LiveRenderFailed，不伪造首屏。</summary>
    [Fact]
    public async Task InitializeLiveAsync_RenderFailure_PublishesLiveRenderFailed()
    {
        var gateway = new FakeLiveGateway
        {
            Handler = (_, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Unavailable, "demo/unavailable")),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);

        var outcome = await viewModel.InitializeLiveAsync(PackageName, Discovery());

        Assert.False(outcome.IsOk);
        Assert.Equal(LiveSduiDiagnostics.LiveRenderFailed, outcome.Error!.DiagnosticKey);
        Assert.False(viewModel.State.IsLiveMode);
        Assert.Null(viewModel.State.LiveRoute);
        Assert.Equal(LiveSduiDiagnostics.LiveRenderFailed, viewModel.State.DiagnosticKey);
    }

    /// <summary>并发第二次按钮点击必须立即返回 Busy，且只发出一次 dispatch。</summary>
    [Fact]
    public async Task InvokeButtonActionAsync_ConcurrentSecondClick_ReturnsBusyWithoutRepeatingDispatch()
    {
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) => Task.FromResult(endpoint == RenderEndpoint
                ? Outcome<JsonElement>.Ok(Serialize(CreateScreen("/", "token-root", [LiveAction("submit")])))
                : Outcome<JsonElement>.Ok(Serialize(
                    new LiveSduiDispatchResponse(LiveSduiOutcomes.Ok)))),
            DispatchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        var first = viewModel.InvokeButtonActionAsync("submit");
        await gateway.DispatchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await viewModel.InvokeButtonActionAsync("submit");

        Assert.False(second.IsOk);
        Assert.Equal(DshFailureCode.Busy, second.Error!.Code);
        Assert.Equal(PluginSduiViewModel.LiveDispatchBusyDiagnostic, second.Error.DiagnosticKey);
        Assert.Equal(1, gateway.DispatchCount);

        gateway.DispatchGate!.SetResult();
        var firstResult = await first;
        Assert.True(firstResult.IsOk, firstResult.Error?.DiagnosticKey);
    }

    /// <summary>表单并发提交必须立即返回 Busy，且在途请求结束后只发出一次 dispatch。</summary>
    [Fact]
    public async Task SubmitFormAsync_ConcurrentSecondSubmit_ReturnsBusyWithoutRepeatingDispatch()
    {
        var document = CreateDocument(
            actions:
            [
                OpenFormAction("open_form", "submit", "accountRef"),
                LiveAction("submit"),
            ]);
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) => Task.FromResult(endpoint == RenderEndpoint
                ? Outcome<JsonElement>.Ok(Serialize(CreateScreen("/", "token-root", document.Actions)))
                : Outcome<JsonElement>.Ok(Serialize(
                    new LiveSduiDispatchResponse(LiveSduiOutcomes.Ok)))),
            DispatchGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        await viewModel.InvokeButtonActionAsync("open_form");
        var pending = viewModel.State.PendingFormRequest;
        Assert.NotNull(pending);
        var values = new Dictionary<string, string>(StringComparer.Ordinal) { ["accountRef"] = "acct_1" };

        var first = viewModel.SubmitFormAsync(pending!, values);
        await gateway.DispatchEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = await viewModel.SubmitFormAsync(pending!, values);

        Assert.False(second.IsOk);
        Assert.Equal(DshFailureCode.Busy, second.Error!.Code);
        Assert.Equal(PluginSduiViewModel.LiveDispatchBusyDiagnostic, second.Error.DiagnosticKey);
        Assert.Equal(1, gateway.DispatchCount);

        gateway.DispatchGate!.SetResult();
        var firstResult = await first;
        Assert.True(firstResult.IsOk, firstResult.Error?.DiagnosticKey);
        Assert.Null(viewModel.State.PendingFormRequest);
    }

    /// <summary>push 入栈后可由 PopLiveRouteAsync 回退到上一屏，并同步 CanNavigateBack。</summary>
    [Fact]
    public async Task PushThenPopLiveRouteAsync_RestoresRootFrame()
    {
        var gateway = new FakeLiveGateway { Handler = CreateNavigationHandler() };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        var pushed = await viewModel.InvokeButtonActionAsync("push_detail");

        Assert.True(pushed.IsOk, pushed.Error?.DiagnosticKey);
        Assert.Equal("/detail", viewModel.State.LiveRoute);
        Assert.True(viewModel.State.CanNavigateBack);

        var popped = await viewModel.PopLiveRouteAsync();

        Assert.True(popped);
        Assert.Equal("/", viewModel.State.LiveRoute);
        Assert.False(viewModel.State.CanNavigateBack);
    }

    /// <summary>dispatch 返回 pop 或 pop_and_refresh 时都必须回到上一屏；后者会重新 render 根路由。</summary>
    [Fact]
    public async Task DispatchPopAndPopAndRefresh_RestoreRootRoute()
    {
        var gateway = new FakeLiveGateway { Handler = CreateNavigationHandler() };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        await viewModel.InvokeButtonActionAsync("push_detail");
        var popOutcome = await viewModel.InvokeButtonActionAsync("back");
        Assert.True(popOutcome.IsOk, popOutcome.Error?.DiagnosticKey);
        Assert.Equal("/", viewModel.State.LiveRoute);
        Assert.False(viewModel.State.CanNavigateBack);

        await viewModel.InvokeButtonActionAsync("push_detail");
        var beforeRefresh = gateway.RenderCount;
        var refreshOutcome = await viewModel.InvokeButtonActionAsync("remove");

        Assert.True(refreshOutcome.IsOk, refreshOutcome.Error?.DiagnosticKey);
        Assert.Equal("/", viewModel.State.LiveRoute);
        Assert.False(viewModel.State.CanNavigateBack);
        Assert.True(gateway.RenderCount > beforeRefresh, "pop_and_refresh 没有重新请求根路由。");
    }

    /// <summary>路由栈达到 5 层后继续 push 必须返回 LiveStackLimit，并保持当前页不变。</summary>
    [Fact]
    public async Task PushBeyondMaxDepth_ReturnsLiveStackLimitAndKeepsCurrentRoute()
    {
        var pushIndex = 0;
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, args) =>
            {
                if (endpoint == RenderEndpoint)
                {
                    var route = args.GetProperty("route").GetString() ?? "/";
                    return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                        CreateScreen(route, "token-" + route, [LiveAction("push")]))));
                }

                pushIndex++;
                return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                    new LiveSduiDispatchResponse(
                        LiveSduiOutcomes.Ok,
                        Effect: new LiveSduiEffect(LiveSduiEffectKinds.Push, $"/p{pushIndex}")))));
            },
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        for (var index = 1; index <= 4; index++)
        {
            var pushed = await viewModel.InvokeButtonActionAsync("push");
            Assert.True(pushed.IsOk, pushed.Error?.DiagnosticKey);
        }

        Assert.Equal("/p4", viewModel.State.LiveRoute);
        Assert.True(viewModel.State.CanNavigateBack);

        var limit = await viewModel.InvokeButtonActionAsync("push");

        Assert.False(limit.IsOk);
        Assert.Equal(LiveSduiDiagnostics.LiveStackLimit, limit.Error!.DiagnosticKey);
        Assert.Equal("/p4", viewModel.State.LiveRoute);
        Assert.True(viewModel.State.CanNavigateBack);
        Assert.Equal(LiveSduiDiagnostics.LiveStackLimit, viewModel.State.DiagnosticKey);
    }

    /// <summary>stateToken 冲突必须自动重刷当前路由，同时保留冲突诊断。</summary>
    [Fact]
    public async Task DispatchConflict_RefreshesCurrentRouteAndKeepsConflictDiagnostic()
    {
        var renderCount = 0;
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) =>
            {
                if (endpoint == RenderEndpoint)
                {
                    renderCount++;
                    return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                        CreateScreen("/", $"token-{renderCount}", [LiveAction("submit")]))));
                }

                return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                    new LiveSduiDispatchResponse(LiveSduiOutcomes.Conflict))));
            },
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());

        var outcome = await viewModel.InvokeButtonActionAsync("submit");

        Assert.False(outcome.IsOk);
        Assert.Equal(LiveSduiDiagnostics.LiveDispatchConflict, outcome.Error!.DiagnosticKey);
        Assert.Equal(LiveSduiDiagnostics.LiveDispatchConflict, viewModel.State.DiagnosticKey);
        Assert.Equal("/", viewModel.State.LiveRoute);
        Assert.Equal(2, gateway.RenderCount);
        Assert.True(renderCount >= 2);
    }

    /// <summary>validation_error 必须把字段错误回标到当前表单，并保持表单打开。</summary>
    [Fact]
    public async Task SubmitFormAsync_ValidationError_KeepsFormOpenAndShowsFieldErrors()
    {
        var document = CreateDocument(
            actions:
            [
                OpenFormAction("open_form", "submit", "accountRef"),
                LiveAction("submit"),
            ]);
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) => Task.FromResult(endpoint == RenderEndpoint
                ? Outcome<JsonElement>.Ok(Serialize(CreateScreen("/", "token-root", document.Actions)))
                : Outcome<JsonElement>.Ok(Serialize(new LiveSduiDispatchResponse(
                    LiveSduiOutcomes.ValidationError,
                    "请检查表单输入。",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["accountRef"] = "账号标识不合法。",
                    })))),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());
        await viewModel.InvokeButtonActionAsync("open_form");
        var pending = viewModel.State.PendingFormRequest;
        Assert.NotNull(pending);

        var outcome = await viewModel.SubmitFormAsync(
            pending!,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["accountRef"] = "acct_1" });

        Assert.False(outcome.IsOk);
        Assert.NotNull(viewModel.State.PendingFormRequest);
        Assert.NotNull(viewModel.State.FormFieldErrors);
        Assert.Equal("账号标识不合法。", viewModel.State.FormFieldErrors!["accountRef"]);
    }

    /// <summary>password / secret_input 的提交值不得进入状态快照或渲染项。</summary>
    [Fact]
    public async Task SubmitFormAsync_SecretFields_NeverEnterStateSnapshot()
    {
        const string password = "S3cr3t-P@ssw0rd-明文";
        const string apiKey = "key_secret_9f8e7d6c";
        var document = CreateDocument(
            actions:
            [
                OpenFormAction(
                    "open_form",
                    "save",
                    new[] { "password", "apiKey" },
                    fieldTypes: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["password"] = SduiFormFieldTypes.Password,
                        ["apiKey"] = SduiFormFieldTypes.SecretInput,
                    }),
                LiveAction("save"),
            ]);
        var gateway = new FakeLiveGateway
        {
            Handler = (endpoint, _) => Task.FromResult(endpoint == RenderEndpoint
                ? Outcome<JsonElement>.Ok(Serialize(CreateScreen("/", "token-root", document.Actions)))
                : Outcome<JsonElement>.Ok(Serialize(new LiveSduiDispatchResponse(
                    LiveSduiOutcomes.Ok,
                    "已保存。",
                    Effect: new LiveSduiEffect(LiveSduiEffectKinds.Noop))))),
        };
        await using var viewModel = new PluginSduiViewModel(gateway);
        await viewModel.InitializeLiveAsync(PackageName, Discovery());
        await viewModel.InvokeButtonActionAsync("open_form");
        var pending = viewModel.State.PendingFormRequest;
        Assert.NotNull(pending);

        var outcome = await viewModel.SubmitFormAsync(
            pending!,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["password"] = password,
                ["apiKey"] = apiKey,
            });

        Assert.True(outcome.IsOk, outcome.Error?.DiagnosticKey);
        Assert.Null(viewModel.State.PendingFormRequest);

        var stateJson = JsonSerializer.Serialize(viewModel.State);
        Assert.DoesNotContain(password, stateJson, StringComparison.Ordinal);
        Assert.DoesNotContain(apiKey, stateJson, StringComparison.Ordinal);

        var renderJson = string.Join(
            '\n',
            viewModel.State.RenderItems.Select(item => JsonSerializer.Serialize(item, item.GetType())));
        Assert.DoesNotContain(password, renderJson, StringComparison.Ordinal);
        Assert.DoesNotContain(apiKey, renderJson, StringComparison.Ordinal);
    }

    /// <summary>构造合法的 Live 发现声明。</summary>
    private static SduiLiveDiscoveryDescriptor Discovery() =>
        new(LiveNamespace, LiveSduiDiagnostics.ProtocolVersion, "/");

    /// <summary>构造包含一个 inline 源和单个页签的最小合法 Live 文档。</summary>
    private static PluginSduiDocument CreateDocument(
        IReadOnlyList<SduiActionSpec> actions,
        IReadOnlyList<SduiBlockSpec>? blocks = null,
        JsonElement? inlineData = null) =>
        new()
        {
            SchemaVersion = PluginSduiValidator.CurrentSchemaVersion,
            PluginPackage = PackageName,
            PluginVersion = "1.0.0",
            Title = "Live 测试",
            Sources =
            [
                new SduiDataSource
                {
                    Id = "live",
                    Kind = SduiDataSourceKinds.Inline,
                    Data = inlineData ?? ParseElement("""{}"""),
                    AutoLoad = true,
                },
            ],
            Tabs =
            [
                new SduiTabSpec
                {
                    Id = "home",
                    Label = "首页",
                    Blocks = blocks ??
                    [
                        new SduiBlockSpec
                        {
                            Type = SduiBlockTypes.StatusBanner,
                            Tone = "info",
                            Title = "Live 测试",
                        },
                    ],
                },
            ],
            Actions = actions,
        };

    /// <summary>构造合法的一屏 Live 响应。</summary>
    private static LiveSduiScreenResponse CreateScreen(
        string route,
        string stateToken,
        IReadOnlyList<SduiActionSpec> actions) =>
        new(
            LiveSduiDiagnostics.ProtocolVersion,
            route,
            "Live 测试",
            stateToken,
            CreateDocument(actions));

    /// <summary>构造一个无需本地字段约束的 live_dispatch 动作。</summary>
    private static SduiActionSpec LiveAction(string id) =>
        new()
        {
            Id = id,
            Kind = SduiActionKinds.LiveDispatch,
        };

    /// <summary>构造带字段与提交目标的最小 open_form 动作。</summary>
    private static SduiActionSpec OpenFormAction(
        string id,
        string submitAction,
        params string[] fieldKeys) =>
        OpenFormAction(
            id,
            submitAction,
            fieldKeys,
            new Dictionary<string, string>(StringComparer.Ordinal));

    private static SduiActionSpec OpenFormAction(
        string id,
        string submitAction,
        string[] fieldKeys,
        IReadOnlyDictionary<string, string> fieldTypes) =>
        new()
        {
            Id = id,
            Kind = SduiActionKinds.OpenForm,
            Title = "测试表单",
            Fields = fieldKeys.Select(key => new SduiFormField
            {
                Key = key,
                Label = key,
                Type = fieldTypes.TryGetValue(key, out var type) ? type : SduiFormFieldTypes.Text,
                Required = true,
                MaxLength = 512,
            }).ToArray(),
            SubmitAction = submitAction,
        };

    /// <summary>构造 push / pop / pop_and_refresh 的导航处理器。</summary>
    private static Func<string, JsonElement, Task<Outcome<JsonElement>>> CreateNavigationHandler() =>
        (endpoint, args) =>
        {
            if (endpoint == RenderEndpoint)
            {
                var route = args.GetProperty("route").GetString() ?? "/";
                IReadOnlyList<SduiActionSpec> actions = route == "/detail"
                    ? [LiveAction("back"), LiveAction("remove")]
                    : [LiveAction("push_detail")];
                return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                    CreateScreen(route, "token-" + route, actions))));
            }

            var actionId = args.GetProperty("actionId").GetString();
            LiveSduiEffect effect = actionId switch
            {
                "push_detail" => new LiveSduiEffect(LiveSduiEffectKinds.Push, "/detail"),
                "back" => new LiveSduiEffect(LiveSduiEffectKinds.Pop),
                "remove" => new LiveSduiEffect(LiveSduiEffectKinds.PopAndRefresh),
                _ => new LiveSduiEffect(LiveSduiEffectKinds.Noop),
            };
            return Task.FromResult(Outcome<JsonElement>.Ok(Serialize(
                new LiveSduiDispatchResponse(LiveSduiOutcomes.Ok, Effect: effect))));
        };

    /// <summary>按源生成上下文序列化 Live 模型，供伪网关返回 JsonElement。</summary>
    private static JsonElement Serialize(LiveSduiScreenResponse value) =>
        JsonSerializer.SerializeToElement(value, PluginSduiJsonContext.Default.LiveSduiScreenResponse);

    private static JsonElement Serialize(LiveSduiDispatchResponse value) =>
        JsonSerializer.SerializeToElement(value, PluginSduiJsonContext.Default.LiveSduiDispatchResponse);

    /// <summary>解析测试用 JSON 文本为独立 JsonElement。</summary>
    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>可自动清理的临时目录，用于证明 Live 初始化不写 sdui-cache。</summary>
    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                $"dshm-live-cache-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }

    /// <summary>
    /// 只实现扩展 RPC 与 settings describe 的假网关：记录调用次数，并可用
    /// <see cref="DispatchGate"/> 把 dispatch 阻塞在途，验证单飞锁。
    /// </summary>
    private sealed class FakeLiveGateway : DefaultDshGateway
    {
        private readonly Lock _sync = new();
        private readonly List<string> _endpoints = [];
        private int _describeSettingsCalls;

        public Func<string, JsonElement, Task<Outcome<JsonElement>>> Handler { get; init; } =
            static (_, _) => Task.FromResult(
                Outcome<JsonElement>.Fail(DshFailureCode.Unsupported, "test/unavailable"));

        public TaskCompletionSource? DispatchGate { get; init; }

        public TaskCompletionSource DispatchEntered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Endpoints
        {
            get
            {
                lock (_sync)
                {
                    return _endpoints.ToArray();
                }
            }
        }

        public int RenderCount => Endpoints.Count(endpoint => endpoint == RenderEndpoint);

        public int DispatchCount => Endpoints.Count(endpoint => endpoint == DispatchEndpoint);

        public int DescribeSettingsCalls => Volatile.Read(ref _describeSettingsCalls);

        public override async Task<Outcome<JsonElement>> InvokePluginRpcAsync(
            string endpoint,
            JsonElement args,
            CancellationToken ct = default)
        {
            lock (_sync)
            {
                _endpoints.Add(endpoint);
            }

            if (endpoint == DispatchEndpoint)
            {
                DispatchEntered.TrySetResult();
                if (DispatchGate is { } gate)
                {
                    await gate.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
            }

            return await Handler(endpoint, args).ConfigureAwait(false);
        }

        public override Task<Outcome<SettingsDescribeSnapshotView>> DescribeSettingsAsync(
            CancellationToken ct = default)
        {
            Interlocked.Increment(ref _describeSettingsCalls);
            return Task.FromResult(Outcome<SettingsDescribeSnapshotView>.Fail(DshFailureCode.Unavailable));
        }
    }
}
