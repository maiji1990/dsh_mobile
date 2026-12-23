#region

using Android.App;
using Android.Content;
using Android.OS;
using Android.Util;
using DshMobile.App.Automation;
using DshMobile.App.Credentials;
using DshMobile.App.Files;
using DshMobile.App.Network;
using DshMobile.App.Remote;
using DshMobile.App.RuntimeUi;
using DshMobile.App.Terminal;
using DshMobile.App.Ui;
using DshMobile.Core.Files;
using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;

#endregion

namespace DshMobile.App.Bridge;

/// <summary>
///     Android 宿主桥接处理器：把私有回环路由分发的白名单请求转换为对宿主状态、偏好、原生页面与工作区动作的操作。
///     所有涉及界面跳转的调用都在主线程执行，并只返回脱敏结果，不暴露绝对路径或敏感凭据。
/// </summary>
internal sealed class AndroidPortalHostBridge(BridgeHost bridge) : IPortalHostBridgeHandler
{
    private const int MaxWorkspaceFileCount = 5000;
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
}
