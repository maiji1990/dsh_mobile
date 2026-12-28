#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using DshMobile.App.Bridge;
using DshMobile.App.Updates;
using DshMobile.Application.Runtime;
using DshMobile.Application.Updates;
using DshMobile.Runtime.Updates;
using Google.Android.Material.Dialog;

#endregion

namespace DshMobile.App.Ui;

/// <summary>
///     ADR-0029 / ADR-0049: 原生启动页与 WebUI 共用的在线更新摘要与确认弹窗。
///     所有操作均在用户确认后才触发下载；App 更新还必须先获得系统“安装未知应用”授权，绝不由应用自行绕过。
/// </summary>
public static class UpdateUi
{
    private static string ChannelLabel(Context context, string channel) => context.GetString(
        channel == ReleaseChannels.Preview
            ? ResourceConstant.String.update_channel_preview_label
            : ResourceConstant.String.update_channel_stable_label);

    internal static void ShowCheckFailure(Context context, string channel, string code)
    {
        var hint = context.GetString(code switch
        {
            UpdateErrorCodes.FetchFailed => ResourceConstant.String.launch_update_fetch_failed,
            UpdateErrorCodes.Expired or UpdateErrorCodes.NotYetValid => ResourceConstant.String.launch_update_time_invalid,
            UpdateErrorCodes.SignatureMissing or UpdateErrorCodes.KeyUnknown or UpdateErrorCodes.SignatureInvalid or
                UpdateErrorCodes.ChannelMismatch or UpdateErrorCodes.Rollback => ResourceConstant.String.launch_update_untrusted,
            _ => ResourceConstant.String.launch_update_failed
        });
        new MaterialAlertDialogBuilder(context)
            .SetTitle(ResourceConstant.String.update_check_failed)!
            .SetMessage($"{ChannelLabel(context, channel)}\n\n{hint}\n\n{code}")!
            .SetPositiveButton(Android.Resource.String.Ok, (_, _) => { })
            .Show();
    }

