#region

using DshMobile.Application.Runtime;
using DshMobile.Runtime;
using DshMobile.Runtime.Layers;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.Application.Updates;

/// <summary>Where an update is right now (for the UI): its phase and, while downloading, bytes so far.</summary>
public sealed record UpdateProgress(string Phase, string? Detail, long Received = 0, long Total = 0);

/// <summary>How an update ended. <see cref="InstalledVersion" /> is what is installed afterwards (new or the old one).</summary>
public sealed record UpdateResult
    (bool Ok, string Code, string? Message, string Phase, string? InstalledVersion, bool Restarted = false);

/// <summary>
///     The online DSH layer update (vNext PR-05), end to end and in this order:
///     <list type="number">
///         <item>
///             <b>DOWNLOADING</b> the artifact of a verified discovery (<see cref="ArtifactDownloader" />: resumable,
///             whole-file
///             SHA-256); cancellable only here;
///         </item>
///         <item>
///             <b>VERIFIED</b>; <b>STOPPING</b> the local DSH if it runs — only when the caller says the user
///             confirmed, otherwise refused;
///         </item>
///         <item>
///             <b>SWAPPING</b>: <see cref="RuntimeCoordinator.InstallDshUpdateAsync" /> re-hashes the file and installs it
///             <i>held</i> (old layer kept aside);
///         </item>
///         <item>
///             <b>PROBING</b>: start DSH web through the host (READY = port + WebUI + HTTP 401), check the running version
///             is the
///             target, stop it;
///         </item>
///         <item>
///             <b>COMMITTED</b> (old layer retired) — or <b>ROLLING_BACK</b> → <b>FAILED</b> with the old layer
///             restored.
///         </item>
///     </list>
///     Each phase is recorded in <see cref="UpdateStateStore" /> before it starts. A process killed at any point comes
///     back
///     with the old layer (the layer journal, undone by the next sync) or, after COMMITTED, the new one; the record then
///     reads <see cref="UpdateTransactionCodes.Interrupted" />. DSH is restarted afterwards if it was running before. User
///     data,
///     sessions and credentials are never touched: only <c>runtime-current/dsh</c> and the update store change.
/// </summary>
public sealed class UpdateCoordinator : IDisposable
{
    private readonly IAppPackageInstaller? _appInstaller;
    private readonly ArtifactDownloader _downloader;
    private readonly SemaphoreSlim _one = new(1, 1);
    private readonly RuntimeCoordinator _runtime;
    private readonly UpdateStateStore _state;
    private readonly TimeProvider _time;

