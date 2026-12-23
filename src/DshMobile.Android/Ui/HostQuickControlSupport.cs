#region

using _Microsoft.Android.Resource.Designer;
using Android.App;
using Android.Content;
using DshMobile.App.Bridge;
using DshMobile.App.RuntimeUi;
using DshMobile.Application.Ui;
using DshMobile.Runtime.Hosting;

#endregion

namespace DshMobile.App.Ui;

/// <summary>
///     UI-S6：宿主快速控制文案与会话首页共用；仅保留启动覆盖层真实调用的状态描述与导入结果回传。
/// </summary>
public static class HostQuickControlSupport
{
    /// <summary>生成标题与详情（失败 &gt; 未安装/停止 &gt; 启动中 &gt; 就绪的既有优先级）。</summary>
    public static (string Title, string Detail) Describe(Context ctx, BridgeHost bridge, HomeStatus status)
    {
        var version = status.DshVersion;
        var (title, detail) = status.Phase switch
               {
                   HomePhase.NotInstalled => (
                                                 ctx.GetString(ResourceConstant.String.home_title_not_installed),
                                                 ctx.GetString(ResourceConstant.String.home_detail_not_installed)),
                   HomePhase.Stopped => (
                                            ctx.GetString(ResourceConstant.String.home_title_stopped),
                                            version is null
                                                ? ctx.GetString(ResourceConstant.String.home_detail_stopped)
                                                : ctx.GetString(ResourceConstant.String.chats_host_stopped)),
                   HomePhase.Starting or HomePhase.WaitingForDsh => (
                                                                        ctx.GetString
                                                                            (
                                                                             ResourceConstant.String.home_title_starting
                                                                            ),
                                                                        StartingPhaseDetail(ctx, bridge)),
                   HomePhase.Stopping => (
                                             ctx.GetString(ResourceConstant.String.home_title_stopping),
                                             ctx.GetString(ResourceConstant.String.home_detail_stopping)),
                   HomePhase.Busy => (
                                         Rows.Fmt
                                             (
                                              ctx, ResourceConstant.String.home_title_busy,
                                              OperationNames.Label(ctx, status.Operation ?? "")
                                             ),
                                         bridge.Progress is { } p
                                             ? p.Total > 0
                                                   ? Rows.Fmt
                                                       (
                                                        ctx, ResourceConstant.String.home_detail_progress, p.Step,
                                                        (int)Math.Clamp(p.Done * 100 / p.Total, 0, 100)
                                                       )
                                                   : p.Step
                                             : ctx.GetString(ResourceConstant.String.home_detail_busy)),
                   HomePhase.Ready => (
                                          ctx.GetString(ResourceConstant.String.home_title_ready),
                                          Rows.Fmt(ctx, ResourceConstant.String.home_detail_ready, version ?? "?")),
                   _ => (
                            ctx.GetString(ResourceConstant.String.home_title_failed),
                            OperationNames.Error(status.ErrorCode ?? "?", status.ErrorMessage))
               };
        // 浏览器主模式或已保存浏览器选择时：只读观察不可用，明确告知已暂停空闲自动停机。
        if (bridge.BrowserSelected || bridge.Runtime.Host?.WebPrimary == true)
            detail = detail + "\n" + ctx.GetString(ResourceConstant.String.web_primary_observer_paused);
        return (title, detail);
    }

    /// <summary>处理运行环境包 / DSH 层导入结果；返回 true 表示该结果归本流程所有。</summary>
    public static bool HandleActivityResult(BridgeHost bridge, int requestCode, Result resultCode, Intent? data)
    {
        if (resultCode != Result.Ok || data?.Data is not { } uri) return false;
        if (requestCode == RuntimeImportFlow.RequestCode)
        {
            _ = RuntimeImportFlow.ImportAsync(uri);
            return true;
        }

        if (requestCode == RuntimeImportFlow.DshRequestCode)
        {
            _ = RuntimeImportFlow.ImportDshAsync(uri);
            return true;
        }

        return false;
    }

    private static string StartingPhaseDetail(Context ctx, BridgeHost bridge)
    {
        return bridge.HostPhase switch
               {
                   DshHostPhase.SandboxStarting => ctx.GetString(ResourceConstant.String.home_detail_phase_sandbox),
                   DshHostPhase.SandboxReady => ctx.GetString(ResourceConstant.String.home_detail_phase_sandbox_ready),
                   DshHostPhase.DshStarting => ctx.GetString(ResourceConstant.String.home_detail_phase_dsh_spawned),
                   DshHostPhase.DshFirstOutput => ctx.GetString(ResourceConstant.String.home_detail_phase_first_output),
                   DshHostPhase.DshTokenAvailable => ctx.GetString(ResourceConstant.String.home_detail_phase_token),
                   DshHostPhase.ProtocolConnecting => ctx.GetString(ResourceConstant.String.home_detail_phase_protocol),
                   DshHostPhase.Initializing => ctx.GetString(ResourceConstant.String.home_detail_phase_initializing),
                   _ => ctx.GetString(ResourceConstant.String.home_detail_starting)
               };
    }
}
