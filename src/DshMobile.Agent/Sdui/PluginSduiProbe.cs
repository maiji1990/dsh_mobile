#region

using DshMobile.Agent.Domain;
using DshMobile.Agent.Engines;
using System.Text.Json;

#endregion

namespace DshMobile.Agent.Sdui;

/// <summary>
///     只读试跑结果（ADR-0038 B1）：<see cref="RpcSourceCount" /> 为实际参与试跑的 rpc 数据源总数，
///     <see cref="Diagnostics" /> 只记录协议/输入层失败的单个数据源；业务错误与传输不可用静默放行。
/// </summary>
public sealed record SduiProbeResult
(
    int RpcSourceCount,
    int FailureCount,
    IReadOnlyList<string> Diagnostics
)
{
    /// <summary>全部 rpc 数据源都以协议/输入错误失败时为真：调用方必须 fail-closed。</summary>
    public bool AllFailed => RpcSourceCount > 0 && FailureCount >= RpcSourceCount;
}

/// <summary>
///     派生文档的只读试跑（ADR-0038 决策 4、ADR-0042）：只对 <c>sources(kind=rpc, autoLoad=true)</c>
///     用空 <c>sources</c> 根试跑，绝不执行 <c>actions</c>。单个数据源失败降级为诊断，只有全部
///     已尝试的 rpc 源都失败才 fail-closed。业务错误与网关不可用不计入诊断。
///     <para>
///         可按 <c>maxConcurrency</c> 有界并发（应用默认 3 路），并保持单源 4 s / 整体 10 s 预算；
///         超时与传输失败同等静默，绝不因慢端点把整份文档判坏。
///     </para>
/// </summary>
public static class PluginSduiProbe
{
    /// <summary>默认并发上限：慢插件不应被一串串行 RPC 拖满预算，也不宜同时压满插件。</summary>
    public const int DefaultMaxConcurrency = 3;

    /// <summary>单次试跑调用的默认上限：慢插件 RPC 不应无限期挡住首次派生。</summary>
    public static readonly TimeSpan DefaultPerSourceTimeout = TimeSpan.FromSeconds(4);

    /// <summary>整次试跑的默认预算：超出后剩余数据源不再试跑（文档仍可用，只是该源未验证）。</summary>
    public static readonly TimeSpan DefaultTotalBudget = TimeSpan.FromSeconds(10);