    /// <param name="runtime">运行时协调器。</param>
    /// <param name="downloader">制品下载器。</param>
    /// <param name="state">更新状态存储。</param>
    /// <param name="time">时间源（可测试）。</param>
    /// <param name="appInstaller">
    ///     App APK 安装器（ADR-0049）；桌面单测或未接入平台的构建传 null，此时 App 更新如实返回
    ///     <see cref="UpdateTransactionCodes.AppInstallerUnavailable" />。
    /// </param>
    public UpdateCoordinator
    (
        RuntimeCoordinator runtime,
        ArtifactDownloader downloader,
        UpdateStateStore state,
        TimeProvider time,
        IAppPackageInstaller? appInstaller = null
    )
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _downloader = downloader ?? throw new ArgumentNullException(nameof(downloader));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _appInstaller = appInstaller;
    }

    /// <summary>The last recorded transaction (after a restart, an unfinished one reads as interrupted).</summary>
    public UpdateState? LastState => _state.Read();

    public void Dispose()
    {
        _one.Dispose();
    }

    /// <summary>Call once at startup: settles a transaction the previous process did not finish.</summary>
    public UpdateState? SettleInterrupted()
    {
        return _state.SettleInterrupted(_time.GetUtcNow());
    }

    /// <param name="check">发布发现结果；必须为 <see cref="ReleaseDiscoveryResult.Ok" />。</param>
    /// <param name="channel">更新通道。</param>
    /// <param name="progress">进度回调；可为 null。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="stopConfirmed">The user agreed to stop DSH for the update.</param>
    public Task<UpdateResult> InstallDshAsync
    (
        ReleaseDiscoveryResult check,
        string channel,
        bool stopConfirmed,
        IProgress<UpdateProgress>? progress,
        CancellationToken ct
    )
    {
        return InstallCoreAsync(check, channel, stopConfirmed, true, progress, ct);
    }

    /// <summary>
    ///     ADR-0029: 按 <see cref="UpdatePlanner.Plan" /> 执行在线安装事务（支持 Runtime 单项、DSH 单项、以及 Runtime + DSH 联合安装）。
    ///     所有涉及的层均以 <c>holdForProbe</c> 模式暂存旧层，经端到端健康探测通过后才依次提交；任一步失败或中途强杀均自动恢复到更新前状态。
    /// </summary>
    public Task<UpdateResult> InstallPlanAsync
    (
        ReleaseDiscoveryResult check,
        string channel,
        bool stopConfirmed,
        IProgress<UpdateProgress>? progress,
        CancellationToken ct
    )
    {
        return InstallCoreAsync(check, channel, stopConfirmed, false, progress, ct);
    }

    /// <summary>
    ///     ADR-0049：App 自身 APK 的在线更新，与层替换事务完全解耦：
    ///     <list type="number">
    ///         <item>先检查“安装未知应用”权限：未授权立即失败，不浪费流量下载；</item>
    ///         <item><b>DOWNLOADING</b>：复用 <see cref="ArtifactDownloader" /> 的多源断点续传，唯一可取消阶段；</item>
    ///         <item><b>VERIFIED</b>：整文件 SHA-256 已与签名清单一致；</item>
    ///         <item><b>INSTALLING</b>：把 APK 移交给 <see cref="IAppPackageInstaller" />，之后不可取消；</item>
    ///         <item>
    ///             <b>HANDED_OFF</b>（终态）：系统安装器接管并会杀死本进程；下次启动不得把它误报为
    ///             <see cref="UpdateTransactionCodes.Interrupted" />。
    ///         </item>
    ///     </list>
    ///     任何失败都记录精确稳定错误码并返回 <see cref="UpdatePhases.Failed" />，绝不伪造成功。
    /// </summary>
    /// <param name="check">发布发现结果；必须为 <see cref="ReleaseDiscoveryResult.Ok" /> 且包含可安装的 App 制品。</param>
    /// <param name="channel">更新通道。</param>
    /// <param name="progress">进度回调；可为 null。</param>
    /// <param name="ct">取消令牌，只在下载阶段生效。</param>
    public async Task<UpdateResult> InstallAppAsync
    (
        ReleaseDiscoveryResult check,
        string channel,
        IProgress<UpdateProgress>? progress,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(check);
        ArgumentException.ThrowIfNullOrEmpty(channel);
        if (!await _one.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return new UpdateResult(false, UpdateTransactionCodes.Busy, "an update is already running", "", null);
        try
        {
            if (!check.Ok || check.Release is not { } release)
                return new UpdateResult(false, check.Code, check.Message ?? "no verified release", "", null);

            var plan = UpdatePlanner.Plan(check.Choices);
            if (plan.App is not { } targetApp)
                return new UpdateResult
                    (false, UpdateTransactionCodes.NothingToInstall, "no applicable app update", "", null);

            var appInstaller = _appInstaller;
            if (appInstaller is null)
                return new UpdateResult
                (
                 false, UpdateTransactionCodes.AppInstallerUnavailable,
                 "this build has no app package installer", "", null
                );

            var started = _time.GetUtcNow();

            void Record(string phase, string? code = null, string? message = null)
            {
                _state.Write
                    (
                     new UpdateState
                         (
                          phase, targetApp.Kind, targetApp.Version, targetApp.Sha256, channel, started,
                          _time.GetUtcNow(), code, message
                         )
                    );
                progress?.Report(new UpdateProgress(phase, message));
            }

            // 未授权时先失败：不下载，也不进入安装阶段（权限只能由用户在系统设置中授予）。
            if (!appInstaller.CanRequestPackageInstalls())
            {
                const string permissionMessage =
                    "grant permission to install unknown apps, then retry the app update";
                Record(UpdatePhases.Failed, UpdateTransactionCodes.AppInstallPermissionRequired, permissionMessage);
                return new UpdateResult
                (
                 false, UpdateTransactionCodes.AppInstallPermissionRequired, permissionMessage, UpdatePhases.Failed,
                 null
                );
            }

            Record(UpdatePhases.Downloading);
            var download = await _downloader.DownloadAsync
                               (
                                release,
                                targetApp,
                                progress is null
                                    ? null
                                    : new Relay
                                        (p => progress.Report
                                             (
                                              new UpdateProgress
                                                  (
                                                   UpdatePhases.Downloading, targetApp.Archive, p.Received,
                                                   targetApp.Size
                                                  )
                                             )
                                        ),
                                ct
                               ).ConfigureAwait(false);
            if (!download.Ok)
            {
                Record(UpdatePhases.Failed, download.Code, download.Message);
                return new UpdateResult(false, download.Code, download.Message, UpdatePhases.Failed, null);
            }

            Record(UpdatePhases.Verified, message: $"{targetApp.Archive} sha256 {targetApp.Sha256[..12]}…");

            // 从移交开始不可取消：系统安装会话由平台接管。
            Record(UpdatePhases.Installing);
            var installResult = await appInstaller.InstallApkAsync
                                    (download.File!.FilePath, targetApp, CancellationToken.None)
                                .ConfigureAwait(false);
            if (!installResult.Ok)
            {
                Record(UpdatePhases.Failed, installResult.Code, installResult.Message);
                return new UpdateResult(false, installResult.Code, installResult.Message, UpdatePhases.Failed, null);
            }

            Record(UpdatePhases.HandedOff, message: installResult.Message);
            return new UpdateResult
                (true, RuntimeErrorCodes.Ok, installResult.Message, UpdatePhases.HandedOff, targetApp.Version);
        }
        finally
        {
            _one.Release();
        }
    }

    private async Task<UpdateResult> InstallCoreAsync
    (
        ReleaseDiscoveryResult check,
        string channel,
        bool stopConfirmed,
        bool dshOnly,
        IProgress<UpdateProgress>? progress,
        CancellationToken ct
    )
    {
        ArgumentNullException.ThrowIfNull(check);
        if (!await _one.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            return new UpdateResult(false, UpdateTransactionCodes.Busy, "an update is already running", "", null);
        try
        {
            if (!check.Ok || check.Release is not { } release)
                return new UpdateResult(false, check.Code, check.Message ?? "no verified release", "", null);
            var plan = UpdatePlanner.Plan(check.Choices);
            var targetRuntime = dshOnly ? null : plan.Runtime;
            var targetDsh = plan.Dsh;
            if (targetRuntime is null && targetDsh is null)
                return new UpdateResult
                    (
                     false, UpdateTransactionCodes.NothingToInstall,
                     dshOnly ? "no applicable DSH update" : "no applicable update", "", null
                    );

            var targetKind = targetRuntime is not null && targetDsh is not null ? "runtime+dsh"
                             : targetRuntime is not null ? targetRuntime.Kind
                             : targetDsh!.Kind;
            var targetVersion = targetRuntime is not null && targetDsh is not null
                                    ? $"{targetRuntime.Version}+{targetDsh.Version}"
                                    : targetRuntime is not null
                                        ? targetRuntime.Version
                                        : targetDsh!.Version;
            var targetSha = (targetDsh ?? targetRuntime)!.Sha256;
            var totalBytes = (targetRuntime?.Size ?? 0) + (targetDsh?.Size ?? 0);

            var started = _time.GetUtcNow();

            void Record(string phase, string? code = null, string? message = null)
            {
                _state.Write
                    (
                     new UpdateState
                         (
                          phase, targetKind, targetVersion, targetSha, channel, started, _time.GetUtcNow(), code,
                          message
                         )
                    );
                progress?.Report(new UpdateProgress(phase, message));
            }

            UpdateResult End(bool ok, string code, string? message, string phase, bool restarted = false)
            {
                Record(phase, ok ? null : code, message);
                var installedVersion = targetRuntime is not null && targetDsh is null
                                           ? InstalledVersionsReader.Read(_runtime.Layout, "0.0.0").Runtime ??
                                             _runtime.State.Current.DshVersion
                                           : _runtime.State.Current.DshVersion;
                return new UpdateResult(ok, code, message, phase, installedVersion, restarted);
            }

            // 1. Download (the only cancellable phase).
            if (_runtime.LayerMaintenanceBlocked)
                return End(false, RuntimeCoordinator.SwitchToPRoot, RuntimeCoordinator.SwitchToPRootHint, UpdatePhases.Failed);
            Record(UpdatePhases.Downloading);
            DownloadResult? runtimeDownload = null;
            if (targetRuntime is not null)
            {
                runtimeDownload = await _downloader.DownloadAsync
                                      (
                                       release,
                                       targetRuntime,
                                       progress is null
                                           ? null
                                           : new Relay
                                               (p => progress.Report
                                                    (
                                                     new UpdateProgress
                                                         (
                                                          UpdatePhases.Downloading, targetRuntime.Archive, p.Received,
                                                          totalBytes
                                                         )
                                                    )
                                               ),
                                       ct
                                      ).ConfigureAwait(false);
                if (!runtimeDownload.Ok)
                    return End(false, runtimeDownload.Code, runtimeDownload.Message, UpdatePhases.Failed);
            }

            DownloadResult? dshDownload = null;
            if (targetDsh is not null)
            {
                var baseBytes = targetRuntime?.Size ?? 0;
                dshDownload = await _downloader.DownloadAsync
                                  (
                                   release,
                                   targetDsh,
                                   progress is null
                                       ? null
                                       : new Relay
                                           (p => progress.Report
                                                (
                                                 new UpdateProgress
                                                     (
                                                      UpdatePhases.Downloading,
                                                      targetRuntime is null ? null : targetDsh.Archive,
                                                      baseBytes + p.Received, totalBytes
                                                     )
                                                )
                                           ),
                                   ct
                                  ).ConfigureAwait(false);
                if (!dshDownload.Ok) return End(false, dshDownload.Code, dshDownload.Message, UpdatePhases.Failed);
            }

            var verifiedDetail = targetRuntime is not null && targetDsh is not null
                                     ? $"{targetRuntime.Archive} sha256 {targetRuntime.Sha256[..12]}… + {targetDsh.Archive} sha256 {targetDsh.Sha256[..12]}…"
                                     : $"{(targetDsh ?? targetRuntime)!.Archive} sha256 {targetSha[..12]}…";
            Record(UpdatePhases.Verified, message: verifiedDetail);

            // 2. Stop what runs on the layer, only with the user's consent. From here on nothing is cancellable.
            // The native selection may have changed during a long download.
            if (_runtime.LayerMaintenanceBlocked)
                return End(false, RuntimeCoordinator.SwitchToPRoot, RuntimeCoordinator.SwitchToPRootHint, UpdatePhases.Failed);
            var wasRunning = _runtime.HostOwnsProcesses ||
                             _runtime.State.Current.State is RuntimeState.Running or RuntimeState.Starting;
            if (wasRunning)
            {
                if (!stopConfirmed)
                    return End
                        (
                         false, RuntimeErrorCodes.InvalidTransition,
                         "DSH is running: confirm stopping it to install the update", UpdatePhases.Failed
                        );
                Record(UpdatePhases.Stopping);
                var stopped = await _runtime.StopAsync(CancellationToken.None).ConfigureAwait(false);
                if (!stopped.Ok)
                    return End(false, stopped.Code, "could not stop DSH: " + stopped.Message, UpdatePhases.Failed);
            }

            // 3. Swap, held.
            Record(UpdatePhases.Swapping);
            var runtimeHeld = false;
            if (runtimeDownload is not null)
            {
                var rtInstalled = await _runtime.InstallRuntimeUpdateAsync
                                      (runtimeDownload.File!, null, CancellationToken.None).ConfigureAwait(false);
                if (!rtInstalled.Ok)
                {
                    var r = End(false, rtInstalled.Code, rtInstalled.Message, UpdatePhases.Failed);
                    return wasRunning ? await RestartAsync(r).ConfigureAwait(false) : r;
                }

                runtimeHeld = true;
            }

            var dshHeld = false;
            DshLayerResult? dshInstalled = null;
            if (dshDownload is not null)
            {
                dshInstalled = await _runtime.InstallDshUpdateAsync
                                   (dshDownload.File!, CancellationToken.None).ConfigureAwait(false);
                if (!dshInstalled.Ok)
                {
                    if (runtimeHeld)
                        _ = await _runtime.FinishRuntimeUpdateAsync(false, CancellationToken.None).ConfigureAwait
                                (false);
                    var r = End(false, dshInstalled.Code, dshInstalled.Message, UpdatePhases.Failed);
                    return wasRunning ? await RestartAsync(r).ConfigureAwait(false) : r;
                }

                dshHeld = dshInstalled.Changed;
            }

            if (!runtimeHeld && !dshHeld)
            {
                var r = End
                    (
                     true, RuntimeErrorCodes.Ok, $"DSH {dshInstalled!.Version} is already installed",
                     UpdatePhases.Committed
                    );
                return wasRunning ? await RestartAsync(r).ConfigureAwait(false) : r;
            }

            // 4. Health check on the new layer(s).
            var expectedDshVersion = targetDsh?.Version ?? _runtime.State.Current.DshVersion;
            var healthy = true;
            var why = "ready";
            if (expectedDshVersion is not null)
            {
                Record(UpdatePhases.Probing);
                (healthy, why) = await ProbeAsync(expectedDshVersion).ConfigureAwait(false);
            }

            if (healthy)
            {
                var rtCommit = runtimeHeld
                                   ? await _runtime.FinishRuntimeUpdateAsync
                                         (true, CancellationToken.None).ConfigureAwait(false)
                                   : new RuntimeBodyRecovery(true, "none", null);
                var dshCommit = dshHeld
                                    ? await _runtime.FinishDshUpdateAsync(true, CancellationToken.None).ConfigureAwait
                                          (false)
                                    : new DshLayerRecovery(true, "none", null);
                var commitOk = rtCommit.Ok && dshCommit.Ok;
                var okLabel = targetRuntime is not null && targetDsh is not null
                                  ? $"Runtime {targetRuntime.Version} and DSH {targetDsh.Version} installed and healthy"
                                  : targetRuntime is not null
                                      ? $"Runtime {targetRuntime.Version} installed and healthy"
                                      : $"DSH {targetDsh!.Version} installed and healthy";
                var r = commitOk
                            ? End(true, RuntimeErrorCodes.Ok, okLabel, UpdatePhases.Committed)
                            : End
                                (
                                 false, UpdateTransactionCodes.RollbackFailed,
                                 "health check passed but the commit failed: " +
                                 (rtCommit.Message ?? dshCommit.Message), UpdatePhases.Failed
                                );
                return wasRunning ? await RestartAsync(r).ConfigureAwait(false) : r;
            }

            // 5. Unhealthy: the old layer(s) go back in reverse order.
            Record(UpdatePhases.RollingBack, UpdateTransactionCodes.HealthFailed, why);
            var dshUndo = dshHeld
                              ? await _runtime.FinishDshUpdateAsync(false, CancellationToken.None).ConfigureAwait(false)
                              : new DshLayerRecovery(true, "none", null);
            var rtUndo = runtimeHeld
                             ? await _runtime.FinishRuntimeUpdateAsync(false, CancellationToken.None).ConfigureAwait
                                   (false)
                             : new RuntimeBodyRecovery(true, "none", null);
            var undoOk = dshUndo.Ok && rtUndo.Ok;
            var failSubject = targetRuntime is not null && targetDsh is not null
                                  ? $"Runtime {targetRuntime.Version} + DSH {targetDsh.Version}"
                                  : targetRuntime is not null
                                      ? $"Runtime {targetRuntime.Version}"
                                      : $"DSH {targetDsh!.Version}";
            var restoredWhat = targetRuntime is not null && targetDsh is not null
                                   ? "the previous layers were restored"
                                   : targetRuntime is not null
                                       ? "the previous runtime body was restored"
                                       : "the previous layer was restored";
            var failed = undoOk
                             ? End
                                 (
                                  false, UpdateTransactionCodes.HealthFailed,
                                  $"{failSubject} failed its health check ({why}); {restoredWhat}", UpdatePhases.Failed
                                 )
                             : End
                                 (
                                  false, UpdateTransactionCodes.RollbackFailed,
                                  $"health check failed ({why}) and restoring failed: {dshUndo.Message ?? rtUndo.Message}; retried on the next start",
                                  UpdatePhases.Failed
                                 );
            return wasRunning && undoOk ? await RestartAsync(failed).ConfigureAwait(false) : failed;
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>经抽象健康探针 <see cref="DshMobile.Runtime.Hosting.IDshHost.ProbeHealthAsync" /> 验证端口、WebUI/401 及目标版本后安全收口（N-08-05）。</summary>
    private async Task<(bool Ok, string Why)> ProbeAsync(string version)
    {
        var probe = await _runtime.ProbeHealthAsync(CancellationToken.None).ConfigureAwait(false);
        if (!probe.Ok) return (false, $"probe: {probe.Code} {probe.Message}");
        if (!string.Equals(probe.DshVersion, version, StringComparison.Ordinal))
            return (false, $"running version {probe.DshVersion ?? "?"} is not {version}");
        return (true, "ready");
    }

    private async Task<UpdateResult> RestartAsync(UpdateResult r)
    {
        var s = await _runtime.StartAsync(DshProfile.Web, CancellationToken.None).ConfigureAwait(false);
        return r with
        {
            Restarted = s.Ok,
            Message = r.Message + (s.Ok
                                       ? "; DSH restarted"
                                       : $"; DSH was running before but did not restart: {s.Code} {s.Message}"),
            InstalledVersion = _runtime.State.Current.DshVersion
        };
    }

    private sealed class Relay(Action<DownloadProgress> on) : IProgress<DownloadProgress>
    {
        public void Report(DownloadProgress value)
        {
            on(value);
        }
    }
}
