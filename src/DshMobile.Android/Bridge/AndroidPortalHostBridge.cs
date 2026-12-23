#region

using _Microsoft.Android.Resource.Designer;
using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using Android.Util;
using DshMobile.App.Automation;
using DshMobile.App.Automation.Relay;
using DshMobile.App.Credentials;
using DshMobile.App.Files;
using DshMobile.App.LocalNetwork;
using DshMobile.App.Network;
using DshMobile.App.Remote;
using DshMobile.App.RuntimeUi;
using DshMobile.App.Terminal;
using DshMobile.App.Ui;
using DshMobile.Application.LocalNetwork;
using DshMobile.Application.Network;
using DshMobile.Core.Contracts;
using DshMobile.Core.Files;
using DshMobile.Core.Network;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Updates;
using DshMobile.Runtime.Automation;
using DshMobile.Runtime.Automation.Relay;
using DshMobile.Runtime.Automation.Relay.Shizuku;
using DshMobile.Runtime.Remote;
using Google.Android.Material.Dialog;

#endregion

namespace DshMobile.App.Bridge;

/// <summary>
///     Android 宿主桥接处理器：把私有回环路由分发的白名单请求转换为对宿主状态、偏好、原生页面与工作区动作的操作。
///     所有涉及界面跳转的调用都在主线程执行，并只返回脱敏结果，不暴露绝对路径或敏感凭据。
/// </summary>
internal sealed class AndroidPortalHostBridge(BridgeHost bridge) : IPortalHostBridgeHandler
{
    private const int MaxWorkspaceFileCount = 5000;
    // 运行日志最多保留的尾部行数与脱敏后的 UTF-8 总字节上限。
    private const int MaxRuntimeLogLines = 120;
    private const int MaxRuntimeLogBytes = 32 * 1024;
    private static readonly TimeSpan GitStatusTimeout = TimeSpan.FromSeconds(3);
    private readonly BridgeHost _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
    private GuestSandboxProbe? _cachedSandboxProbe;

    // 在后台线程读取或更新缓存的沙箱探测结果，避免跨线程读写竞争。
    private GuestSandboxProbe? ReadCachedSandboxProbe()
    {
        return Volatile.Read(ref _cachedSandboxProbe);
    }

    private void WriteCachedSandboxProbe(GuestSandboxProbe probe)
    {
        Volatile.Write(ref _cachedSandboxProbe, probe);
    }

    // 将任意函数调度到主线程执行；已在主线程时直接执行，避免不必要的消息往返。
    private static Task<T> RunOnMainThreadAsync<T>(Func<T> action, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        if (Looper.MyLooper() == Looper.MainLooper) return Task.FromResult(action());
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ct.Register(() => completion.TrySetCanceled(ct));
        var handler = new Handler(Looper.MainLooper!);
        var posted = handler.Post
            (
             () =>
             {
                 try
                 {
                     if (ct.IsCancellationRequested)
                     {
                         completion.TrySetCanceled(ct);
                         return;
                     }
                     completion.TrySetResult(action());
                 }
                 catch (Exception e)
                 {
                     completion.TrySetException(e);
                 }
                 finally
                 {
                     registration.Dispose();
                 }
             }
            );
        if (!posted)
        {
            registration.Dispose();
            completion.TrySetException(new InvalidOperationException("主线程调度器不可用。"));
        }
        return completion.Task;
    }

