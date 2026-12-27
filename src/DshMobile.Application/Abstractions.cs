#region

using DshMobile.Runtime;
using DshMobile.Runtime.Hosting;

#endregion

namespace DshMobile.Application;

/// <summary>The platform refused the foreground service. No guest should be launched.</summary>
public sealed class ForegroundServiceUnavailableException(Exception cause)
    : InvalidOperationException("Android did not allow the runtime foreground service.", cause);

/// <summary>The Android foreground service that keeps guest processes alive (implemented by DshMobile.Android).</summary>
public interface IForegroundServiceController
{
    void Acquire();

    void Release();
}

/// <summary>Human-readable operation log (the app's diagnostics pane / logcat). Must never receive secrets.</summary>
public interface IDiagnosticsLog
{
    void Note(string line);
}

/// <summary>
///     Runtime options. Since PR-10 (ADR-0018) every slice runs in C# only; the per-slice <c>SliceMode</c> /
///     <c>MigrationOptions</c> of the migration were removed together with the legacy bridge.
/// </summary>
public sealed class RuntimeOptions
{
    /// <summary>Host-path probe for the extractor; null = the real filesystem (the right choice on a device).</summary>
    public Func<string, bool>? HostPathExists { get; set; }

    /// <summary>可选的 C# 宿主启动配置（如协议握手与性能跟踪挂载）。</summary>
    public DshHostOptions? HostOptions { get; set; }

    /// <summary>可选的 guest shell 执行注入点（仅供测试替换 PRoot 进程调用；生产为 null）。</summary>
    public Func<string, GuestExecutionOptions, CancellationToken, Task<GuestProcessResult>>? GuestShellRunner
    {
        get;
        set;
    }
}
