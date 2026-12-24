#region

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DshMobile.Runtime.Hosting;

#endregion

namespace DshMobile.Runtime.Tests.Quality;

/// <summary>
///     切片 A 第 2 步纯托管门禁：
///     1. 静态扫描 <c>src/</c> 全部 C# 源码，禁止匿名类型宿主桥接载荷，并强制所有
///        <c>JsonSerializer.Serialize*</c> / <c>JsonSerializer.Deserialize*</c> 调用传入源生成上下文元数据；
///     2. 在无反射模拟 Full Trim 场景下覆盖全部宿主桥接 DTO 的源生成序列化，并通过反射检查
///        <c>PortalHostBridgeJsonContext</c> 上的 <c>[JsonSerializable]</c> 显式登记表，最后验证未登记类型严格抛出
///        <see cref="NotSupportedException" />。
/// </summary>
public sealed class ReleaseTrimSerializationGateTests
{
    private static readonly Regex AnonymousHostBridgePayloadRegex = new
    (
        @"PortalHostBridgeResult\s*\.\s*(?:Ok|Error)\s*\(\s*(?:data\s*:\s*)?new\s*\{",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex JsonSerializerInvocationRegex = new
    (
        @"\bJsonSerializer\s*\.\s*(?:Serialize|Deserialize)[A-Za-z0-9_]*\s*(?:<[^<>()]*>)?\s*\(",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex JsonContextDefaultRegex = new
    (
        @"\b\w*JsonContext\s*\.\s*Default\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex JsonTypeInfoTokenRegex = new
    (
        @"\bJsonTypeInfo\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    private static readonly Regex DataTypeInfoTokenRegex = new
    (
        @"\bdataTypeInfo\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant
    );

    [Fact]
    public void SourceProjects_NeverUseReflectionJsonSerializationOrAnonymousHostBridgePayloads()
    {
        var violations = new List<string>();
        var scannedFileCount = 0;
        var jsonSerializerCallCount = 0;
        string repoRoot = RepoLocator.FindRepoRoot();

        foreach (var file in RepoLocator.EnumerateSourceFiles("src"))
        {
            if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;

            scannedFileCount++;
            string relativePath = Path.GetRelativePath(repoRoot, file);
            (List<string> fileViolations, int fileJsonCallCount) = InspectSource(File.ReadAllText(file), relativePath);
            violations.AddRange(fileViolations);
            jsonSerializerCallCount += fileJsonCallCount;
        }

        Assert.True(scannedFileCount > 0, "未扫描到 src 下的任何 C# 源文件。");
        // 已知全仓合法调用共 7 处（含跨行调用）；下限断言可防止扫描器静默漏检。
        Assert.True
        (
            jsonSerializerCallCount >= 7,
            $"预期至少扫描到 7 处 JsonSerializer 调用，实际仅扫描到 {jsonSerializerCallCount} 处。"
        );
        Assert.True
        (
            violations.Count == 0,
            "源码门禁失败：" + Environment.NewLine + string.Join(Environment.NewLine, violations)
        );

        // 门禁自检：检测函数必须拦截匿名载荷调用，包括跨行写法。
        (List<string> anonymousViolations, _) = InspectSource
        (
            "PortalHostBridgeResult.Ok(new { unregistered = 1 });\n" +
            "PortalHostBridgeResult.Error(400, \"X\", \"y\");\n" +
            "PortalHostBridgeResult.Ok(\n    new\n    { unregistered = 1 });",
            "synthetic.cs"
        );
        Assert.NotEmpty(anonymousViolations);

        // 门禁自检：缺少源生成上下文元数据的序列化/反序列化调用与 new JsonSerializerOptions 必须被拦截。
        (List<string> missingMetadataViolations, int missingMetadataCallCount) = InspectSource
        (
            "JsonSerializer.Serialize(value);\n" +
            "JsonSerializer.Deserialize<Payload>(json);\n" +
            "JsonSerializer.Serialize(value, new JsonSerializerOptions());",
            "synthetic.cs"
        );
        Assert.NotEmpty(missingMetadataViolations);
        Assert.Equal(3, missingMetadataCallCount);

        // 门禁自检：为门禁测试构造未登记匿名载荷本身不计入被测源码，仅验证拦截函数工作。
        (List<string> syntheticRigViolations, _) = InspectSource
        (
            "PortalHostBridgeResult.Ok(new { unregistered = 1 });",
            "synthetic-rig.cs"
        );
        Assert.NotEmpty(syntheticRigViolations);

        // 门禁自检：合法的 JsonContext.Default、源生成 dataTypeInfo 与 JsonTypeInfo 参数均不得误报，
        // 且跨行调用也必须完整识别。
        (List<string> allowedViolations, int allowedCallCount) = InspectSource
        (
            "JsonSerializer.Serialize(value, PortalHostBridgeJsonContext.Default.PortalHostBridgeResult);\n" +
            "JsonSerializer.Serialize(writer, value, dataTypeInfo);\n" +
            "JsonSerializer.Serialize(writer, value, (JsonTypeInfo)metadata);\n" +
            "JsonSerializer.Deserialize\n    (line[ResultPrefix.Length..], ContractsJsonContext.Default.ProbeResult);",
            "synthetic.cs"
        );
        Assert.Empty(allowedViolations);
        Assert.Equal(4, allowedCallCount);
    }

    [Fact]
    public void PortalHostBridgeJsonContext_CoversAllDtos_AndSerializesWithoutReflection()
    {
        PortalWorkspaceSummary workspaceSummary = new("dsh_mobile", 4, 2, true);
        PortalHostBridgeSnapshot snapshot = new
        (
            "0.1.0",
            "ready",
            "0.3.0-rc.3",
            "system",
            false,
            true,
            true,
            "ok",
            "ok",
            "ok",
            workspaceSummary,
            SafeAreaTopCssPx: 33,
            SafeAreaBottomCssPx: 24
        );
        PortalSandboxProbeResult sandboxProbe = new("ok", "ok", "ok");
        PortalOpenNativeResult openNative = new("runtime");
        PortalWorkspaceActionResult workspaceAction = new("open_native_diff", "src/App.cs");
        PortalStartedResult started = new(true, "src/App.cs", "app");
        PortalRuntimeInfo runtimeInfo = new
        (
            "0.1.0",
            "ready",
            "0.3.0-rc.3",
            "2026.01",
            "stable",
            true,
            true,
            false,
            "idle",
            false,
            "layers",
            "已是最新",
            "NONE",
            true,
            true,
            536_870_912L
        );
        PortalRuntimeLogsResult runtimeLogs = new(["[runtime] ready"], false);
        PortalNetworkSourceDto githubSource = new
        (
            "gh-official",
            "GitHub 官方",
            "github",
            "direct",
            "https://github.com",
            true,
            true,
            true,
            false,
            42,
            true,
            null
        );
        PortalNetworkSourceDto npmSource = new
        (
            "npm-official",
            "NPM 官方",
            "npm",
            "mirror_base",
            "https://registry.npmmirror.com",
            false,
            true,
            true,
            true,
            88,
            true,
            null
        );
        PortalNetworkProxyDto proxy = new(true, "http://127.0.0.1:7890");
        PortalNetworkStateDto networkState = new
        (
            AutoProbe: true,
            Probing: false,
            Proxy: proxy,
            LastProbeUtc: "2026-01-01T00:00:00Z",
            UserNpmrcPresent: false,
            GithubWinner: githubSource,
            NpmWinner: npmSource,
            Github: [githubSource],
            Npm: [npmSource]
        );
        PortalAutomationStateDto automationState = new
        (
            "running",
            true,
            true,
            "无",
            true,
            true,
            "granted",
            true,
            true,
            "available",
            1,
            10_000,
            "granted",
            "foreground",
            ["ui_snapshot", "ui_action"]
        );
        PortalRemoteHostDto remoteHost = new
        (
            "host-1",
            "Home",
            "example.com",
            22,
            "demo",
            8765,
            true,
            "SHA256:preview"
        );
        PortalRemoteConnectionDto remoteConnection = new
        (
            "connected",
            PortalHostBridgeCodes.HOST_BRIDGE_OK,
            "已连接",
            "host-1",
            "Home",
            54_321,
            8765,
            true,
            "SHA256:unknown",
            "ssh-ed25519"
        );
        PortalRemoteStateDto remoteState = new
        (
            "ssh-ed25519 AAAA",
            "SHA256:key",
            true,
            true,
            "无",
            [remoteHost],
            remoteConnection
        );

        // 用反射检查源生成上下文上的 [JsonSerializable] 显式登记表，防止只靠手动调用漏检。
        Type[] requiredRegisteredTypes =
        [
            typeof(PortalHostBridgeResult),
            typeof(PortalHostBridgeSnapshot),
            typeof(PortalSandboxProbeResult),
            typeof(PortalWorkspaceSummary),
            typeof(PortalOpenNativeResult),
            typeof(PortalWorkspaceActionResult),
            typeof(PortalStartedResult),
            typeof(PortalRuntimeInfo),
            typeof(PortalRuntimeLogsResult),
            typeof(PortalNetworkStateDto),
            typeof(PortalNetworkSourceDto),
            typeof(PortalNetworkProxyDto),
            typeof(PortalAutomationStateDto),
            typeof(PortalRemoteStateDto),
            typeof(PortalRemoteHostDto),
            typeof(PortalRemoteConnectionDto),
            typeof(IReadOnlyList<string>),
            typeof(IReadOnlyList<PortalNetworkSourceDto>),
            typeof(IReadOnlyList<PortalRemoteHostDto>),
            typeof(JsonElement)
        ];

        HashSet<Type> registeredTypes = typeof(PortalHostBridgeJsonContext)
                                      .GetCustomAttributesData()
                                      .Where
                                          (attribute => attribute.AttributeType == typeof(JsonSerializableAttribute))
                                      .Select
                                          (attribute => attribute.ConstructorArguments.Count > 0
                                               ? attribute.ConstructorArguments[0].Value
                                               : null)
                                      .OfType<Type>()
                                      .ToHashSet();

        foreach (Type requiredType in requiredRegisteredTypes)
        {
            Assert.True
            (
                registeredTypes.Contains(requiredType),
                $"PortalHostBridgeJsonContext 缺少 [JsonSerializable(typeof({requiredType.Name}))] 显式登记。"
            );
            Assert.NotNull(PortalHostBridgeJsonContext.Default.GetTypeInfo(requiredType));
        }

        // 逐条覆盖全部 27 条宿主桥接路由的响应样本：统一经 SerializeResponse 输出后解析校验。
        (string Route, object Payload)[] routeSamples =
        [
            (PortalHostBridgeRouter.StatePath, snapshot),
            (PortalHostBridgeRouter.WorkspaceSummaryPath, workspaceSummary),
            (PortalHostBridgeRouter.RuntimeInfoPath, runtimeInfo),
            (PortalHostBridgeRouter.RuntimeLogsPath, runtimeLogs),
            (PortalHostBridgeRouter.NetworkStatePath, networkState),
            (PortalHostBridgeRouter.AutomationStatePath, automationState),
            (PortalHostBridgeRouter.RemoteStatePath, remoteState),
            (PortalHostBridgeRouter.PrefsPath, snapshot),
            (PortalHostBridgeRouter.SandboxProbePath, sandboxProbe),
            (PortalHostBridgeRouter.OpenNativePath, openNative),
            (PortalHostBridgeRouter.WorkspaceImportPath, started),
            (PortalHostBridgeRouter.WorkspaceActionPath, workspaceAction),
            (PortalHostBridgeRouter.RuntimeChannelPath, runtimeInfo),
            (PortalHostBridgeRouter.RuntimeCheckUpdatePath, runtimeInfo),
            (PortalHostBridgeRouter.RuntimeRestartPath, runtimeInfo),
            (PortalHostBridgeRouter.RuntimeStopPath, runtimeInfo),
            (PortalHostBridgeRouter.RuntimeApplyUpdatePath, started),
            (PortalHostBridgeRouter.NetworkProbePath, networkState),
            (PortalHostBridgeRouter.NetworkConfigPath, networkState),
            (PortalHostBridgeRouter.NetworkSourceUpsertPath, networkState),
            (PortalHostBridgeRouter.NetworkSourceDeletePath, networkState),
            (PortalHostBridgeRouter.AutomationPolicyPath, automationState),
            (PortalHostBridgeRouter.AutomationRequestPermissionPath, automationState),
            (PortalHostBridgeRouter.RemoteHostUpsertPath, remoteState),
            (PortalHostBridgeRouter.RemoteHostDeletePath, remoteState),
            (PortalHostBridgeRouter.RemoteConnectPath, remoteState),
            (PortalHostBridgeRouter.RemoteDisconnectPath, remoteState)
        ];

        Assert.Equal(27, routeSamples.Length);
        Assert.Equal(27, routeSamples.Select(sample => sample.Route).Distinct(StringComparer.Ordinal).Count());

        foreach ((string route, object payload) in routeSamples)
        {
            Assert.True(PortalHostBridgeRouter.IsKnownRoute(route), $"未登记的宿主桥接路由：{route}");
            using JsonDocument routeDocument = SerializeOk(payload);
            JsonElement routeRoot = routeDocument.RootElement;
            Assert.Equal(200, routeRoot.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, routeRoot.GetProperty("code").GetString());
            JsonElement routeData = routeRoot.GetProperty("data");
            Assert.Equal(JsonValueKind.Object, routeData.ValueKind);
            Assert.True(routeData.EnumerateObject().Any(), $"路由 {route} 的 data 不能为空对象。");
            AssertAllPropertyNamesAreCamelCase(routeRoot);
        }

        // 逐一验证全部宿主桥接 DTO 的 Ok(Error) 响应信封与 camelCase 字段。
        AssertSampleSerializesWithCamelCaseData
        (
            snapshot,
            "appVersion",
            "dshState",
            "dshVersion",
            "themeMode",
            "eagerWarmup",
            "webTouch",
            "terminalHighlight",
            "sandboxCode",
            "sandboxBubblewrap",
            "sandboxLandlock",
            "workspace",
            "safeAreaTopCssPx",
            "safeAreaBottomCssPx"
        );
        AssertSampleSerializesWithCamelCaseData(sandboxProbe, "code", "bubblewrap", "landlock");
        AssertSampleSerializesWithCamelCaseData(workspaceSummary, "projectName", "fileCount", "gitChangedCount", "isGitRepo");
        AssertSampleSerializesWithCamelCaseData(openNative, "target");
        AssertSampleSerializesWithCamelCaseData(workspaceAction, "action", "relativePath");
        AssertSampleSerializesWithCamelCaseData(started, "started", "relativePath", "kind");
        AssertSampleSerializesWithCamelCaseData
        (
            runtimeInfo,
            "appVersion",
            "dshState",
            "dshVersion",
            "runtimeVersion",
            "channel",
            "autoCheckUpdates",
            "hostOwnsProcesses",
            "isBusy",
            "currentOperation",
            "hasUpdate",
            "updateTarget",
            "updateSummary",
            "lastErrorCode",
            "runtimeInstalled",
            "linkShimOk",
            "freeBytes"
        );
        AssertSampleSerializesWithCamelCaseData(runtimeLogs, "lines", "truncated");
        AssertSampleSerializesWithCamelCaseData
        (
            networkState,
            "autoProbe",
            "probing",
            "proxy",
            "lastProbeUtc",
            "userNpmrcPresent",
            "githubWinner",
            "npmWinner",
            "github",
            "npm"
        );
        AssertSampleSerializesWithCamelCaseData
        (
            automationState,
            "relayPhase",
            "relayRunning",
            "channelRunning",
            "degradedReason",
            "uiToolsRegistered",
            "hostUiToolsLoaded",
            "accessibilityState",
            "overlayGranted",
            "overlayReadyByA11y",
            "shizukuState",
            "shizukuVersion",
            "shizukuUid",
            "localNetworkState",
            "surfacePreference",
            "allowedCapabilities"
        );
        AssertSampleSerializesWithCamelCaseData
        (
            remoteState,
            "publicKeyLine",
            "keyFingerprint",
            "hardwareBacked",
            "selfTestVerified",
            "keyError",
            "hosts",
            "connection"
        );

        // 嵌套 DTO 的 camelCase 字段与非空集合结构必须完整合法。
        using (JsonDocument snapshotDocument = SerializeOk(snapshot))
        {
            JsonElement data = snapshotDocument.RootElement.GetProperty("data");
            JsonElement workspace = data.GetProperty("workspace");
            Assert.Equal("dsh_mobile", workspace.GetProperty("projectName").GetString());
            Assert.Equal(4, workspace.GetProperty("fileCount").GetInt32());
            Assert.Equal(2, workspace.GetProperty("gitChangedCount").GetInt32());
            Assert.True(workspace.GetProperty("isGitRepo").GetBoolean());
            Assert.Equal(33, data.GetProperty("safeAreaTopCssPx").GetInt32());
            Assert.Equal(24, data.GetProperty("safeAreaBottomCssPx").GetInt32());
        }

        using (JsonDocument runtimeLogsDocument = SerializeOk(runtimeLogs))
        {
            JsonElement lines = runtimeLogsDocument.RootElement.GetProperty("data").GetProperty("lines");
            Assert.Equal(1, lines.GetArrayLength());
            Assert.Equal("[runtime] ready", lines[0].GetString());
        }

        using (JsonDocument networkDocument = SerializeOk(networkState))
        {
            JsonElement data = networkDocument.RootElement.GetProperty("data");
            JsonElement proxyElement = data.GetProperty("proxy");
            Assert.True(proxyElement.GetProperty("enabled").GetBoolean());
            Assert.Equal("http://127.0.0.1:7890", proxyElement.GetProperty("url").GetString());
            JsonElement github = data.GetProperty("github");
            JsonElement npm = data.GetProperty("npm");
            Assert.Equal(1, github.GetArrayLength());
            Assert.Equal(1, npm.GetArrayLength());
            Assert.Equal("gh-official", github[0].GetProperty("id").GetString());
            Assert.Equal("https://github.com", github[0].GetProperty("baseUrl").GetString());
            Assert.Equal("npm-official", npm[0].GetProperty("id").GetString());
            Assert.Equal("https://registry.npmmirror.com", npm[0].GetProperty("baseUrl").GetString());
        }

        using (JsonDocument automationDocument = SerializeOk(automationState))
        {
            JsonElement capabilities = automationDocument.RootElement.GetProperty("data").GetProperty("allowedCapabilities");
            Assert.Equal(2, capabilities.GetArrayLength());
            Assert.Equal("ui_snapshot", capabilities[0].GetString());
            Assert.Equal("ui_action", capabilities[1].GetString());
        }

        using (JsonDocument remoteDocument = SerializeOk(remoteState))
        {
            JsonElement data = remoteDocument.RootElement.GetProperty("data");
            JsonElement hosts = data.GetProperty("hosts");
            Assert.Equal(1, hosts.GetArrayLength());
            Assert.Equal("host-1", hosts[0].GetProperty("id").GetString());
            Assert.True(hosts[0].GetProperty("hasPinnedFingerprint").GetBoolean());
            JsonElement connection = data.GetProperty("connection");
            Assert.Equal("connected", connection.GetProperty("state").GetString());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, connection.GetProperty("code").GetString());
            Assert.True(connection.GetProperty("hasLaunchToken").GetBoolean());
        }
    }

    [Fact]
    public void PortalHostBridgeResult_SerializeResponse_RejectsUnregisteredAnonymousPayload()
    {
        // 负例：未登记的匿名类型载荷必须严格抛出 NotSupportedException，绝不能静默回退到反射序列化。
        PortalHostBridgeResult unregisteredResult = PortalHostBridgeResult.Ok(new { unregistered = 1 });
        var exception = Assert.Throws<NotSupportedException>(
            () => PortalHostBridgeResult.SerializeResponse(unregisteredResult));
        Assert.Contains("Unregistered PortalHostBridge DTO type", exception.Message, StringComparison.Ordinal);
    }

    private static (List<string> Violations, int JsonSerializerCallCount) InspectSource
    (
        string rawSource,
        string fileLabel
    )
    {
        // 先剥离单行/块注释并遮蔽字符串与字符字面量，只检查真实代码。
        string code = StripCommentsAndMaskLiterals(rawSource);
        var violations = new List<string>();
        var jsonSerializerCallCount = 0;

        foreach (Match match in AnonymousHostBridgePayloadRegex.Matches(code))
            violations.Add($"{fileLabel}: 禁止向宿主桥接 Ok/Error 传入匿名类型载荷（{match.Value.Trim()}）");

        foreach (Match match in JsonSerializerInvocationRegex.Matches(code))
        {
            jsonSerializerCallCount++;
            int openParenIndex = match.Index + match.Length - 1;
            int closeParenIndex = FindMatchingParenthesis(code, openParenIndex);
            if (closeParenIndex < 0)
            {
                violations.Add($"{fileLabel}: JsonSerializer 调用括号不完整（{match.Value.Trim()}）");
                continue;
            }

            string arguments = code[(openParenIndex + 1)..closeParenIndex];
            if (!HasSourceGeneratedMetadata(arguments))
                violations.Add
                    ($"{fileLabel}: JsonSerializer 调用必须传入源生成上下文元数据（{match.Value.Trim()}）");
        }

        return (violations, jsonSerializerCallCount);
    }

    private static bool HasSourceGeneratedMetadata(string arguments)
    {
        return JsonContextDefaultRegex.IsMatch(arguments)
            || JsonTypeInfoTokenRegex.IsMatch(arguments)
            || DataTypeInfoTokenRegex.IsMatch(arguments);
    }

    private static int FindMatchingParenthesis(string code, int openParenthesisIndex)
    {
        int depth = 0;
        for (int index = openParenthesisIndex; index < code.Length; index++)
        {
            char current = code[index];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
                if (depth == 0) return index;
            }
        }

        return -1;
    }

    /// <summary>
    ///     剥离 C# 单行/块注释，并把字符串/字符字面量替换为空占位符，避免注释或字符串内容干扰门禁判断。
    /// </summary>
    private static string StripCommentsAndMaskLiterals(string source)
    {
        var builder = new StringBuilder(source.Length);
        int index = 0;
        while (index < source.Length)
        {
            char current = source[index];

            // 单行注释：保留换行符，避免前后两行代码粘连。
            if (current == '/' && index + 1 < source.Length && source[index + 1] == '/')
            {
                while (index < source.Length && source[index] != '\n') index++;
                continue;
            }

            // 块注释：整体替换为空格。
            if (current == '/' && index + 1 < source.Length && source[index + 1] == '*')
            {
                index += 2;
                while (index + 1 < source.Length &&
                       !(source[index] == '*' && source[index + 1] == '/'))
                    index++;

                index = Math.Min(source.Length, index + 2);
                builder.Append(' ');
                continue;
            }

            // 字符字面量：整体替换为空占位符。
            if (current == '\'' && TrySkipCharLiteral(source, index, out int afterCharLiteral))
            {
                index = afterCharLiteral;
                builder.Append("''");
                continue;
            }

            // 字符串字面量（普通 / 逐字 / 内插 / 原始字符串及其前缀组合）。
            if (IsStringLiteralStart(source, index, out int literalStart))
            {
                index = SkipStringLiteral(source, literalStart);
                builder.Append("\"\"");
                continue;
            }

            builder.Append(current);
            index++;
        }

        return builder.ToString();
    }

    private static bool IsStringLiteralStart(string source, int index, out int literalStart)
    {
        literalStart = index;
        if (source[index] != '"' && source[index] != '$' && source[index] != '@') return false;

        int scan = index;
        while (scan < source.Length && (source[scan] == '$' || source[scan] == '@')) scan++;
        return scan < source.Length && source[scan] == '"';
    }

    private static int SkipStringLiteral(string source, int literalStart)
    {
        int scan = literalStart;
        int dollarCount = 0;
        bool verbatim = false;
        while (scan < source.Length && (source[scan] == '$' || source[scan] == '@'))
        {
            if (source[scan] == '$')
                dollarCount++;
            else
                verbatim = true;
            scan++;
        }

        int quoteCount = CountConsecutiveQuotes(source, scan);
        if (quoteCount >= 3) return SkipRawString(source, scan, quoteCount);

        if (dollarCount > 0) return SkipInterpolatedString(source, scan + 1, verbatim);
        return SkipQuotedLiteral(source, scan + 1, '"', verbatim);
    }

    private static bool TrySkipCharLiteral(string source, int quoteIndex, out int afterLiteral)
    {
        afterLiteral = quoteIndex;
        int index = quoteIndex + 1;
        while (index < source.Length && index - quoteIndex <= 8)
        {
            char current = source[index];
            if (current == '\n' || current == '\r') return false;
            if (current == '\\')
            {
                index += 2;
                continue;
            }

            if (current == '\'')
            {
                if (index <= quoteIndex + 1) return false;
                afterLiteral = index + 1;
                return true;
            }

            index++;
        }

        return false;
    }

    private static int SkipQuotedLiteral(string source, int contentStart, char quoteChar, bool verbatim)
    {
        int index = contentStart;
        while (index < source.Length)
        {
            char current = source[index++];
            if (!verbatim && current == '\\')
            {
                if (index < source.Length) index++;
                continue;
            }

            if (current == quoteChar)
            {
                if (verbatim && quoteChar == '"' && index < source.Length && source[index] == '"')
                {
                    index++;
                    continue;
                }

                return index;
            }
        }

        return index;
    }

    private static int SkipRawString(string source, int quoteStart, int quoteCount)
    {
        int index = quoteStart + quoteCount;
        while (index < source.Length)
        {
            if (source[index] == '"')
            {
                int runLength = CountConsecutiveQuotes(source, index);
                if (runLength >= quoteCount) return index + quoteCount;
                index += runLength;
                continue;
            }

            index++;
        }

        return index;
    }

    private static int SkipInterpolatedString(string source, int contentStart, bool verbatim)
    {
        int index = contentStart;
        int holeDepth = 0;
        while (index < source.Length)
        {
            char current = source[index];
            if (holeDepth > 0)
            {
                if (current == '{')
                {
                    holeDepth++;
                    index++;
                    continue;
                }

                if (current == '}')
                {
                    holeDepth--;
                    index++;
                    continue;
                }

                if (current == '\'' && TrySkipCharLiteral(source, index, out int afterHoleCharLiteral))
                {
                    index = afterHoleCharLiteral;
                    continue;
                }

                if (current == '/' && index + 1 < source.Length && source[index + 1] == '/')
                {
                    while (index < source.Length && source[index] != '\n') index++;
                    continue;
                }

                if (current == '/' && index + 1 < source.Length && source[index + 1] == '*')
                {
                    index += 2;
                    while (index + 1 < source.Length &&
                           !(source[index] == '*' && source[index + 1] == '/'))
                        index++;

                    index = Math.Min(source.Length, index + 2);
                    continue;
                }

                if (IsStringLiteralStart(source, index, out int nestedStart))
                {
                    index = SkipStringLiteral(source, nestedStart);
                    continue;
                }

                index++;
                continue;
            }

            if (!verbatim && current == '\\')
            {
                index += Math.Min(2, source.Length - index);
                continue;
            }

            if (current == '"')
            {
                if (verbatim && index + 1 < source.Length && source[index + 1] == '"')
                {
                    index += 2;
                    continue;
                }

                return index + 1;
            }

            if (current == '{')
            {
                if (index + 1 < source.Length && source[index + 1] == '{')
                {
                    index += 2;
                    continue;
                }

                holeDepth = 1;
                index++;
                continue;
            }

            if (current == '}' && index + 1 < source.Length && source[index + 1] == '}')
            {
                index += 2;
                continue;
            }

            index++;
        }

        return index;
    }

    private static int CountConsecutiveQuotes(string source, int start)
    {
        int count = 0;
        while (start + count < source.Length && source[start + count] == '"') count++;
        return count;
    }

    private static JsonDocument SerializeOk(object sample)
    {
        byte[] bytes = PortalHostBridgeResult.SerializeResponse(PortalHostBridgeResult.Ok(sample));
        return JsonDocument.Parse(bytes);
    }

    private static void AssertSampleSerializesWithCamelCaseData(object sample, params string[] expectedProperties)
    {
        string sampleName = sample.GetType().Name;

        // 成功信封：验证外层 statusCode / code 与 data 内全部预期 camelCase 字段。
        using (JsonDocument okDocument = SerializeOk(sample))
        {
            JsonElement root = okDocument.RootElement;
            Assert.Equal(JsonValueKind.Object, root.ValueKind);
            Assert.Equal(200, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_OK, root.GetProperty("code").GetString());
            Assert.False(root.TryGetProperty("StatusCode", out _));
            Assert.False(root.TryGetProperty("Code", out _));
            Assert.False(root.TryGetProperty("Data", out _));

            JsonElement data = root.GetProperty("data");
            Assert.Equal(JsonValueKind.Object, data.ValueKind);
            foreach (string propertyName in expectedProperties)
                Assert.True
                (
                    data.TryGetProperty(propertyName, out _),
                    $"{sampleName} 序列化结果缺少 camelCase 字段 '{propertyName}'。"
                );

            Assert.True(data.EnumerateObject().Any(), $"{sampleName} 的 data 不能为空对象。");
            AssertAllPropertyNamesAreCamelCase(root);
        }

        // 错误信封：同样调用 SerializeResponse(Error(...))，验证外层字段合法且不含 data。
        PortalHostBridgeResult errorResult = PortalHostBridgeResult.Error
            (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "字段无效");
        byte[] errorBytes = PortalHostBridgeResult.SerializeResponse(errorResult);
        using (JsonDocument errorDocument = JsonDocument.Parse(errorBytes))
        {
            JsonElement root = errorDocument.RootElement;
            Assert.Equal(JsonValueKind.Object, root.ValueKind);
            Assert.Equal(400, root.GetProperty("statusCode").GetInt32());
            Assert.Equal(PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, root.GetProperty("code").GetString());
            Assert.Equal("字段无效", root.GetProperty("message").GetString());
            Assert.False(root.TryGetProperty("data", out _));
            Assert.False(root.TryGetProperty("StatusCode", out _));
            Assert.False(root.TryGetProperty("Code", out _));
            Assert.False(root.TryGetProperty("Message", out _));
            AssertAllPropertyNamesAreCamelCase(root);
        }
    }

    private static void AssertAllPropertyNamesAreCamelCase(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    Assert.True
                    (
                        property.Name.Length > 0 && char.IsLower(property.Name[0]),
                        $"JSON 字段名必须使用 camelCase，实际出现 '{property.Name}'。"
                    );
                    AssertAllPropertyNamesAreCamelCase(property.Value);
                }

                break;
            case JsonValueKind.Array:
                foreach (JsonElement item in element.EnumerateArray()) AssertAllPropertyNamesAreCamelCase(item);
                break;
        }
    }
}
