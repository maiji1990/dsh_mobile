#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using DshMobile.Application.Runtime;
using DshMobile.Application.Ui;

#endregion

namespace DshMobile.App.Ui;

/// <summary>User-facing names of <c>BridgeHost</c> operations (the log keeps the wire names).</summary>
public static class OperationNames
{
    public static string Label(Context context, string operation)
    {
        return context.GetString
            (
             operation switch
             {
                 HomeStatus.StartOperation         => ResourceConstant.String.op_start,
                 HomeStatus.StopOperation          => ResourceConstant.String.op_stop,
                 "restart"                         => ResourceConstant.String.plugins_op_restart,
                 HomeStatus.ImportOperation        => ResourceConstant.String.op_import,
                 HomeStatus.ImportDshOperation     => ResourceConstant.String.op_import_dsh,
                 "runtime.rollback"                => ResourceConstant.String.op_rollback,
                 "diagnostics"                     => ResourceConstant.String.op_diagnostics,
                 "info"                            => ResourceConstant.String.op_info,
                 "dsh.probe"                       => ResourceConstant.String.op_probe,
                 PtyProbe.Slice                    => ResourceConstant.String.op_pty,
                 HomeStatus.UpdateCheckOperation   => ResourceConstant.String.op_update_check,
                 HomeStatus.UpdateInstallOperation => ResourceConstant.String.op_update_install,
                 _                                 => ResourceConstant.String.op_generic
             }
            )!;
    }

    /// <summary>"code: message", or just the code.</summary>
    public static string Error(string? code, string? message)
    {
        return string.IsNullOrWhiteSpace(message) ? code ?? "?" : $"{code}: {message}";
    }
}
