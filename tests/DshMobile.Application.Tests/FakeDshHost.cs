#region

using DshMobile.Core.Diagnostics;
using DshMobile.Runtime;
using DshMobile.Runtime.Hosting;

#endregion

namespace DshMobile.Application.Tests;

/// <summary>
///     An <see cref="IDshHost" /> that records its calls into a shared list and follows the real host's ownership rule:
///     alive between start and stop, after the health loop gave up (sandbox kept), or after a stop that left orphans.
/// </summary>
internal sealed class FakeDshHost(List<string> calls) : IDshHost
{
    private bool _kept;
    private bool _orphans;

    public Func<bool>? UseTrimmedWeb { get; set; }

    public string? LaunchToken { get; set; }

    public Func<DshHostResult>? OnStart { get; set; }

    public Func<DshHostResult>? OnStop { get; set; }

    public Func<DshHealthProbeResult>? OnProbe { get; set; }

    public DshHostState State { get; private set; }

    public bool? UiToolsAtStart { get; private set; }

    public bool? TrimmedWebAtStart { get; private set; }

    public bool IsTrimmedWebActive => TrimmedWebAtStart ?? UseTrimmedWeb?.Invoke() ?? true;

    public int Port { get; set; } = RuntimeConstants.DshPort;

    public bool OwnsProcesses => State is DshHostState.Starting or DshHostState.Ready or DshHostState.Stopping ||
                                 _kept || _orphans;

    public event EventHandler? StateChanged;

    public Uri? TryBuildBrowserLaunchUri()
    {
        if (State != DshHostState.Ready || IsTrimmedWebActive || Port is <= 0 or > 65535 || string.IsNullOrWhiteSpace
                (LaunchToken))
            return null;
        return new Uri($"http://127.0.0.1:{Port}/?token={Uri.EscapeDataString(LaunchToken)}");
    }

    public Task<DshHostResult> StartAsync(CancellationToken ct, StartupTrace? trace = null)
    {
        calls.Add("host.start");
        var r = OnStart?.Invoke() ?? new DshHostResult(true, "OK", null);
        UiToolsAtStart = r.Ok ? true : null;
        TrimmedWebAtStart = r.Ok ? UseTrimmedWeb?.Invoke() ?? true : null;
        Set(r.Ok ? DshHostState.Ready : DshHostState.Failed);
        return Task.FromResult(r);
    }

    public Task<DshHostResult> StopAsync(CancellationToken ct)
    {
        calls.Add("host.stop");
        var r = OnStop?.Invoke() ?? new DshHostResult(true, "OK", null);
        _kept = false;
        _orphans = !r.Ok;
        UiToolsAtStart = null;
        TrimmedWebAtStart = null;
        Set(DshHostState.Stopped);
        return Task.FromResult(r);
    }

    public Task<DshHealthProbeResult> ProbeHealthAsync(CancellationToken ct)
    {
        calls.Add("host.probe");
        var r = OnProbe?.Invoke() ?? new DshHealthProbeResult(true, "OK", "ready");
        if (!_orphans)
        {
            UiToolsAtStart = null;
            Set(DshHostState.Stopped);
        }

        return Task.FromResult(r);
    }

    public ValueTask DisposeAsync()
    {
        return ValueTask.CompletedTask;
    }

    /// <summary>模拟健康探针收口时仍有残余进程未退出。</summary>
    public void KeepOrphansAfterProbe()
    {
        _orphans = true;
    }

    /// <summary>What the health loop does when it gives up: DSH stopped, sandbox kept.</summary>
    public void GiveUp()
    {
        _kept = true;
        Set(DshHostState.Failed);
    }

    private void Set(DshHostState s)
    {
        State = s;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}

internal static class TestRuntime
{
    /// <summary>The smallest tree the C# install check accepts (PRoot, base, a profile whose layer sentinel matches).</summary>
    public static void Install(string files, string version = "1", string sha = "aa", string? body = null)
    {
        var rc = body ?? Path.Combine(files, "runtime", "runtime-current");
        Directory.CreateDirectory(Path.Combine(rc, "base", ".dshmobile"));
        File.WriteAllText(Path.Combine(rc, "base", ".dshmobile", "layer-base.sha256"), sha);
        Directory.CreateDirectory(Path.Combine(rc, "android-side", "bin"));
        File.WriteAllText(Path.Combine(rc, "android-side", "bin", "proot"), "elf");
        File.WriteAllText
            (
             Path.Combine(rc, "runtime-profile.json"),
             $$"""{"bundle":{"version":"{{version}}"},"layers":[{"name":"base","sha256":"{{sha}}"}],"assembly":["base"]}"""
            );
    }

    public static string RepoPath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "global.json"))) dir = dir.Parent;
        return Path.Combine([dir!.FullName, .. parts]);
    }
}