    /// <summary>只展示本次检查的版本和候选。应用与运行层分别走原有的二次确认和安装前复核。</summary>
    internal static void ShowCheckResult(Context context, BridgeHost bridge, UpdateSnapshot snapshot)
    {
        if (snapshot.Plan is not { } plan || snapshot.Check?.Release is not { } release) return;
        var installed = snapshot.Installed;
        string Version(string? current, ReleaseArtifact? target)
        {
            var from = current ?? context.GetString(ResourceConstant.String.runtime_none);
            return target is null ? from : $"{from} → {target.Version} ({ArtifactMiB(target)} MiB)";
        }

        var lines = new List<string>
        {
            ChannelLabel(context, release.Manifest.Channel),
            "",
            Rows.Fmt(context, ResourceConstant.String.launch_update_app_version, Version(installed.App, plan.App)),
            $"Runtime {Version(installed.Runtime, plan.Runtime)}",
            $"DSH {Version(installed.Dsh, plan.Dsh)}"
        };
        // 详细的依赖和版本约束已由 UpdateChecker.Describe 写入启动页日志。
        if (plan.Notes.Count > 0)
            lines.Add("\n" + context.GetString(plan.HasAppUpdate && !plan.HasLayerWork
                ? ResourceConstant.String.launch_update_app_first
                : ResourceConstant.String.launch_update_requirements));
        var blocked = plan.HasLayerWork && bridge.Runtime.LayerMaintenanceBlocked;
        if (blocked) lines.Add("\n" + RuntimeCoordinator.SwitchToPRootHint);

        var dialog = new MaterialAlertDialogBuilder(context);
        dialog.SetTitle(plan.HasWork
            ? ResourceConstant.String.launch_update_available
            : ResourceConstant.String.launch_update_none);
        dialog.SetMessage(string.Join('\n', lines));
        if (plan.HasAppUpdate)
            dialog.SetPositiveButton(ResourceConstant.String.update_app_install_action,
                (_, _) => ShowConfirmAppUpdateDialog(context, bridge, snapshot));
        if (plan.HasLayerWork && !blocked)
            dialog.SetNeutralButton(ResourceConstant.String.launch_update_layers,
                (_, _) => ShowConfirmInstallDialog(context, bridge, snapshot));
        if (plan.HasAppUpdate || (plan.HasLayerWork && !blocked))
            dialog.SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { });
        else
            dialog.SetPositiveButton(Android.Resource.String.Ok, (_, _) => { });
        dialog.Show();
    }

    /// <summary>首页横幅与更新卡共用的完整计划摘要，覆盖 Runtime、DSH 与 App。</summary>
    public static string DescribePlan(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parts = new List<string>(3);
        if (plan.Runtime is { } runtime) parts.Add($"Runtime {runtime.Version}");
        if (plan.Dsh is { } dsh) parts.Add($"DSH {dsh.Version}");
        if (plan.App is { } app) parts.Add(DescribeAppUpdate(app));
        return string.Join(" + ", parts);
    }

    /// <summary>仅包含 Runtime / DSH 层的摘要；层安装卡与确认框使用它，避免把 App 更新误当成层事务。</summary>
    public static string DescribeLayerPlan(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parts = new List<string>(2);
        if (plan.Runtime is { } runtime) parts.Add($"Runtime {runtime.Version}");
        if (plan.Dsh is { } dsh) parts.Add($"DSH {dsh.Version}");
        return string.Join(" + ", parts);
    }

    /// <summary>纯 App 更新摘要。</summary>
    public static string DescribeAppUpdate(ReleaseArtifact appArtifact)
    {
        ArgumentNullException.ThrowIfNull(appArtifact);
        return $"应用 {appArtifact.Version}";
    }

    /// <summary>整份计划的体积（MiB，至少 1），包含 App APK。</summary>
    public static long TotalMiB(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var totalBytes = (plan.Runtime?.Size ?? 0L) + (plan.Dsh?.Size ?? 0L) + (plan.App?.Size ?? 0L);
        return ToMiB(totalBytes);
    }

    /// <summary>仅层制品的体积（MiB，至少 1）。</summary>
    public static long LayerMiB(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return ToMiB((plan.Runtime?.Size ?? 0L) + (plan.Dsh?.Size ?? 0L));
    }

    /// <summary>整份计划的摘要提示，包含 App APK。</summary>
    public static string DigestHint(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parts = new List<string>(3);
        if (plan.Runtime is { } runtime)
            parts.Add($"Runtime {runtime.Version} ({DigestPrefix(runtime.Sha256)})");
        if (plan.Dsh is { } dsh) parts.Add($"DSH {dsh.Version} ({DigestPrefix(dsh.Sha256)})");
        if (plan.App is { } app) parts.Add($"{DescribeAppUpdate(app)} ({DigestPrefix(app.Sha256)})");
        return string.Join(" · ", parts);
    }

    /// <summary>仅层制品的摘要提示。</summary>
    public static string LayerDigestHint(UpdatePlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var parts = new List<string>(2);
        if (plan.Runtime is { } runtime)
            parts.Add($"Runtime {runtime.Version} ({DigestPrefix(runtime.Sha256)})");
        if (plan.Dsh is { } dsh) parts.Add($"DSH {dsh.Version} ({DigestPrefix(dsh.Sha256)})");
        return string.Join(" · ", parts);
    }

    public static void ShowConfirmInstallDialog(Context context, BridgeHost bridge, UpdateSnapshot displayed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(displayed);
        if (displayed.Plan is not { HasLayerWork: true } plan) return;
        var summary = DescribeLayerPlan(plan);
        var mib = LayerMiB(plan);
        var running = bridge.Runtime.HostOwnsProcesses;
        new MaterialAlertDialogBuilder(context)
           .SetIcon(ResourceConstant.Drawable.ic_download)!
           .SetTitle(Rows.Fmt(context, ResourceConstant.String.update_confirm_title, summary))!
           .SetMessage
                (
                 Rows.Fmt
                     (
                      context,
                      running
                          ? ResourceConstant.String.update_confirm_running
                          : ResourceConstant.String.update_confirm_stopped, summary, mib
                     )
                )!
           .SetPositiveButton
                (ResourceConstant.String.update_confirm_action, (_, _) => _ = bridge.RunUpdateInstallAsync(displayed, true))
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    /// <summary>
    ///     ADR-0049：App 自更新确认框。未授予“安装未知应用”权限时只引导用户前往系统设置，绝不伪装成可安装；
    ///     已授权时展示目标版本、体积与 SHA-256 前缀，确认后才下载并移交系统安装器。
    /// </summary>
    public static void ShowConfirmAppUpdateDialog(Context context, BridgeHost bridge, UpdateSnapshot displayed)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(bridge);
        ArgumentNullException.ThrowIfNull(displayed);
        if (displayed.Plan?.App is not { } appArtifact) return;

        if (!bridge.AppInstaller.CanRequestPackageInstalls())
        {
            new MaterialAlertDialogBuilder(context)
               .SetIcon(ResourceConstant.Drawable.ic_error)!
               .SetTitle(ResourceConstant.String.update_app_permission_title)!
               .SetMessage(ResourceConstant.String.update_app_permission_msg)!
               .SetPositiveButton
                    (
                     ResourceConstant.String.update_app_permission_action, (_, _) =>
                         OpenUnknownSourcesSettings(context)
                    )
               .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
               .Show();
            return;
        }

        var mib = ToMiB(appArtifact.Size);
        var digest = DigestPrefix(appArtifact.Sha256);
        new MaterialAlertDialogBuilder(context)
           .SetIcon(ResourceConstant.Drawable.ic_download)!
           .SetTitle(Rows.Fmt(context, ResourceConstant.String.update_app_confirm_title, appArtifact.Version))!
           .SetMessage
                (
                 Rows.Fmt
                     (
                      context, ResourceConstant.String.update_app_confirm_msg, appArtifact.Version, mib, digest
                     )
                )!
           .SetPositiveButton
                (
                 ResourceConstant.String.update_app_download_action,
                 (_, _) => _ = bridge.RunAppUpdateInstallAsync(displayed)
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private static void OpenUnknownSourcesSettings(Context context)
    {
        try
        {
            context.StartActivity(AndroidAppPackageInstaller.CreateUnknownSourcesSettingsIntent(context));
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.Exception)
        {
            // 系统没有可处理该设置页的 Activity 时如实提示，不假装授权成功。
            Android.Widget.Toast
                         .MakeText
                             (
                              context, ResourceConstant.String.update_app_permission_unavailable,
                              Android.Widget.ToastLength.Long
                             )
                         ?.Show();
        }
    }

    /// <summary>单个制品的体积（MiB，至少 1）。</summary>
    public static long ArtifactMiB(ReleaseArtifact artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        return ToMiB(artifact.Size);
    }

    private static long ToMiB(long bytes)
    {
        return Math.Max(1L, bytes / (1024L * 1024L));
    }

    public static string DigestPrefix(string? sha256)
    {
        return string.IsNullOrWhiteSpace(sha256)
                   ? "?"
                   : sha256.Length <= 12
                       ? sha256 + "…"
                       : sha256[..12] + "…";
    }
}
