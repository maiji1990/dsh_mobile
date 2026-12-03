#region

using System.Collections.Concurrent;
using System.Text;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Runtime;
using DshMobile.Application.Updates;
using DshMobile.Runtime;
using DshMobile.Runtime.Updates;

#endregion

namespace DshMobile.App.Updates;

/// <summary>
///     ADR-0049：App 自更新的系统安装会话状态接收器。仅接收本应用通过显式 <see cref="PendingIntent" /> 注册的回调，
///     因此不导出；Manifest 与 <see cref="RegisterAttribute" /> 使用同一个 Java 名称，保证 <c>TrimMode=full</c> 下仍被保留。
///     安装结果按 <c>sessionId</c> 交给等待中的 <see cref="AndroidAppPackageInstaller" />，绝不把失败映射为成功。
/// </summary>
[BroadcastReceiver(Name = "dshmobile.app.AppUpdateInstallReceiver", Exported = false)]
[Register("dshmobile/app/AppUpdateInstallReceiver")]
public sealed class AppUpdateInstallReceiver : BroadcastReceiver
{
    /// <summary>系统确认页已调起：用户确认后系统会结束本进程，因此如实报告“已移交”而不是“已安装完成”。</summary>
    private const string HandoffMessage = "已调起系统安装确认页";

    private const string CompletedMessage = "系统安装已完成";

    /// <summary>按安装会话编号索引的等待者；注册、完成与超时清理都必须经过同一张线程安全表。</summary>
    private static readonly ConcurrentDictionary<int, TaskCompletionSource<AppInstallResult>> Callbacks = new();

    /// <summary>注册一个等待系统安装会话结果的完成源；同一会话重复注册会覆盖旧值（会话编号全局唯一）。</summary>
    public static void RegisterSession(int sessionId, TaskCompletionSource<AppInstallResult> completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        Callbacks[sessionId] = completion;
    }

    /// <summary>移除指定会话的等待者；安装器超时或异常清理时调用，避免回调表永久增长。</summary>
    public static void UnregisterSession(int sessionId)
    {
        Callbacks.TryRemove(sessionId, out _);
    }