    /// <summary>读取宿主脱敏状态、偏好值与工作区摘要。</summary>
    public async Task<PortalHostBridgeResult> GetStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var workspace = await ComputeWorkspaceSummaryAsync(cancellationToken).ConfigureAwait(false);
        var context = _bridge.HostContext;
        var dshState = _bridge.Runtime.HostOwnsProcesses
            ? _bridge.Runtime.HostState?.ToString().ToLowerInvariant() ?? "unknown"
            : _bridge.Runtime.State.Current.State.ToString().ToLowerInvariant();
        var probe = ReadCachedSandboxProbe();
        var snapshot = new PortalHostBridgeSnapshot
        (
            AppVersion: _bridge.CurrentAppVersion,
            DshState: dshState,
            DshVersion: _bridge.Status.DshVersion,
            ThemeMode: UiPrefs.ThemeMode(context),
            EagerWarmup: UiPrefs.EagerWarmupEnabled(context),
            WebTouch: UiPrefs.WebTouch(context),
            TerminalHighlight: UiPrefs.TerminalSemanticHighlight(context),
            SandboxCode: probe is null ? "not_probed" : probe.Code,
            SandboxBubblewrap: probe is null ? "" : probe.Bubblewrap,
            SandboxLandlock: probe is null ? "" : probe.Landlock,
            Workspace: workspace
        );
        return PortalHostBridgeResult.Ok(snapshot);
    }

    /// <summary>更新白名单普通偏好，并返回更新后的宿主状态。</summary>
    public async Task<PortalHostBridgeResult> UpdatePrefsAsync
    (
        PortalHostBridgePrefsPatch patch,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = _bridge.HostContext;
        if (patch.ThemeMode is not null)
        {
            // 路由器已校验取值，这里再做一次兜底规范化，避免非法值落盘。
            var mode = patch.ThemeMode is UiPrefs.ThemeModeLight or UiPrefs.ThemeModeDark
                ? patch.ThemeMode!
                : UiPrefs.ThemeModeSystem;
            UiPrefs.SetThemeMode(context, mode);
        }
        if (patch.EagerWarmup is { } eagerWarmup) UiPrefs.SetEagerWarmupEnabled(context, eagerWarmup);
        if (patch.WebTouch is { } webTouch) UiPrefs.SetWebTouch(context, webTouch);
        if (patch.TerminalHighlight is { } terminalHighlight) UiPrefs.SetTerminalSemanticHighlight(context, terminalHighlight);
        if (patch.ThemeMode is not null)
            await RunOnMainThreadAsync(() =>
                                     {
                                         UiPrefs.ApplyThemeMode(context);
                                         return true;
                                     },
                                     cancellationToken)
               .ConfigureAwait(false);
        return await GetStateAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>触发只读命令沙箱探测。</summary>
    public async Task<PortalHostBridgeResult> ProbeSandboxAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var probe = await _bridge.CheckCommandSandboxAsync().ConfigureAwait(false);
        if (probe is null) return PortalHostBridgeResult.Unavailable("沙箱探测当前忙，请稍后重试。");
        WriteCachedSandboxProbe(probe);
        return PortalHostBridgeResult.Ok(new PortalSandboxProbeResult(probe.Code, probe.Bubblewrap, probe.Landlock));
    }

    /// <summary>拉起白名单原生界面或重载确认。</summary>
    public async Task<PortalHostBridgeResult> OpenNativeAsync(string target, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await RunOnMainThreadAsync(() => OpenNativeOnMainThread(target), cancellationToken).ConfigureAwait(false);
    }

    // 在主线程按白名单分派原生目标；未知目标返回稳定错误码。
    private PortalHostBridgeResult OpenNativeOnMainThread(string target)
    {
        switch (target)
        {
            case "runtime":
                return LaunchNativeActivity(typeof(RuntimeActivity), target, null);
            case "updates":
                return LaunchNativeActivity
                    (typeof(RuntimeActivity), target, intent => intent.PutExtra(RuntimeActivity.ExtraFocusUpdates, true));
            case "automation":
                return LaunchNativeActivity(typeof(AutomationActivity), target, null);
            case "remote":
                return LaunchNativeActivity(typeof(RemoteActivity), target, null);
            case "network":
                return LaunchNativeActivity(typeof(NetworkSettingsActivity), target, null);
            case "terminal":
                return LaunchNativeActivity(typeof(TerminalActivity), target, null);
            case "credentials":
                return LaunchNativeActivity(typeof(CredentialsActivity), target, null);
            case "workspace_files":
                if (MainActivity.ForegroundActivity is not { } filesActivity)
                    return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法切换到工作区页面。");
                filesActivity.EnsureFilesTabVisible();
                return PortalHostBridgeResult.Ok(new { target });
            case "reload_chat":
                if (MainActivity.ForegroundActivity is { } chatActivity && chatActivity.TriggerOfficialChatReloadFromBridge())
                    return PortalHostBridgeResult.Ok(new { target });
                return PortalHostBridgeResult.Unavailable("当前对话页面不可重载，请确认服务已就绪。");
            default:
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_UNKNOWN_TARGET, "不支持的原生目标。");
        }
    }

    // 优先复用前台主界面作为启动上下文；不在前台时为意图补充新任务标志，避免从非界面上下文启动失败。
    private PortalHostBridgeResult LaunchNativeActivity(Type activityType, string target, Action<Intent>? configure)
    {
        var foreground = MainActivity.ForegroundActivity;
        var context = foreground is not null ? (Context)foreground : _bridge.HostContext;
        var intent = new Intent(context, activityType);
        if (foreground is null) intent.AddFlags(ActivityFlags.NewTask);
        configure?.Invoke(intent);
        context.StartActivity(intent);
        return PortalHostBridgeResult.Ok(new { target });
    }

    /// <summary>读取工作区文件数与 Git 变更数等脱敏摘要。</summary>
    public async Task<PortalHostBridgeResult> GetWorkspaceSummaryAsync(CancellationToken cancellationToken)
    {
        var summary = await ComputeWorkspaceSummaryAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(summary);
    }

    // 在后台线程统计工作区摘要；大目录、符号链接与受保护目录都要安全跳过，且绝不输出绝对路径。
    private Task<PortalWorkspaceSummary> ComputeWorkspaceSummaryAsync(CancellationToken ct)
    {
        return Task.Run
            (
             async () =>
             {
                 ct.ThrowIfCancellationRequested();
                 var root = _bridge.Layout.UserDataDir;
                 if (!Directory.Exists(root)) return PortalWorkspaceSummary.Empty;
                 var fs = new WorkspaceFileSystem(root);
                 var fileCount = CountWorkspaceFiles(fs, ct);
                 var projectName = ResolveWorkspaceProjectName(root);
                 var isGitRepo = Directory.Exists(Path.Combine(fs.Root, ".git")) ||
                                 FileListing.DiscoverGitRepositories(fs, "").Count > 0;
                 var gitChangedCount = 0;
                 if (isGitRepo && _bridge.CreateWorkspaceGitService() is { } gitService)
                 {
                     try
                     {
                         using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                         timeout.CancelAfter(GitStatusTimeout);
                         var status = await gitService.GetStatusAsync("", timeout.Token).ConfigureAwait(false);
                         isGitRepo = status.IsRepository;
                         if (status.IsRepository) gitChangedCount = status.Changes.Count;
                     }
                     catch (Exception e) when (e is System.OperationCanceledException or IOException or UnauthorizedAccessException or WorkspaceException)
                     {
                         gitChangedCount = 0;
                     }
                     catch (Exception e)
                     {
                         Log.Warn("DshMobile", "portal host bridge: git status failed: " + e.Message);
                         gitChangedCount = 0;
                     }
                 }
                 return new PortalWorkspaceSummary(projectName, fileCount, gitChangedCount, isGitRepo);
             },
             ct
            );
    }

    // 广度优先遍历工作区，跳过 `.git`、`.dsh` 与符号链接，并在达到上限后停止，防止超大目录拖慢界面。
    private static int CountWorkspaceFiles(WorkspaceFileSystem fs, CancellationToken ct)
    {
        var count = 0;
        var pending = new Queue<string>();
        pending.Enqueue("");
        while (pending.Count > 0 && count < MaxWorkspaceFileCount)
        {
            ct.ThrowIfCancellationRequested();
            var directory = pending.Dequeue();
            IReadOnlyList<WorkspaceEntry> entries;
            try
            {
                entries = fs.List(directory);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or WorkspaceException)
            {
                continue;
            }
            foreach (var entry in entries)
            {
                if (count >= MaxWorkspaceFileCount) break;
                if (entry.LinkTarget is not null) continue;
                if (entry.Kind == WorkspaceEntryKind.Directory)
                {
                    if (entry.Name is ".git" or ".dsh") continue;
                    pending.Enqueue(entry.RelativePath);
                }
                else if (entry.Kind == WorkspaceEntryKind.File)
                {
                    count++;
                }
            }
        }
        return count;
    }

    // 项目名只取非空目录名，空目录或异常时回退为固定占位名，确保不泄露绝对路径。
    private static string ResolveWorkspaceProjectName(string root)
    {
        try
        {
            var name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return string.IsNullOrWhiteSpace(name) ? "projects" : name;
        }
        catch (Exception)
        {
            return "projects";
        }
    }

    /// <summary>触发原生文件选择器导入文件至工作区。</summary>
    public async Task<PortalHostBridgeResult> ImportWorkspaceFileAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await RunOnMainThreadAsync
            (
             () =>
             {
                 if (MainActivity.ForegroundActivity is not { } activity)
                     return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开文件导入。");
                 var files = activity.EnsureFilesTabVisible();
                 return files is null || !files.TriggerImportFromBridge()
                     ? PortalHostBridgeResult.Unavailable("工作区文件页尚未就绪，请稍后重试。")
                     : PortalHostBridgeResult.Ok(new { started = true });
             },
             cancellationToken
            ).ConfigureAwait(false);
    }

    /// <summary>对工作区相对路径执行白名单原生动作。</summary>
    public async Task<PortalHostBridgeResult> RunWorkspaceActionAsync
    (
        string action,
        string? relativePath,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action)
        {
            case "open_native_files":
                return await OpenNativeFilesAsync(relativePath, cancellationToken).ConfigureAwait(false);
            case "open_native_diff":
                return await OpenNativeDiffAsync(relativePath, cancellationToken).ConfigureAwait(false);
            case "export_saf":
                return await ExportSafAsync(relativePath, cancellationToken).ConfigureAwait(false);
            default:
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "不支持的工作区动作。");
        }
    }

    // 打开原生工作区文件页；相对路径可选，非法或受保护路径直接返回稳定错误。
    private async Task<PortalHostBridgeResult> OpenNativeFilesAsync(string? relativePath, CancellationToken ct)
    {
        string? normalized = null;
        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            try
            {
                normalized = WorkspaceFileSystem.NormalizeRelative(relativePath);
            }
            catch (WorkspaceException)
            {
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
            }
            if (normalized.Length == 0 || WorkspaceFileSystem.IsProtected(normalized))
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
        }
        return await RunOnMainThreadAsync
            (
             () =>
             {
                 if (MainActivity.ForegroundActivity is not { } activity)
                     return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法切换到工作区页面。");
                 activity.EnsureFilesTabVisible(normalized, preferDiff: false);
                 return PortalHostBridgeResult.Ok(new { action = "open_native_files", relativePath = normalized });
             },
             ct
            ).ConfigureAwait(false);
    }

    // 打开原生差异审查页；未指定文件时要求前台主界面直接切到 Git 变更视图。
    private async Task<PortalHostBridgeResult> OpenNativeDiffAsync(string? relativePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return await RunOnMainThreadAsync
                (
                 () =>
                 {
                     if (MainActivity.ForegroundActivity is not { } activity)
                         return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开 Git 变更。");
                     var files = activity.EnsureFilesTabVisible();
                     if (files is null)
                         return PortalHostBridgeResult.Unavailable("工作区文件页尚未就绪，请稍后重试。");
                     files.OpenGitChangesFromBridge();
                     return PortalHostBridgeResult.Ok(new { action = "open_native_diff" });
                 },
                 ct
                ).ConfigureAwait(false);
        }

        string normalized;
        try
        {
            normalized = WorkspaceFileSystem.NormalizeRelative(relativePath);
        }
        catch (WorkspaceException)
        {
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
        }
        if (normalized.Length == 0 || WorkspaceFileSystem.IsProtected(normalized))
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");

        var root = _bridge.Layout.UserDataDir;
        if (Directory.Exists(root))
        {
            try
            {
                var fs = new WorkspaceFileSystem(root);
                _ = fs.Resolve(normalized);
            }
            catch (WorkspaceException)
            {
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
            }
            catch (IOException)
            {
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
            }
            catch (UnauthorizedAccessException)
            {
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
            }
        }

        return await RunOnMainThreadAsync
            (
             () =>
             {
                 var foreground = MainActivity.ForegroundActivity;
                 var context = foreground is not null ? (Context)foreground : _bridge.HostContext;
                 var intent = DiffReviewActivity.CreateWorkspaceIntent(context, normalized);
                 if (foreground is null) intent.AddFlags(ActivityFlags.NewTask);
                 context.StartActivity(intent);
                 return PortalHostBridgeResult.Ok(new { action = "open_native_diff", relativePath = normalized });
             },
             ct
            ).ConfigureAwait(false);
    }

    // 通过原生文件选择器导出单个工作区文件；先做工作区边界、符号链接、保护目录与存在性校验。
    private async Task<PortalHostBridgeResult> ExportSafAsync(string? relativePath, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "缺少导出路径。");
        string normalized;
        try
        {
            normalized = WorkspaceFileSystem.NormalizeRelative(relativePath);
        }
        catch (WorkspaceException)
        {
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
        }
        if (normalized.Length == 0 || WorkspaceFileSystem.IsProtected(normalized))
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");

        var root = _bridge.Layout.UserDataDir;
        if (!Directory.Exists(root))
            return PortalHostBridgeResult.Unavailable("工作区尚未就绪，请稍后重试。");
        string full;
        try
        {
            var fs = new WorkspaceFileSystem(root);
            full = fs.Resolve(normalized);
            if (!full.StartsWith(fs.Root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
        }
        catch (Exception e) when (e is WorkspaceException or IOException or UnauthorizedAccessException)
        {
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_PATH, "工作区路径无效。");
        }
        if (!File.Exists(full))
            return PortalHostBridgeResult.Error(404, PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, "目标文件不存在。");

        return await RunOnMainThreadAsync
            (
             () =>
             {
                 if (MainActivity.ForegroundActivity is not { } activity)
                     return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开文件导出。");
                 var files = activity.EnsureFilesTabVisible();
                 if (files is null || !files.TriggerExportFromBridge(normalized))
                     return PortalHostBridgeResult.Unavailable("工作区文件页尚未就绪，请稍后重试。");
                 return PortalHostBridgeResult.Ok(new { started = true, relativePath = normalized });
             },
             ct
            ).ConfigureAwait(false);
    }

    /// <summary>读取运行与更新状态快照。</summary>
    public async Task<PortalHostBridgeResult> GetRuntimeInfoAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = await BuildRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(info);
    }

    /// <summary>读取运行层脱敏日志：最多尾部 120 行与 32 KiB，始终保持完整行。</summary>
    public Task<PortalHostBridgeResult> GetRuntimeLogsAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rawLines = _bridge.LogText.Split(["\r\n", "\n"], StringSplitOptions.None);
        var lineTruncated = rawLines.Length > MaxRuntimeLogLines;
        var startIndex = Math.Max(0, rawLines.Length - MaxRuntimeLogLines);
        var redactedLines = new List<string>(rawLines.Length - startIndex);
        for (var i = startIndex; i < rawLines.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            redactedLines.Add(LogRedactor.Redact(rawLines[i]));
        }

        var keptLines = new List<string>();
        var totalBytes = 0;
        var byteTruncated = false;
        for (var i = redactedLines.Count - 1; i >= 0; i--)
        {
            var line = redactedLines[i];
            // 计入换行符占用的 1 字节，确保最终序列化后的 UTF-8 体积不超过上限。
            var lineBytes = System.Text.Encoding.UTF8.GetByteCount(line) + (keptLines.Count > 0 ? 1 : 0);
            if (totalBytes + lineBytes > MaxRuntimeLogBytes)
            {
                byteTruncated = true;
                break;
            }

            totalBytes += lineBytes;
            keptLines.Add(line);
        }

        keptLines.Reverse();
        var result = new PortalRuntimeLogsResult(keptLines, lineTruncated || byteTruncated);
        return Task.FromResult(PortalHostBridgeResult.Ok(result));
    }

    /// <summary>更新运行与更新通道及自动检查开关，并返回最新运行信息。</summary>
    public async Task<PortalHostBridgeResult> UpdateRuntimeChannelAsync
    (
        PortalRuntimeChannelPatch patch,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(patch);
        var context = _bridge.HostContext;
        if (patch.Channel is not null) UiPrefs.SetUpdateChannel(context, patch.Channel);
        if (patch.AutoCheckUpdates is { } autoCheckUpdates)
            UiPrefs.SetAutoCheckUpdatesEnabled(context, autoCheckUpdates);
        var info = await BuildRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(info);
    }

    /// <summary>检查运行层或应用更新；失败时返回脱敏后的稳定错误码与消息。</summary>
    public async Task<PortalHostBridgeResult> CheckRuntimeUpdateAsync
    (
        PortalRuntimeCheckUpdateRequest request,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (_bridge.IsBusy) return PortalHostBridgeResult.Unavailable("宿主正在执行其他操作，请稍后重试。");
        var channel = request.Channel ?? UiPrefs.UpdateChannel(_bridge.HostContext);
        var result = await _bridge.RunUpdateCheckForResultAsync(channel).ConfigureAwait(false);
        if (result is null) return PortalHostBridgeResult.Unavailable("更新检查未返回结果。");
        if (!result.Ok)
        {
            return PortalHostBridgeResult.Error
                (
                 502, PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE,
                 LogRedactor.Redact($"{result.Code}: {result.Message}")
                );
        }

        var info = await BuildRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(info);
    }

    /// <summary>重启运行层：宿主在运行时重启宿主，停机状态则重新启动。</summary>
    public async Task<PortalHostBridgeResult> RestartRuntimeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_bridge.IsBusy) return PortalHostBridgeResult.Unavailable("宿主正在执行其他操作，请稍后重试。");
        if (_bridge.Runtime.HostOwnsProcesses)
        {
            var result = await _bridge.RunRestartForPluginsAsync(cancellationToken).ConfigureAwait(false);
            if (!result.Ok)
            {
                return PortalHostBridgeResult.Error
                    (
                     503, PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE,
                     LogRedactor.Redact($"{result.Code}: {result.Message}")
                    );
            }
        }
        else
        {
            await _bridge.RunStartAsync().ConfigureAwait(false);
            if (_bridge.LastOutcome is { Ok: false } outcome)
            {
                return PortalHostBridgeResult.Error
                    (
                     503, PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE,
                     LogRedactor.Redact($"{outcome.Code}: {outcome.Message}")
                    );
            }
        }

        var info = await BuildRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(info);
    }

    /// <summary>停止运行层；停止失败时如实返回错误，不伪造成功。</summary>
    public async Task<PortalHostBridgeResult> StopRuntimeAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_bridge.IsBusy) return PortalHostBridgeResult.Unavailable("宿主正在执行其他操作，请稍后重试。");
        await _bridge.RunStopAsync().ConfigureAwait(false);
        if (_bridge.LastOutcome is { Ok: false } outcome)
        {
            return PortalHostBridgeResult.Error
                (
                 503, PortalHostBridgeCodes.HOST_BRIDGE_UNAVAILABLE,
                 LogRedactor.Redact($"{outcome.Code}: {outcome.Message}")
                );
        }

        var info = await BuildRuntimeInfoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(info);
    }

    /// <summary>应用更新：在当前通道已有检查结果的前提下，于主线程弹出原生确认弹窗。</summary>
    public async Task<PortalHostBridgeResult> ApplyRuntimeUpdateAsync
    (
        PortalRuntimeApplyUpdateRequest request,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        if (_bridge.IsBusy) return PortalHostBridgeResult.Unavailable("宿主正在执行其他操作，请稍后重试。");
        var channel = UiPrefs.UpdateChannel(_bridge.HostContext);
        if (_bridge.LastCheck is not { Ok: true } check ||
            !string.Equals(_bridge.LastCheckChannel, channel, StringComparison.Ordinal))
        {
            return PortalHostBridgeResult.Error
                (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "请先在当前通道检查更新。");
        }

        var plan = UpdatePlanner.Plan(check.Choices);
        var wantsAppUpdate = request.Kind == "app" ||
                             (request.Kind is null && !plan.HasLayerWork && plan.HasAppUpdate);
        if (wantsAppUpdate)
        {
            if (plan.App is not { } appArtifact)
            {
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "当前没有可用的应用更新。");
            }

            return await RunOnMainThreadAsync
                (
                 () =>
                 {
                     if (MainActivity.ForegroundActivity is not { } activity)
                         return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开更新确认弹窗。");
                     UpdateUi.ShowConfirmAppUpdateDialog(activity, _bridge, appArtifact);
                     return PortalHostBridgeResult.Ok(new { started = true, kind = "app" });
                 },
                 cancellationToken
                ).ConfigureAwait(false);
        }

        if (!plan.HasLayerWork)
        {
            return PortalHostBridgeResult.Error
                (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "当前没有可用的运行层更新。");
        }

        return await RunOnMainThreadAsync
            (
             () =>
             {
                 if (MainActivity.ForegroundActivity is not { } activity)
                     return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开更新确认弹窗。");
                 UpdateUi.ShowConfirmInstallDialog(activity, _bridge, plan);
                 return PortalHostBridgeResult.Ok(new { started = true, kind = "layers" });
             },
             cancellationToken
            ).ConfigureAwait(false);
    }

    // 组装运行与更新状态快照；更新摘要仅在检查结果与当前通道一致时基于验证过的检查结果计算。
    private async Task<PortalRuntimeInfo> BuildRuntimeInfoAsync(CancellationToken ct)
    {
        var context = _bridge.HostContext;
        var facts = await _bridge.Runtime.ReadFactsAsync(ct).ConfigureAwait(false);
        var installed = InstalledVersionsReader.Read(_bridge.Layout, _bridge.CurrentAppVersion);
        var dshState = _bridge.Runtime.HostOwnsProcesses
            ? _bridge.Runtime.HostState?.ToString().ToLowerInvariant() ?? "unknown"
            : _bridge.Runtime.State.Current.State.ToString().ToLowerInvariant();
        var channel = UiPrefs.UpdateChannel(context);
        var autoCheckUpdates = UiPrefs.AutoCheckUpdatesEnabled(context);
        var hasUpdate = false;
        string? updateTarget = null;
        string? updateSummary = null;
        if (_bridge.LastCheck is { Ok: true } check &&
            string.Equals(_bridge.LastCheckChannel, channel, StringComparison.Ordinal))
        {
            var plan = UpdatePlanner.Plan(check.Choices);
            hasUpdate = plan.HasWork;
            updateTarget = plan.HasLayerWork && plan.HasAppUpdate
                               ? "layers+app"
                               : plan.HasLayerWork
                                   ? "layers"
                                   : plan.HasAppUpdate
                                       ? "app"
                                       : null;
            updateSummary = plan.HasWork ? UpdateUi.DescribePlan(plan) : null;
        }

        var lastErrorCode = _bridge.Status.ErrorCode ??
                            (_bridge.LastOutcome is { Ok: false } outcome ? outcome.Code : null);
        return new PortalRuntimeInfo
            (
             AppVersion: _bridge.CurrentAppVersion,
             DshState: dshState,
             DshVersion: facts.DshVersion ?? installed.Dsh ?? _bridge.Status.DshVersion,
             RuntimeVersion: installed.Runtime,
             Channel: channel,
             AutoCheckUpdates: autoCheckUpdates,
             HostOwnsProcesses: _bridge.Runtime.HostOwnsProcesses,
             IsBusy: _bridge.IsBusy,
             CurrentOperation: _bridge.CurrentOperation,
             HasUpdate: hasUpdate,
             UpdateTarget: updateTarget,
             UpdateSummary: updateSummary,
             LastErrorCode: lastErrorCode,
             RuntimeInstalled: facts.RuntimeInstalled,
             LinkShimOk: facts.LinkShim,
             FreeBytes: facts.FreeBytes
            );
    }

    /// <summary>读取网络与镜像状态快照。</summary>
    public Task<PortalHostBridgeResult> GetNetworkStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(PortalHostBridgeResult.Ok(BuildNetworkStateDto()));
    }

    /// <summary>触发网络源延迟探测与获胜源选择，完成后返回最新状态快照。</summary>
    public async Task<PortalHostBridgeResult> ProbeNetworkAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _bridge.Network.RefreshAsync(true, "host_bridge", cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(BuildNetworkStateDto());
    }

    /// <summary>更新网络与镜像配置补丁；任一步返回稳定错误码时立即失败，不伪造成功。</summary>
    public async Task<PortalHostBridgeResult> UpdateNetworkConfigAsync
    (
        PortalNetworkConfigPatch patch,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(patch);
        if (patch.AutoProbe is { } autoProbe)
        {
            var autoProbeCode = await _bridge.Network.SetAutoProbeAsync(autoProbe).ConfigureAwait(false);
            if (autoProbeCode is not null)
            {
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, autoProbeCode);
            }
        }

        if (patch.ProxyEnabled is not null || patch.HasProxyUrl)
        {
            var currentProxy = _bridge.Network.State.Proxy;
            var nextEnabled = patch.ProxyEnabled ?? currentProxy?.Enabled ?? false;
            var nextUrl = patch.HasProxyUrl
                              ? string.IsNullOrWhiteSpace(patch.ProxyUrl) ? null : patch.ProxyUrl!.Trim()
                              : currentProxy?.Url;
            var proxyCode = await _bridge.Network.SetProxyAsync(new NetworkProxyConfig(nextEnabled, nextUrl))
                                          .ConfigureAwait(false);
            if (proxyCode is not null)
            {
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, proxyCode);
            }
        }

        if (patch.PinnedKind is { } pinnedKind && patch.PinnedId is { } pinnedId)
        {
            var kind = pinnedKind == "npm" ? SourceKind.Npm : SourceKind.GitHub;
            var pinCode = await _bridge.Network.SetPinnedSourceAsync(kind, pinnedId).ConfigureAwait(false);
            if (pinCode is not null)
            {
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, pinCode);
            }
        }

        if (patch.EndpointId is { } endpointId && patch.EndpointEnabled is { } endpointEnabled)
        {
            var endpointCode = await _bridge.Network.SetEndpointEnabledAsync(endpointId, endpointEnabled)
                                             .ConfigureAwait(false);
            if (endpointCode is not null)
            {
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, endpointCode);
            }
        }

        return PortalHostBridgeResult.Ok(BuildNetworkStateDto());
    }

    /// <summary>新增或更新一个自定义网络源；失败时返回协调器的稳定错误码。</summary>
    public async Task<PortalHostBridgeResult> UpsertNetworkSourceAsync
    (
        PortalNetworkSourceUpsertRequest request,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);
        var kind = request.Kind == "npm" ? SourceKind.Npm : SourceKind.GitHub;
        var mode = request.Mode switch
                   {
                       "prefix_proxy" => SourceRouteMode.PrefixProxy,
                       "mirror_base"  => SourceRouteMode.MirrorBase,
                       _              => SourceRouteMode.Direct
                   };
        var endpoint = new SourceEndpoint
            (
             request.Id ?? string.Empty,
             request.Name,
             kind,
             request.BaseUrl,
             mode,
             IsOfficial: false,
             IsBuiltIn: false,
             Enabled: request.Enabled,
             RequiresAuthentication: request.RequiresAuthentication
            );
        var code = await _bridge.Network.AddOrUpdateSourceAsync(endpoint).ConfigureAwait(false);
        if (code is not null)
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, code);

        return PortalHostBridgeResult.Ok(BuildNetworkStateDto());
    }

    /// <summary>删除指定标识的自定义网络源；失败时返回协调器的稳定错误码。</summary>
    public async Task<PortalHostBridgeResult> DeleteNetworkSourceAsync
    (
        string id,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var code = await _bridge.Network.RemoveSourceAsync(id).ConfigureAwait(false);
        if (code is not null)
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, code);

        return PortalHostBridgeResult.Ok(BuildNetworkStateDto());
    }

    // 将协调器内部状态映射为页面可用的网络与镜像快照，并用当前配置填充真实源地址。
    private PortalNetworkStateDto BuildNetworkStateDto()
    {
        var state = _bridge.Network.State;
        var npmBaseUrls = _bridge.Network.SnapshotSourceBaseUrls(SourceKind.Npm);
        var githubBaseUrls = _bridge.Network.SnapshotSourceBaseUrls(SourceKind.GitHub);
        var npm = state.Npm.Select(view => MapNetworkSource(view, npmBaseUrls)).ToList();
        var github = state.GitHub.Select(view => MapNetworkSource(view, githubBaseUrls)).ToList();
        var npmWinner = state.NpmWinner is { } npmWinnerSource ? MapNetworkSource(npmWinnerSource, npmBaseUrls) : null;
        var githubWinner = state.GitHubWinner is { } githubWinnerSource ? MapNetworkSource(githubWinnerSource, githubBaseUrls) : null;
        return new PortalNetworkStateDto
            (
             AutoProbe: state.AutoProbe,
             Probing: state.Probing,
             Proxy: new PortalNetworkProxyDto(state.Proxy?.Enabled ?? false, state.Proxy?.Url),
             LastProbeUtc: state.LastProbeUtc?.ToString("O"),
             UserNpmrcPresent: _bridge.Network.Environment?.UserNpmrcPresent == true,
             GithubWinner: githubWinner,
             NpmWinner: npmWinner,
             Github: github,
             Npm: npm
            );
    }

    // 映射单条网络源视图；类别与路由模式转为页面约定的稳定字符串。
    private static PortalNetworkSourceDto MapNetworkSource
    (
        NetworkSourceView view,
        IReadOnlyDictionary<string, string> baseUrls
    )
    {
        var mode = view.Mode switch
                   {
                       SourceRouteMode.PrefixProxy => "prefix_proxy",
                       SourceRouteMode.MirrorBase  => "mirror_base",
                       _                           => "direct"
                   };
        return new PortalNetworkSourceDto
            (
             Id: view.Id,
             Name: view.Name,
             Kind: view.Kind == SourceKind.Npm ? "npm" : "github",
             Mode: mode,
             BaseUrl: baseUrls.TryGetValue(view.Id, out var baseUrl) ? baseUrl : string.Empty,
             Official: view.Official,
             BuiltIn: view.BuiltIn,
             Enabled: view.Enabled,
             Pinned: view.Pinned,
             LatencyMs: view.LatencyMs,
             Reachable: view.Reachable,
             ErrorCode: view.ErrorCode
            );
    }

    /// <summary>读取权限与自动化状态快照。</summary>
    public async Task<PortalHostBridgeResult> GetAutomationStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dto = await BuildAutomationStateDtoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(dto);
    }

    /// <summary>更新权限与自动化策略补丁：通道策略写入偏好，按需启停 C# 中继宿主。</summary>
    public async Task<PortalHostBridgeResult> UpdateAutomationPolicyAsync
    (
        PortalAutomationPolicyPatch patch,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(patch);
        var context = _bridge.HostContext;
        if (patch.SurfacePreference is { } surfacePreference)
        {
            var next = surfacePreference == "background_preferred"
                           ? SurfacePreference.BackgroundPreferred
                           : SurfacePreference.Foreground;
            var editor = context.GetSharedPreferences(RelaySurfaces.PrefsFile, FileCreationMode.Private)!.Edit()!;
            editor.PutString(RelaySurfaces.PreferenceKey, next.Name());
            // 同步提交，确保随后通知宿主刷新时读到的是新偏好。
            editor.Commit();
            CsRelay.Host?.OnPreferencesChanged();
            _bridge.Note($"relay surface preference -> {next.Name()} (host bridge)");
        }

        if (patch.RelayEnabled is { } relayEnabled)
        {
            if (relayEnabled)
            {
                var (registered, stageError) = await Task.Run
                    (
                     () => CsRelay.StartGuest(_bridge.HostContext, _bridge.Layout),
                     cancellationToken
                    ).ConfigureAwait(false);
                _bridge.Note
                    (
                     $"relay start (host bridge): ui_* layer {(registered ? "registered" : stageError is null ? "conflict" : "not registered")}, stage {(stageError is null ? "ok" : "failed")}"
                    );
                // 脚本暂存失败时如实返回不可用，绝不把未注册的中继伪装成启动成功。
                if (stageError is not null)
                    return PortalHostBridgeResult.Unavailable("自动化层暂存失败：" + LogRedactor.Redact(stageError));
            }
            else
            {
                var removed = await Task.Run
                    (
                     () => CsRelay.StopGuest(_bridge.Layout.UserDataDir),
                     cancellationToken
                    ).ConfigureAwait(false);
                _bridge.Note
                    (
                     $"relay stop (host bridge): ui_* layer {(removed ? "removed" : "left (not ours)")}"
                    );
            }
        }

        var dto = await BuildAutomationStateDtoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(dto);
    }

    /// <summary>按白名单打开指定系统权限的授权入口；不代替系统授予任何权限。</summary>
    public async Task<PortalHostBridgeResult> RequestAutomationPermissionAsync
    (
        string permission,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        PortalHostBridgeResult? failure;
        switch (permission)
        {
            case "accessibility":
                failure = await RunOnMainThreadAsync(OpenAccessibilitySettingsOnMainThread, cancellationToken)
                               .ConfigureAwait(false);
                break;
            case "overlay":
                failure = await RunOnMainThreadAsync(OpenOverlaySettingsOnMainThread, cancellationToken)
                               .ConfigureAwait(false);
                break;
            case "notifications":
                failure = await RunOnMainThreadAsync(OpenNotificationSettingsOnMainThread, cancellationToken)
                               .ConfigureAwait(false);
                break;
            case "shizuku":
                failure = await RunOnMainThreadAsync(RequestShizukuOnMainThread, cancellationToken)
                               .ConfigureAwait(false);
                break;
            case "local_network":
            {
                var requestTask = await RunOnMainThreadAsync
                    (
                     RequestLocalNetworkOnMainThread,
                     cancellationToken
                    ).ConfigureAwait(false);
                // 在主线程拉起授权流程后，于后台等待用户作答，避免阻塞界面线程。
                var decision = await requestTask.ConfigureAwait(false);
                if (decision is null)
                    return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法请求本地网络权限。");

                failure = null;
                break;
            }
            default:
                return PortalHostBridgeResult.Error
                    (400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, "不支持的权限类型。");
        }

        if (failure is not null) return failure;
        var dto = await BuildAutomationStateDtoAsync(cancellationToken).ConfigureAwait(false);
        return PortalHostBridgeResult.Ok(dto);
    }

    // 在主线程打开无障碍服务详情页；失败回退到无障碍设置总页。
    private static PortalHostBridgeResult? OpenAccessibilitySettingsOnMainThread()
    {
        if (MainActivity.ForegroundActivity is not { } activity)
            return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开无障碍设置。");
        try
        {
            var component = new ComponentName(activity.PackageName!, "dshmobile.relay.DshAccessibilityService")
               .FlattenToString();
            var details = new Intent("android.settings.ACCESSIBILITY_DETAILS_SETTINGS");
            details.PutExtra(Intent.ExtraComponentName, component);
            activity.StartActivity(details);
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
        }

        try
        {
            activity.StartActivity(new Intent(Settings.ActionAccessibilitySettings));
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
            return PortalHostBridgeResult.Unavailable("无法打开无障碍设置页面。");
        }
    }

    // 在主线程打开悬浮窗权限页；优先带 package 参数，失败回退到总列表。
    private static PortalHostBridgeResult? OpenOverlaySettingsOnMainThread()
    {
        if (MainActivity.ForegroundActivity is not { } activity)
            return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开悬浮窗权限设置。");
        try
        {
            activity.StartActivity
                (
                 new Intent
                     (
                      Settings.ActionManageOverlayPermission,
                      Android.Net.Uri.Parse("package:" + activity.PackageName)
                     )
                );
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
        }

        try
        {
            activity.StartActivity(new Intent(Settings.ActionManageOverlayPermission));
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
            return PortalHostBridgeResult.Unavailable("无法打开悬浮窗权限设置页面。");
        }
    }

    // 在主线程打开通知设置页；失败回退到应用详情页。
    private static PortalHostBridgeResult? OpenNotificationSettingsOnMainThread()
    {
        if (MainActivity.ForegroundActivity is not { } activity)
            return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法打开通知设置。");
        try
        {
            var intent = new Intent(Settings.ActionAppNotificationSettings);
            intent.PutExtra(Settings.ExtraAppPackage, activity.PackageName);
            activity.StartActivity(intent);
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
        }

        try
        {
            activity.StartActivity
                (
                 new Intent
                     (
                      Settings.ActionApplicationDetailsSettings,
                      Android.Net.Uri.Parse("package:" + activity.PackageName)
                     )
                );
            return null;
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.SecurityException or System.Security.SecurityException)
        {
            return PortalHostBridgeResult.Unavailable("无法打开通知设置页面。");
        }
    }

    // 在主线程请求 Shizuku 授权；实际授权结果始终以 Shizuku 自身返回为准。
    private static PortalHostBridgeResult? RequestShizukuOnMainThread()
    {
        if (MainActivity.ForegroundActivity is null)
            return PortalHostBridgeResult.Unavailable("当前未在前台主界面，无法请求 Shizuku 授权。");
        ShizukuClient.RequestIfNeeded(out _);
        return null;
    }

    // 在主线程发起本地网络权限确认与系统申请；无前台 Activity 时返回 null 交由调用方降级。
    private static Task<LocalNetworkDecision?> RequestLocalNetworkOnMainThread()
    {
        if (MainActivity.ForegroundActivity is not { } activity)
            return Task.FromResult<LocalNetworkDecision?>(null);
        return AwaitLocalNetworkDecisionAsync(LocalNetworkAccess.EnsureAsync(activity));
    }

    // 等待主线程上拉起的本地网络授权流程结束，并保持回到主线程上下文。
    private static async Task<LocalNetworkDecision?> AwaitLocalNetworkDecisionAsync
    (
        Task<LocalNetworkDecision> decision
    )
    {
        return await decision.ConfigureAwait(true);
    }

    // 在后台汇总中继阶段、无障碍、悬浮窗、Shizuku、本地网络与通道偏好等状态。
    private async Task<PortalAutomationStateDto> BuildAutomationStateDtoAsync(CancellationToken ct)
    {
        var context = _bridge.HostContext;
        return await Task.Run
                   (
                    () =>
                    {
                        ct.ThrowIfCancellationRequested();
                        var status = CsRelay.Host?.Status();
                        var phase = status?.Phase ?? RelayRuntimePhase.Stopped;
                        var relayPhase = phase switch
                                         {
                                             RelayRuntimePhase.Starting => "starting",
                                             RelayRuntimePhase.Running  => "running",
                                             RelayRuntimePhase.Degraded => "degraded",
                                             _                          => "stopped"
                                         };
                        var probe = ShizukuClient.Probe();
                        var shizukuState = ShizukuConnection.Decide(probe) switch
                                           {
                                               ShizukuConnectState.Granted           => "granted",
                                               ShizukuConnectState.CanRequest        => "can_request",
                                               ShizukuConnectState.PermanentlyDenied => "permanently_denied",
                                               ShizukuConnectState.Unsupported       => "unsupported",
                                               _                                     => "not_running"
                                           };
                        var registered = UiToolsRegistration.IsRegistered(_bridge.Layout.UserDataDir);
                        var localNetworkState = LocalNetworkAccess.Current(context) switch
                                                {
                                                    LocalNetworkDecision.Granted       => "granted",
                                                    LocalNetworkDecision.NeedsPermission => "needs_permission",
                                                    LocalNetworkDecision.NotRequired   => "not_required",
                                                    _                                  => "undeclared"
                                                };
                        var overlayGranted = Settings.CanDrawOverlays(context);
                        var a11yBound = DshAccessibilityService.Instance is not null;
                        string accessibilityState;
                        if (a11yBound)
                        {
                            accessibilityState = "enabled";
                        }
                        else if (status?.AccessibilityGap is { } gap)
                        {
                            accessibilityState = gap == AccessibilityGap.NotBound ? "not_bound" : "revoked";
                        }
                        else
                        {
                            var listed =
                                (Settings.Secure.GetString
                                     (context.ContentResolver, Settings.Secure.EnabledAccessibilityServices) ?? "")
                               .Split(':')
                               .Any(c => c.StartsWith(context.PackageName + "/", StringComparison.OrdinalIgnoreCase));
                            accessibilityState = listed ? "not_bound" : "revoked";
                        }

                        var rawPreference = context.GetSharedPreferences
                                                (RelaySurfaces.PrefsFile, FileCreationMode.Private)!
                                           .GetString(RelaySurfaces.PreferenceKey, null);
                        var surfacePreference = RelaySurfaces.ParsePreference(rawPreference) ==
                                                SurfacePreference.BackgroundPreferred
                                                    ? "background_preferred"
                                                    : "foreground";
                        return new PortalAutomationStateDto
                            (
                             RelayPhase: relayPhase,
                             RelayRunning: phase is not RelayRuntimePhase.Stopped,
                             ChannelRunning: status?.ChannelRunning ?? false,
                             DegradedReason: status?.DegradedReason,
                             UiToolsRegistered: registered,
                             HostUiToolsLoaded: _bridge.Runtime.HostUiToolsAtStart,
                             AccessibilityState: accessibilityState,
                             OverlayGranted: overlayGranted,
                             OverlayReadyByA11y: a11yBound,
                             ShizukuState: shizukuState,
                             ShizukuVersion: probe.Version,
                             ShizukuUid: probe.Uid,
                             LocalNetworkState: localNetworkState,
                             SurfacePreference: surfacePreference,
                             AllowedCapabilities: status?.Allowed ?? Array.Empty<string>()
                            );
                    },
                    ct
                   ).ConfigureAwait(false);
    }

    /// <summary>
    ///     获取远程 SSH 状态快照，包含已保存主机、当前连接与本地 SSH 身份信息。
    /// </summary>
    public async Task<PortalHostBridgeResult> GetRemoteStateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return PortalHostBridgeResult.Ok(await BuildRemoteStateDtoAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    ///     新增或更新远程主机配置，参数非法时返回 400 错误并脱敏异常消息。
    /// </summary>
    public async Task<PortalHostBridgeResult> UpsertRemoteHostAsync(PortalRemoteHostUpsertRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            CsRemoteHosts.Save(_bridge.HostContext, new RemoteHostRequest(request.Id, request.Label, request.Host, request.Port, request.User, request.DshPort));
        }
        catch (RemoteProfileException e)
        {
            return PortalHostBridgeResult.Error(400, PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD, LogRedactor.Redact(e.Message));
        }

        return PortalHostBridgeResult.Ok(await BuildRemoteStateDtoAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    ///     删除指定远程主机；若该主机处于当前连接则先断开连接，主机不存在时返回 404 错误。
    /// </summary>
    public async Task<PortalHostBridgeResult> DeleteRemoteHostAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CsRemoteHosts.List(_bridge.HostContext).Any(h => h.Id == id))
        {
            return PortalHostBridgeResult.Error(404, PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, "未找到指定远程主机。");
        }

        if (CsRemoteConnection.Status() is { HostId: { } currentHostId } &&
            string.Equals(currentHostId, id, StringComparison.Ordinal))
        {
            _bridge.Agent.DetachRemoteHost();
            CsRemoteConnection.Clear();
        }

        CsRemoteHosts.Remove(_bridge.HostContext, id);
        _bridge.Note("remote.hosts.remove (host bridge)");
        return PortalHostBridgeResult.Ok(await BuildRemoteStateDtoAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    ///     连接指定远程主机；首次遇到未知主机密钥时仅在主线程弹窗由用户确认后才信任并重连。
    /// </summary>
    public async Task<PortalHostBridgeResult> ConnectRemoteHostAsync(string id, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var profile = CsRemoteHosts.List(_bridge.HostContext).FirstOrDefault(h => h.Id == id);
        if (profile is null)
        {
            return PortalHostBridgeResult.Error(404, PortalHostBridgeCodes.HOST_BRIDGE_NOT_FOUND, "未找到指定远程主机。");
        }

        CsRemoteConnection.Clear();

        if (LocalNetworkPolicy.IsPrivateHost(profile.Host)
            && LocalNetworkAccess.Current(_bridge.HostContext) == LocalNetworkDecision.NeedsPermission)
        {
            var decisionTask = await RunOnMainThreadAsync(
                () => MainActivity.ForegroundActivity is { } activity
                    ? LocalNetworkAccess.EnsureAsync(activity, profile.Host)
                    : Task.FromResult(LocalNetworkDecision.NeedsPermission),
                cancellationToken).ConfigureAwait(false);
            await decisionTask.ConfigureAwait(false);
        }

        var attempt = await Task.Run(
            () => CsRemoteConnection.Connector().ConnectAsync(profile),
            cancellationToken).ConfigureAwait(false);
        CsRemoteConnection.Set(profile, attempt);
        CsRemoteHosts.Presented(profile, attempt);
        _bridge.Note($"remote connect (host bridge): state={attempt.State} code={attempt.Code}");

        if (attempt is { Code: RemoteCodes.HostKeyUnknown, Fingerprint: { } fp })
        {
            var confirmTask = await RunOnMainThreadAsync(
                () => ConfirmRemoteHostKeyOnMainThreadAsync(profile, fp, attempt.KeyType),
                cancellationToken).ConfigureAwait(false);
            var confirmed = await confirmTask.ConfigureAwait(false);
            if (confirmed)
            {
                // 只有用户在原生确认框点击信任后才固定该主机公钥，随后在后台重连。
                try
                {
                    var trusted = await Task.Run(
                        () => CsRemoteHosts.Trust(_bridge.HostContext, profile.Id, fp),
                        cancellationToken).ConfigureAwait(false);
                    if (trusted.FirstOrDefault(candidate => candidate.Id == profile.Id) is { } pinnedProfile)
                    {
                        _bridge.Note("remote.trust (host bridge): pinned the key the connection was shown");
                        CsRemoteConnection.Clear();
                        var reconnectAttempt = await Task.Run(
                            () => CsRemoteConnection.Connector().ConnectAsync(pinnedProfile),
                            cancellationToken).ConfigureAwait(false);
                        CsRemoteConnection.Set(pinnedProfile, reconnectAttempt);
                        CsRemoteHosts.Presented(pinnedProfile, reconnectAttempt);
                        _bridge.Note(
                            $"remote reconnect after trust (host bridge): state={reconnectAttempt.State} code={reconnectAttempt.Code}");
                    }
                }
                catch (RemoteProfileException e)
                {
                    return PortalHostBridgeResult.Error(
                        400,
                        PortalHostBridgeCodes.HOST_BRIDGE_INVALID_FIELD,
                        LogRedactor.Redact(e.Message));
                }
            }
            else
            {
                _bridge.Note("remote.trust (host bridge): user did not confirm the host key");
            }
        }

        return PortalHostBridgeResult.Ok(await BuildRemoteStateDtoAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    ///     断开当前远程 SSH 连接并清理连接状态。
    /// </summary>
    public async Task<PortalHostBridgeResult> DisconnectRemoteHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _bridge.Agent.DetachRemoteHost();
        CsRemoteConnection.Clear();
        return PortalHostBridgeResult.Ok(await BuildRemoteStateDtoAsync(cancellationToken).ConfigureAwait(false));
    }

    // 在主线程弹出原生主机公钥确认框：复用远程页面同一套标题、说明与确认按钮文案。
    // 只有用户点击确认按钮才返回 true，取消、关闭弹窗或没有前台界面一律返回 false，绝不自动信任。
    private static Task<bool> ConfirmRemoteHostKeyOnMainThreadAsync(
        RemoteHostProfile profile,
        string fingerprint,
        string? keyType)
    {
        if (MainActivity.ForegroundActivity is not { } activity)
        {
            return Task.FromResult(false);
        }

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            var builder = new MaterialAlertDialogBuilder(activity);
            builder.SetIcon(ResourceConstant.Drawable.ic_key);
            builder.SetTitle(ResourceConstant.String.remote_trust_title);
            builder.SetMessage(Rows.Fmt(
                activity,
                ResourceConstant.String.remote_trust_message,
                $"{profile.User}@{profile.Host}:{profile.Port}",
                keyType ?? "?",
                fingerprint));
            builder.SetPositiveButton(ResourceConstant.String.remote_trust_yes, (_, _) => completion.TrySetResult(true));
            builder.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => completion.TrySetResult(false));
            var dialog = builder.Create();
            if (dialog is null)
            {
                completion.TrySetResult(false);
                return completion.Task;
            }

            dialog.SetOnDismissListener(new RemoteTrustDialogDismissListener(() => completion.TrySetResult(false)));
            dialog.Show();
        }
        catch (Exception)
        {
            // 弹窗创建或显示失败时按未确认处理，绝不自动固定未知主机公钥。
            completion.TrySetResult(false);
        }

        return completion.Task;
    }

    // 原生主机公钥确认框关闭监听：未点击确认而关闭时一律按未确认处理。
    private sealed class RemoteTrustDialogDismissListener(Action onDismiss) : Java.Lang.Object, IDialogInterfaceOnDismissListener
    {
        public void OnDismiss(IDialogInterface? dialog)
        {
            onDismiss();
        }
    }

    private async Task<PortalRemoteStateDto> BuildRemoteStateDtoAsync(CancellationToken cancellationToken)
    {
        return await Task.Run(
            () =>
            {
                string? keyError = null;
                try
                {
                    AndroidSshKeySource.Ensure();
                }
                catch (Exception e)
                {
                    keyError = LogRedactor.Redact($"{e.GetType().Name}: {e.Message}");
                }

                var identity = SshIdentity.Probe(new AndroidSshKeySource());

                var hosts = CsRemoteHosts.List(_bridge.HostContext)
                   .Select(h =>
                    {
                        var fp = h.PinnedFingerprint;
                        var preview = string.IsNullOrWhiteSpace(fp)
                            ? null
                            : fp.Length > 12
                                ? fp[..12] + "…"
                                : "…";
                        return new PortalRemoteHostDto(
                            Id: h.Id,
                            Label: h.Label,
                            Host: h.Host,
                            Port: h.Port,
                            User: h.User,
                            DshPort: h.DshPort,
                            HasPinnedFingerprint: !string.IsNullOrWhiteSpace(fp),
                            PinnedFingerprintPreview: preview);
                    })
                   .ToList();

                var st = CsRemoteConnection.Status();
                PortalRemoteConnectionDto? connection = null;
                if (st is not null)
                {
                    var exposeUnknown = st.Code == RemoteCodes.HostKeyUnknown;
                    connection = new PortalRemoteConnectionDto(
                        State: st.State,
                        Code: st.Code,
                        Message: st.Message is null ? null : LogRedactor.Redact(st.Message),
                        HostId: st.HostId,
                        Label: st.Label,
                        LocalPort: st.LocalPort,
                        DshPort: st.DshPort,
                        HasLaunchToken: st.HasLaunchToken,
                        UnknownFingerprint: exposeUnknown ? st.Fingerprint : null,
                        UnknownKeyType: exposeUnknown ? st.KeyType : null);
                }

                return new PortalRemoteStateDto(
                    PublicKeyLine: identity.PublicKeyLine,
                    KeyFingerprint: identity.Fingerprint,
                    HardwareBacked: identity.HardwareBacked,
                    SelfTestVerified: identity.SelfTestVerified,
                    KeyError: keyError ?? (identity.Error is null ? null : LogRedactor.Redact(identity.Error)),
                    Hosts: hosts,
                    Connection: connection);
            },
            cancellationToken).ConfigureAwait(false);
    }
}