    /// <summary>试跑整份文档的 rpc 数据源；取消令牌原样透传。</summary>
    /// <param name="document">已通过校验的派生文档。</param>
    /// <param name="gateway">插件扩展 RPC 网关。</param>
    /// <param name="perSourceTimeout">单次调用上限；为空时用 <see cref="DefaultPerSourceTimeout" />。</param>
    /// <param name="totalBudget">整次试跑预算；为空时用 <see cref="DefaultTotalBudget" />。</param>
    /// <param name="maxConcurrency">并发上限；1 表示顺序执行（默认）。</param>
    /// <param name="ct">取消令牌。</param>
    public static async Task<SduiProbeResult> ProbeAsync
    (
        PluginSduiDocument? document,
        IDshGateway gateway,
        TimeSpan? perSourceTimeout = null,
        TimeSpan? totalBudget = null,
        int maxConcurrency = 1,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(gateway);
        var candidates = (document?.Sources ?? [])
                        .Where
                             (source => source is not null &&
                                        source.AutoLoad &&
                                        string.Equals(source.Kind, SduiDataSourceKinds.Rpc, StringComparison.Ordinal) &&
                                        !string.IsNullOrWhiteSpace(source.Endpoint)
                             )
                        .ToArray();
        if (candidates.Length == 0) return new SduiProbeResult(0, 0, []);

        var perSource = perSourceTimeout is { } perSourceValue && perSourceValue > TimeSpan.Zero
                            ? perSourceValue
                            : DefaultPerSourceTimeout;
        var budget = totalBudget is { } budgetValue && budgetValue > TimeSpan.Zero
                         ? budgetValue
                         : DefaultTotalBudget;
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budgetCts.CancelAfter(budget);

        var emptySources = CreateEmptyObjectElement();
        var context = new SduiEvalContext
        {
            Sources = emptySources,
            UiState = document!.InitialUiState
        };

        var concurrency = maxConcurrency < 1 ? 1 : maxConcurrency;
        using var gate = new SemaphoreSlim(concurrency, concurrency);
        var outcomes = new ProbeOutcome[candidates.Length];

        async Task RunAsync(int index, SduiDataSource source)
        {
            await gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (budgetCts.IsCancellationRequested) return;

                var args = PluginSduiEvaluator.MaterializeTemplate(source.ArgsTemplate, context) ?? emptySources;
                using var sourceCts = CancellationTokenSource.CreateLinkedTokenSource(budgetCts.Token);
                sourceCts.CancelAfter(perSource);

                Outcome<JsonElement> outcome;
                try
                {
                    outcome = await gateway.InvokePluginRpcAsync(source.Endpoint!, args, sourceCts.Token)
                                           .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // 单源超时或预算耗尽：算作「已尝试但未失败」，与传输失败同等对待。
                    outcomes[index] = new ProbeOutcome(true, false, null);
                    return;
                }

                if (outcome.IsOk || !RequiresProbeDiagnostic(outcome.Error))
                {
                    outcomes[index] = new ProbeOutcome(true, false, null);
                    return;
                }

                var endpoint = SecretRedactor.RedactAndTruncate(source.Endpoint!, 160);
                var diagnostic = SecretRedactor.RedactAndTruncate
                    (
                     outcome.Error?.DiagnosticKey ?? outcome.Error?.Code.ToString() ?? "unknown",
                     160
                    );
                var argsSummary = SecretRedactor.RedactAndTruncate(args.GetRawText(), 400);
                outcomes[index] = new ProbeOutcome
                    (
                     true,
                     true,
                     $"数据源 {source.Id}（端点 {endpoint}）只读试跑失败：{diagnostic}；参数摘要：{argsSummary}"
                    );
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // 传输异常不代表插件输入契约有误：静默放行，不写入诊断。
                _ = ex;
                outcomes[index] = new ProbeOutcome(true, false, null);
            }
            finally
            {
                gate.Release();
            }
        }

        await Task.WhenAll(candidates.Select((source, index) => RunAsync(index, source))).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var attempted = 0;
        var failures = 0;
        var diagnostics = new List<string>();
        foreach (var outcome in outcomes)
        {
            if (!outcome.Attempted) continue;

            attempted++;
            if (!outcome.Failed) continue;

            failures++;
            if (outcome.Diagnostic is { } diagnostic) diagnostics.Add(diagnostic);
        }

        return new SduiProbeResult(attempted, failures, diagnostics);
    }

    /// <summary>
    ///     仅把协议/输入层失败视为派生契约的问题；业务错误、网关不可用等不影响文档落盘。
    /// </summary>
    private static bool RequiresProbeDiagnostic(DshFailure? failure)
    {
        if (failure is null) return false;

        if (failure.Code == DshFailureCode.ProtocolMismatch) return true;

        var diagnostic = failure.DiagnosticKey;
        if (string.IsNullOrWhiteSpace(diagnostic)) return false;

        return diagnostic switch
               {
                   "gateway/input-invalid" or
                       "gateway/invalid-input" or
                       "gateway/bad-request" or
                       "gateway/validation-failed" or
                       "gateway/method-not-found" or
                       "typert/input-invalid" or
                       "plugin_sdui.forbidden_rpc_endpoint" => true,
                   _ when diagnostic.EndsWith("/input-invalid", StringComparison.Ordinal) => true,
                   _                                                                      => false
               };
    }

    /// <summary>创建只读空对象根；不复用可变 DOM，避免生命周期越界。</summary>
    private static JsonElement CreateEmptyObjectElement()
    {
        using var document = JsonDocument.Parse("{}");
        return document.RootElement.Clone();
    }

    private readonly record struct ProbeOutcome(bool Attempted, bool Failed, string? Diagnostic);
}