    /// <summary>
    ///     尝试完成指定会话的等待者并移除回调表项。返回 false 表示该会话已被完成或已清理，
    ///     调用方应据此避免把超时结果覆盖到真实结果上。
    /// </summary>
    public static bool TryComplete(int sessionId, AppInstallResult result)
    {
        if (!Callbacks.TryGetValue(sessionId, out var completion)) return false;
        var completed = completion.TrySetResult(result);
        Callbacks.TryRemove(sessionId, out _);
        return completed;
    }

    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context is null || intent is null) return;

        var sessionId = intent.GetIntExtra(PackageInstaller.ExtraSessionId, -1);
        if (sessionId < 0) return;

        var statusCode = intent.GetIntExtra(PackageInstaller.ExtraStatus, (int)PackageInstallStatus.Failure);
        var status = (PackageInstallStatus)statusCode;
        var statusMessage = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage);

        switch (status)
        {
            case PackageInstallStatus.PendingUserAction:
                HandoffToSystemInstaller(context, intent, sessionId);
                break;
            case PackageInstallStatus.Success:
                TryComplete(sessionId, new AppInstallResult(true, RuntimeErrorCodes.Ok, CompletedMessage));
                break;
            case PackageInstallStatus.FailureAborted:
                TryComplete
                    (
                     sessionId,
                     new AppInstallResult(false, UpdateTransactionCodes.AppInstallCancelled, "系统安装已被取消")
                    );
                break;
            case PackageInstallStatus.FailureConflict:
                TryComplete
                    (
                     sessionId,
                     new AppInstallResult
                         (false, UpdateTransactionCodes.AppSignatureMismatch, DescribeFailure(statusMessage))
                    );
                break;
            case PackageInstallStatus.FailureIncompatible:
                TryComplete
                    (
                     sessionId,
                     new AppInstallResult(false, UpdateTransactionCodes.AppInstallFailed, DescribeFailure(statusMessage))
                    );
                break;
            case PackageInstallStatus.FailureStorage:
                TryComplete
                    (
                     sessionId,
                     new AppInstallResult
                         (false, DownloadErrorCodes.InsufficientSpace, "设备存储空间不足，无法完成安装")
                    );
                break;
            default:
                TryComplete
                    (
                     sessionId,
                     new AppInstallResult(false, UpdateTransactionCodes.AppInstallFailed, DescribeFailure(statusMessage))
                    );
                break;
        }
    }

    /// <summary>
    ///     从系统状态广播中取出安装确认 <see cref="Intent" /> 并以新任务方式调起。API 33+ 必须使用带
    ///     <see cref="Java.Lang.Class" /> 的重载；失败时如实返回 <see cref="UpdateTransactionCodes.AppInstallFailed" />。
    /// </summary>
    private static void HandoffToSystemInstaller(Context context, Intent intent, int sessionId)
    {
        Intent? confirmIntent = null;
        try
        {
            confirmIntent = intent.GetParcelableExtra
                                (Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent;
        }
        catch (Exception e) when (e is Java.Lang.Exception or InvalidCastException)
        {
            // 系统扩展解析失败时保持失败语义，绝不假装已移交。
        }

        if (confirmIntent is null)
        {
            TryComplete
                (
                 sessionId,
                 new AppInstallResult
                     (false, UpdateTransactionCodes.AppInstallFailed, "系统安装器未提供确认页，无法继续安装")
                );
            return;
        }

        confirmIntent.AddFlags(ActivityFlags.NewTask);
        try
        {
            context.StartActivity(confirmIntent);
        }
        catch (Exception e) when (e is ActivityNotFoundException or Java.Lang.Exception)
        {
            TryComplete
                (
                 sessionId,
                 new AppInstallResult(false, UpdateTransactionCodes.AppInstallFailed, DescribeFailure(e.Message))
                );
            return;
        }

        // 用户确认覆盖安装后系统会重启本应用进程；此处只表示确认页已成功调起。
        TryComplete(sessionId, new AppInstallResult(true, RuntimeErrorCodes.Ok, HandoffMessage));
    }

    /// <summary>
    ///     脱敏系统状态消息：去掉控制字符、折叠空白、截掉异常堆栈并遮蔽文件路径，最后限长，
    ///     避免把设备内部路径或堆栈原样展示或写入日志。
    /// </summary>
    private static string DescribeFailure(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "系统安装器未提供具体原因";

        var builder = new StringBuilder(message.Length);
        var lastWasSpace = false;
        foreach (var ch in message)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace) builder.Append(' ');
                lastWasSpace = true;
                continue;
            }

            builder.Append(ch);
            lastWasSpace = false;
        }

        var text = builder.ToString().Trim();
        if (text.Length == 0) return "系统安装器未提供具体原因";

        // 系统状态里若附带 " at android.os..." 之类内容，从栈帧开始的部分没有展示价值。
        var stack = text.IndexOf(" at ", StringComparison.Ordinal);
        if (stack > 0) text = text[..stack] + " …";
        text = RedactPaths(text);
        return text.Length <= 160 ? text : text[..160] + "…";
    }

    /// <summary>把类似绝对路径的 token 替换为省略号，保留其余可读原因。</summary>
    private static string RedactPaths(string text)
    {
        var redacted = new StringBuilder(text.Length);
        foreach (var token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (redacted.Length > 0) redacted.Append(' ');
            redacted.Append(LooksLikePath(token) ? "…" : token);
        }

        return redacted.ToString();
    }

    /// <summary>POSIX / Windows 绝对路径，或包含常见应用数据目录的 token，都视为敏感路径。</summary>
    private static bool LooksLikePath(string token)
    {
        if (token.Length > 1 && token[0] == '/') return true;
        if (token.Length > 2 && char.IsAsciiLetter(token[0]) && token[1] == ':' &&
            (token[2] == '\\' || token[2] == '/')) return true;
        return token.Contains("/data/", StringComparison.Ordinal)
               || token.Contains("/storage/", StringComparison.Ordinal)
               || token.Contains("/sdcard/", StringComparison.Ordinal)
               || token.Contains("\\Users\\", StringComparison.Ordinal);
    }
}
