#region

using DshMobile.Agent.Domain;
using System.Diagnostics;
using System.Globalization;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     插件原生面板的契约派生编排（ADR-0038 B4）：缓存 → 包内置清单 → <c>sduiDescribe/describe</c> → 派生 →
///     只读试跑 → 原子写入版本化缓存。整条链路零模型依赖，任何一级失败都返回稳定诊断键，绝不伪造面板。
/// </summary>
public sealed class PluginSduiDerivationService
{
    /// <summary>返回的诊断错误里最多保留的可展示明细条数（与页面展示上限一致）。</summary>
    private const int MaxSurfacedErrors = 3;

    private readonly IDshGateway _gateway;
    private readonly Action<string>? _note;
    private readonly PluginProbeCoordinator? _probes;
    private readonly PluginSduiStore _store;

    /// <summary>创建派生编排；复用同一个网关与版本化缓存存储。</summary>
    /// <param name="gateway">插件扩展 RPC 网关。</param>
    /// <param name="store">版本化缓存与只读包内文件读取。</param>
    /// <param name="note">可选诊断输出；为空时不产生日志。</param>
    /// <param name="probeCoordinator">可选的应用级后台探测协调器（ADR-0042）；为空时保持同步试跑。</param>
    public PluginSduiDerivationService
    (
        IDshGateway gateway,
        PluginSduiStore store,
        Action<string>? note = null,
        PluginProbeCoordinator? probeCoordinator = null
    )
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(store);
        _gateway = gateway;
        _store = store;
        _note = note;
        _probes = probeCoordinator;
    }

    /// <summary>
    ///     派生并缓存指定插件的 SDUI 文档。<see cref="PluginSduiLoadResult.Source" /> 为
    ///     <see cref="PluginSduiStore.DescribeSource" /> 时表示本次由 describe 契约派生；
    ///     命中缓存/内置清单时原样返回对应来源。
    /// </summary>
    /// <param name="packageName">npm 包名。</param>
    /// <param name="pluginVersion">目标插件版本；用于缓存键与来源核对。</param>
    /// <param name="settingsNamespace">插件官方配置命名空间；非空时挂载 settings 数据源与 settings_bridge。</param>
    /// <param name="ct">取消令牌；外部取消异常原样透传。</param>
    public async Task<PluginSduiLoadResult> DeriveAsync
    (
        string packageName,
        string? pluginVersion = null,
        string? settingsNamespace = null,
        CancellationToken ct = default
    )
    {
        var clock = Stopwatch.GetTimestamp();
        var diagnostics = new DeriveDiagnostics();
        var result = await DeriveCoreAsync(packageName, pluginVersion, settingsNamespace, diagnostics, ct)
                        .ConfigureAwait(false);

        // 真机取证用的一行摘要：只含计数与稳定键，取消/异常路径不产生误导性“成功”日志。
        if (_note is not null)
        {
            var elapsed = Stopwatch.GetElapsedTime(clock).TotalMilliseconds;
            _note.Invoke
                (
                 $"plugin_sdui.derive pkg={packageName} version={pluginVersion ?? "-"} found={result.Found} " +
                 $"source={result.Source ?? "-"} diag={result.DiagnosticKey ?? "-"} " +
                 $"describe={diagnostics.Describe} endpoints={diagnostics.Endpoints} " +
                 $"skipped={diagnostics.Skipped} probe={(_probes is null ? "sync" : "async")} ms={elapsed:F0}"
                );
        }

        return result;
    }

    private async Task<PluginSduiLoadResult> DeriveCoreAsync
    (
        string packageName,
        string? pluginVersion,
        string? settingsNamespace,
        DeriveDiagnostics diagnostics,
        CancellationToken ct
    )
    {
        if (!PluginPackageValidator.IsValidPackageName(packageName))
            return new PluginSduiLoadResult(false, DiagnosticKey: PluginSduiStore.InvalidPackageDiagnostic);

        // 1. 缓存 → 包内置清单：命中即返回，不触发 describe。
        var cached = await _store.LoadAsync(packageName, pluginVersion, ct).ConfigureAwait(false);
        if (cached.Found) return cached;

        // 2. describe：Host-only 只读契约通道。
        Outcome<SduiDescribeResult> describe;
        try
        {
            describe = await _gateway.DescribePluginContractAsync(packageName, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 未预期传输异常同样收敛为稳定诊断，不把异常消息带进 UI。
            _ = ex;
            describe = Outcome<SduiDescribeResult>.Fail
                (
                 DshFailureCode.Unavailable,
                 PluginSduiStore.DescribeUnavailableDiagnostic
                );
        }

        diagnostics.Describe = describe.IsOk
                                   ? string.Concat
                                       (
                                        "ok:",
                                        (describe.Value?.Endpoints?.Count ?? 0).ToString(CultureInfo.InvariantCulture)
                                       )
                                   : describe.Error?.DiagnosticKey ?? "failed";

        PluginContract? contract = null;
        DshFailure? describeFailure = null;
        if (!describe.IsOk || describe.Value is null)
        {
            describeFailure = describe.Error;
        }
        else
        {
            contract = PluginContract.FromDescribe(describe.Value, packageName, pluginVersion);
            diagnostics.Endpoints = contract.Endpoints.Count;
            if (contract.Diagnostics.Contains("package_not_active", StringComparer.Ordinal))
                return new PluginSduiLoadResult
                    (
                     false,
                     DiagnosticKey: PluginSduiStore.PackageNotActiveDiagnostic,
                     ValidationErrors: contract.Diagnostics
                    );

            if (contract.Diagnostics.Contains("package_unavailable", StringComparer.Ordinal))
                return new PluginSduiLoadResult
                    (
                     false,
                     DiagnosticKey: PluginSduiStore.DescribeUnavailableDiagnostic,
                     ValidationErrors: contract.Diagnostics
                    );
        }

        var source = PluginSduiStore.DescribeSource;
        var describeNotInstrumented =
            contract?.Diagnostics.Contains("package_not_instrumented", StringComparer.Ordinal) == true;

        // 3. describe 可用但派生为空（典型：SRC codec 不投影 JSON Schema）时，用包内 .d.ts 兜底。
        SduiDerivationResult? derivation = null;
        var needsDts = contract is null || contract.Endpoints.Count == 0 || HasIncompleteSchema(contract);
        if (!needsDts)
        {
            derivation = PluginSduiDeriver.Derive(contract, settingsNamespace);
            needsDts = derivation.IsEmpty;
        }

        string? dtsDetail = null;
        if (needsDts)
        {
            var dtsFiles = await _store.ReadLocalDtsContractsAsync(packageName, ct).ConfigureAwait(false);
            if (!dtsFiles.IsOk || dtsFiles.Value is null)
            {
                dtsDetail = "未能读取包内类型声明（lib/types/**/*.d.ts）。";
            }
            else
            {
                var parsed = PluginDtsContractReader.Parse(dtsFiles.Value, packageName, pluginVersion);
                if (!parsed.FoundTypertNamespace)
                {
                    dtsDetail = "包内类型声明中没有 TypertRemoteNamespaceMap，无法确定公开 RPC 端点。";
                }
                else if (parsed.Contract.Endpoints.Count == 0)
                {
                    dtsDetail = "包内类型声明存在，但没有可用的公开 RPC 方法声明。";
                }
                else if (contract is { Endpoints.Count: > 0 })
                {
                    // describe 是端点与 wire 的权威来源；.d.ts 只补缺失的 Schema。
                    var enriched = PluginDtsContractReader.Enrich(contract, parsed.Contract, out var contributed);
                    if (contributed)
                    {
                        contract = enriched;
                        source = PluginSduiStore.DtsSource;
                        derivation = PluginSduiDeriver.Derive(contract, settingsNamespace);
                    }
                    else
                    {
                        dtsDetail = "包内类型声明可读，但没有补齐 describe 契约缺失的参数或结果 Schema。";
                    }
                }
                else
                {
                    contract = parsed.Contract;
                    source = PluginSduiStore.DtsSource;
                    derivation = PluginSduiDeriver.Derive(contract, settingsNamespace);
                }
            }
        }

        // .d.ts 兜底可能整体替换契约：日志里的端点数量以最终契约为准。
        diagnostics.Endpoints = contract?.Endpoints.Count ?? diagnostics.Endpoints;

        if (contract is null)
            return new PluginSduiLoadResult
                (
                 false,
                 DiagnosticKey: MapDescribeFailure(describeFailure),
                 ValidationErrors: DescribeFailureDetails(describeFailure)
                );

        derivation ??= PluginSduiDeriver.Derive(contract, settingsNamespace);
        diagnostics.Skipped = derivation.NonFatalDiagnostics.Count;
        if (derivation.IsEmpty)
        {
            if (contract.Endpoints.Count == 0 && describeNotInstrumented)
                return new PluginSduiLoadResult
                    (
                     false,
                     DiagnosticKey: PluginSduiStore.DescribeUnavailableDiagnostic,
                     ValidationErrors: Details(dtsDetail, contract.Diagnostics)
                    );

            var details = EmptyContractDetails(contract, dtsDetail);
            details.AddRange(derivation.NonFatalDiagnostics);
            return new PluginSduiLoadResult
                (
                 false,
                 DiagnosticKey: PluginSduiStore.DeriveEmptyDiagnostic,
                 ValidationErrors: details
                );
        }

        if (!derivation.IsValid)
            return new PluginSduiLoadResult
                (
                 false,
                 derivation.Document,
                 source,
                 PluginSduiStore.DeriveInvalidDiagnostic,
                 derivation.ValidationErrors.Take(MaxSurfacedErrors).ToArray()
                );

        // 4. 只读试跑：ADR-0042 下由应用级协调器在落盘后异步执行（不挡首帧）；
        //    没有协调器时保持同步门禁，供测试与不支持后台探测的组合根使用。
        SduiProbeResult? probe = null;
        if (_probes is null)
        {
            probe = await PluginSduiProbe
                         .ProbeAsync(derivation.Document, _gateway, ct: ct)
                         .ConfigureAwait(false);
            if (probe.AllFailed)
                return new PluginSduiLoadResult
                    (
                     false,
                     derivation.Document,
                     source,
                     PluginSduiStore.ProbeFailedDiagnostic,
                     probe.Diagnostics
                    );
        }

        // 5. 落盘：复用版本化缓存，失败即返回存储层稳定诊断。本次结果保留实际派生来源，
        //    并持久化 source / deriverVersion / contractHash（ADR-0038 决策 5）。
        var contractHash = PluginContractFingerprint.Compute(contract);
        var saved = await _store
                         .SaveGeneratedAsync
                              (
                               derivation.Document,
                               packageName,
                               pluginVersion,
                               source,
                               PluginSduiDeriver.DeriverVersion,
                               contractHash,
                               ct
                              )
                         .ConfigureAwait(false);
        if (!saved.Found || saved.Document is null)
            return new PluginSduiLoadResult
                (
                 false,
                 derivation.Document,
                 source,
                 saved.DiagnosticKey ?? PluginSduiStore.CacheWriteFailedDiagnostic,
                 saved.ValidationErrors
                );

        // 落盘后再启动后台探测：首帧不等待任何插件 RPC；结果通过协调器回填。
        if (_probes is not null) _probes.Start(packageName, pluginVersion, saved.Document);

        return new PluginSduiLoadResult
            (
             true,
             saved.Document,
             source,
             null,
             ProbeDiagnostics(probe, contract, derivation.NonFatalDiagnostics)
            );
    }

    /// <summary>契约里仍有 opaque 参数或缺失结果 Schema 时，值得用包内 .d.ts 再补一次。</summary>
    private static bool HasIncompleteSchema(PluginContract contract)
    {
        return contract.Endpoints.Any
            (endpoint =>
                 endpoint.Result is null ||
                 endpoint.Parameters.Any
                     (parameter =>
                          parameter.Source == SduiParameterSources.Json && parameter.JsonSchema is null
                     )
            );
    }

    /// <summary>describe 失败时收敛为稳定诊断键；包未激活单独区分，其余统一视为通道不可用。</summary>
    private static string MapDescribeFailure(DshFailure? failure)
    {
        var diagnostic = failure?.DiagnosticKey;
        if (diagnostic is not null &&
            diagnostic.Contains("package-not-active", StringComparison.OrdinalIgnoreCase))
            return PluginSduiStore.PackageNotActiveDiagnostic;

        return PluginSduiStore.DescribeUnavailableDiagnostic;
    }

    /// <summary>保留底层诊断键供页面展示（已被同一稳定键覆盖时不再重复）。</summary>
    private static IReadOnlyList<string>? DescribeFailureDetails(DshFailure? failure)
    {
        var diagnostic = failure?.DiagnosticKey;
        if (string.IsNullOrWhiteSpace(diagnostic) ||
            string.Equals(diagnostic, PluginSduiStore.DescribeUnavailableDiagnostic, StringComparison.Ordinal))
            return null;

        return [diagnostic];
    }

    /// <summary>derive_empty 的可展示原因：端点数量与 Host 诊断码（不含任何插件内容）。</summary>
    private static List<string> EmptyContractDetails(PluginContract contract, string? dtsDetail)
    {
        var details = new List<string>();
        if (contract.Endpoints.Count == 0)
        {
            details.Add("契约中没有可用端点。");
        }
        else
        {
            // 区分「没有端点」与「有端点但契约缺 Schema」：后者是 .d.ts 兜底或插件补投影才能解决的。
            var resultSchemas = contract.Endpoints.Count(endpoint => endpoint.Result is not null);
            var parameterSchemas = contract.Endpoints.Sum
                (endpoint => endpoint.Parameters.Count(parameter => parameter.JsonSchema is not null));
            details.Add
                (
                 $"契约有 {contract.Endpoints.Count} 个端点，但没有可派生的只读或变更端点" +
                 $"（结果 Schema {resultSchemas} 个，参数 Schema {parameterSchemas} 个）。"
                );
        }

        if (contract.Truncated) details.Add("契约因 512 KiB 上限被截断。");
        if (!string.IsNullOrWhiteSpace(dtsDetail)) details.Add(dtsDetail);
        details.AddRange(contract.Diagnostics.Take(MaxSurfacedErrors));
        return details;
    }

    /// <summary>把可选说明与契约诊断合并为可展示明细，最多 3 条。</summary>
    private static List<string> Details(string? detail, IReadOnlyList<string> diagnostics)
    {
        var details = new List<string>();
        if (!string.IsNullOrWhiteSpace(detail)) details.Add(detail);
        details.AddRange(diagnostics.Take(MaxSurfacedErrors));
        return details;
    }

    /// <summary>成功落盘时同样把单源试跑失败与契约截断作为诊断带回（文档仍然可用）。</summary>
    /// <summary>成功落盘时的可展示明细：被跳过的端点在前，单源试跑失败与契约截断在后。</summary>
    private static List<string>? ProbeDiagnostics
    (
        SduiProbeResult? probe,
        PluginContract contract,
        IReadOnlyList<string> skipped
    )
    {
        var diagnostics = new List<string>();
        diagnostics.AddRange(skipped);
        if (probe is not null) diagnostics.AddRange(probe.Diagnostics);
        if (contract.Truncated) diagnostics.Add("契约因 512 KiB 上限被截断，派生结果可能不完整。");

        return diagnostics.Count == 0 ? null : diagnostics;
    }

    /// <summary>
    ///     派生诊断：只记录计数与稳定键（包名、版本、来源、诊断码、describe 状态），
    ///     不含契约内容、插件文件或任何凭据，可供真机 logcat 直接核对。
    /// </summary>
    private sealed class DeriveDiagnostics
    {
        /// <summary>describe 的结果摘要：skipped / ok:端点数量 / 稳定诊断码。</summary>
        public string Describe { get; set; } = "skipped";

        /// <summary>中间契约的端点数量。</summary>
        public int Endpoints { get; set; }

        /// <summary>因入参不可合成而被跳过的只读端点数量。</summary>
        public int Skipped { get; set; }
    }
}
