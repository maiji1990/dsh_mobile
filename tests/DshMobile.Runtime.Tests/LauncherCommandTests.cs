#region

using DshMobile.Runtime.Guest;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Supervision;
using System.Diagnostics;

#endregion

namespace DshMobile.Runtime.Tests;

/// <summary>
///     The C# sandbox / DSH launch commands against the REAL argv the legacy runtime used on a device
///     (tests/TestVectors/device-proot-cmdlines.json, read from /proc/&lt;pid&gt;/cmdline), plus the legacy source shape.
/// </summary>
public sealed class LauncherCommandTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dshm-launch-").FullName;

    [Fact]
    public void WebPrimaryPinsPermissionEvenWhenLayerEnvironmentIsUnavailable()
    {
        var builder = new ProotCommandBuilder(DeviceLikeLayout().Layout);
        var legacy = builder.Environment("dsh");
        Assert.Equal("workspace-write", builder.DshEnvironment(null, true)["DSH_PERMISSION_MODE"]);
        Assert.Equal(legacy, builder.DshEnvironment(null, false));
        Assert.Equal(legacy, builder.Environment("dsh"));
    }

    public void Dispose()
    {
        Directory.Delete(_dir, true);
    }

    /// <summary>A files/ tree shaped like the device's at capture time (node + dsh layers, shim, browser-tools).</summary>
    private (RuntimeLayout Layout, string Files, string Native) DeviceLikeLayout()
    {
        var files = Path.Combine(_dir, "files");
        var native = Path.Combine(_dir, "lib", "arm64");
        Directory.CreateDirectory(native);
        File.WriteAllText(Path.Combine(native, "libproot.so"), "");
        var layout = new RuntimeLayout(files, Path.Combine(_dir, "cache"), native);
        Directory.CreateDirectory(layout.LayerDir("node"));
        Directory.CreateDirectory(layout.LayerDir("dsh"));
        Directory.CreateDirectory(layout.ShimDir);
        File.WriteAllText(layout.ShimFile, "// shim");
        Directory.CreateDirectory(layout.BrowserEntryDir);
        return (layout, files, native);
    }

    private static List<string> Golden(string name, string files, string native)
    {
        return Repo.Vectors("device-proot-cmdlines.json").GetProperty(name).EnumerateArray()
                   .Select
                        (a => a.GetString()!.Replace("@FILES@", files, StringComparison.Ordinal).Replace
                             ("@NATIVE@", native, StringComparison.Ordinal)
                        )
                   .Select
                        (a => OperatingSystem.IsWindows()
                                  ? a.Replace(files.Replace('\\', '/'), files, StringComparison.Ordinal)
                                  : a
                        )
                   .ToList();
    }

    /// <summary>
    ///     真机向量是 legacy 抓包基线；生产按 E6-1 结论固定多一个 --preserve-symlinks。
    ///     W02 两种模式都追加 --no-open，向量文件本身保持真机原样。
    /// </summary>
    private static List<string> ExpectedDshWebArgv(string files, string native)
    {
        var argv = Golden("dshWeb", files, native);
        var exposeIndex = argv.IndexOf("--expose-internals");
        Assert.True(exposeIndex >= 0, "dshWeb 向量必须包含 --expose-internals");
        argv.Insert(exposeIndex + 1, "--preserve-symlinks");
        argv.Add("--no-open"); // ADR-0050: the historical on-device vector stays unchanged.
        return argv;
    }

    /// <summary>On Windows, Path.Combine joins with '\'; normalize both sides to '/' for comparison only.</summary>
    private static List<string> Norm(IEnumerable<string> argv)
    {
        return argv.Select(a => a.Replace('\\', '/')).ToList();
    }

    private RuntimeLayout HostLayout()
    {
        var (layout, _, _) = DeviceLikeLayout();
        foreach (var path in new[] { Path.Combine(layout.LayerDir("node"), "bin", "node"),
                                     Path.Combine(layout.LayerDir("base"), "usr", "bin", "bash") })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "");
        }

        return layout;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WebStartup_NativeFailureAndStopAreIndependent(bool primary, bool stopDuringHandshake)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<DshHostResult> Refuse(IDshTokenSource source, CancellationToken token)
        {
            entered.TrySetResult();
            if (stopDuringHandshake) await Task.Delay(Timeout.Infinite, token);
            return new DshHostResult(false, "PROTOCOL_FAILED", null);
        }
        var options = new DshHostOptions(ProtocolHandshakeAsync: (s, _, _, t) => Refuse(s, t))
            { UseWebPrimary = () => primary, ReadOnlyObserver = Refuse };
        await using var host = new DshHost(HostLayout(), _ => { }, null, null, TimeSpan.Zero, options)
        {
            CheckHealth = _ => Task.FromResult(new DshHealthSnapshot(true, true, 401, null)),
            StartProcess = psi =>
            {
                var dsh = psi.ArgumentList.Contains("--profile");
                psi.FileName = "node";
                psi.ArgumentList.Clear();
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add(dsh
                    ? "console.log('dsh web: http://127.0.0.1:3080/?token=fixture');setTimeout(()=>{},20000)"
                    : "console.log('dshapp-sandbox-keepalive');setTimeout(()=>{},20000)");
                return Process.Start(psi);
            }
        };
        var started = host.StartAsync(ct);
        await entered.Task.WaitAsync(ct);
        if (stopDuringHandshake)
        {
            await host.StopAsync(ct);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => started);
        }
        else
        {
            var outcome = await started;
            Assert.Equal(primary, outcome.Ok);
            if (!primary) Assert.Equal("PROTOCOL_FAILED", outcome.Code);
            Assert.Equal(primary, host.OwnsProcesses);
            Assert.Equal(primary, host.TryBuildBrowserLaunchUri() is not null);
            Assert.False(host.Web.Interactive);
            await host.StopAsync(ct);
        }
        Assert.False(host.OwnsProcesses);
        Assert.Null(host.TryBuildBrowserLaunchUri());
    }

    [Fact]
    public async Task ProbeCancellation_ReapsBothChildrenAndAllowsRetry()
    {
        var layout = HostLayout();
        var launched = new List<int>();
        using var first = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var retry = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var cancel = first;
        await using var host = new DshHost(layout, _ => { }, null, null, TimeSpan.Zero)
        {
            StartProcess = psi =>
            {
                var dsh = psi.ArgumentList.Contains("--profile");
                if (dsh) Assert.Equal("--no-open", psi.ArgumentList[^1]);
                psi.FileName = "node";
                psi.ArgumentList.Clear();
                psi.ArgumentList.Add("-e");
                psi.ArgumentList.Add(dsh ? "setTimeout(()=>{},20000)" :
                    "console.log('dshapp-sandbox-keepalive');setTimeout(()=>{},20000)");
                var child = Process.Start(psi)!;
                launched.Add(child.Id);
                if (dsh) cancel.Cancel();
                return child;
            }
        };
        foreach (var attempt in new[] { first, retry })
        {
            cancel = attempt;
            cancel.CancelAfter(TimeSpan.FromSeconds(15));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.ProbeHealthAsync(cancel.Token));
            Assert.Equal(DshHostState.Stopped, host.State);
            Assert.Null(host.TrimmedWebAtStart);
            Assert.Null(host.Token);
        }
        Assert.Equal(4, launched.Count);
        foreach (var pid in launched)
        {
            try
            {
                using var child = Process.GetProcessById(pid);
                Assert.True(await Task.Run(() => child.WaitForExit(3000), TestContext.Current.CancellationToken));
            }
            catch (ArgumentException) { /* Already reaped. */ }
        }
    }

    [Fact]
    public void Profiles_RefreshOnlyOnExplicitStartOrUpdateProbe()
    {
        var vectors = Repo.Vectors("guest-command-line.json");
        var overlays = vectors.GetProperty("webOverlays").EnumerateArray().Select(e => e.GetString()!).ToArray();
        var (layout, _, _) = DeviceLikeLayout();
        foreach (var path in overlays)
        {
            var local = Path.Combine(layout.UserDataDir, path["/root/projects/".Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllText(local, "- insert: []");
        }
        var patch = GuestAssetProvisioner.WebTrimPatchHostPath(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(patch)!);
        var builder = new ProotCommandBuilder(layout);
        var cases = vectors.GetProperty("webProfiles").EnumerateArray().ToArray();
        Assert.Equal(4, cases.Length);
        foreach (var row in cases)
        {
            if (row.GetProperty("asset").GetBoolean()) File.WriteAllText(patch, "- id: modules\n  disabled: true");
            else File.Delete(patch);
            var desired = row.GetProperty("trim").GetBoolean();
            var expected = row.GetProperty("effective").GetBoolean();
            var options = new DshHostOptions(UseTrimmedWeb: () => desired);
            var first = DshHost.BuildDshArgv(builder, options, false, out var active);
            Assert.Equal(expected, active);
            var suffix = new List<string> { "--profile", "web" };
            if (expected) suffix.AddRange(["--patch", vectors.GetProperty("webTrim").GetString()!]);
            foreach (var path in overlays) suffix.AddRange(["--patch", path]);
            suffix.AddRange(vectors.GetProperty("webTail").EnumerateArray().Select(e => e.GetString()!));
            Assert.Equal(suffix, first.SkipWhile(a => a != "--profile"));
            desired = !desired;
            var restart = DshHost.BuildDshArgv(builder, options, true, out var actual, active);
            Assert.Equal(first, restart);
            Assert.Equal(expected, actual);
            var probe = DshHost.BuildDshArgv(builder, options, false, out var probed);
            Assert.Equal(desired && File.Exists(patch), probed);
            Assert.Equal("--no-open", probe[^1]);
            if (active)
            {
                File.Delete(patch);
                Assert.Throws<InvalidOperationException>(() =>
                    DshHost.BuildDshArgv(builder, options, true, out _, active));
            }
        }
    }

    [Fact]
    public void SandboxCommand_EqualsDeviceArgv()
    {
        var (layout, files, native) = DeviceLikeLayout();
        Assert.Equal
            (Norm(Golden("sandboxKeepalive", files, native)), Norm(new ProotCommandBuilder(layout).SandboxCommand()));
    }

    [Fact]
    public void DshCommand_FirstStart_EqualsDeviceArgv_PlusPreserveSymlinks()
    {
        var (layout, files, native) = DeviceLikeLayout();
        Assert.Equal(Norm(ExpectedDshWebArgv(files, native)), Norm(new ProotCommandBuilder(layout).DshCommand()));
    }

    /// <summary>防止把生产差异写回真机抓包：向量必须仍以 --expose-internals 紧接 --import。</summary>
    [Fact]
    public void DeviceArgvVector_RemainsLegacyCapture_WithoutPreserveSymlinks()
    {
        var raw = Golden("dshWeb", "files", "native");
        var exposeIndex = raw.IndexOf("--expose-internals");

        Assert.True(exposeIndex >= 0);
        Assert.DoesNotContain("--preserve-symlinks", raw);
        Assert.Equal("--import", raw[exposeIndex + 1]);
    }

    [Fact]
    public void DshCommand_InPlaceRestart_PreservesGuestCacheBind()
    {
        var (layout, _, _) = DeviceLikeLayout();
        var b = new ProotCommandBuilder(layout);
        var first = b.DshCommand();
        var restart = b.DshCommand(true);
        Assert.Equal(first, restart);
        Assert.Contains(restart, a => a.EndsWith(":/opt/dshmobile-cache", StringComparison.Ordinal));
    }

    [Fact]
    public void DshCommand_WithoutShimFile_HasNoShimBindOrImport()
    {
        var (layout, _, _) = DeviceLikeLayout();
        File.Delete(layout.ShimFile);
        var argv = new ProotCommandBuilder(layout).DshCommand();
        Assert.DoesNotContain(argv, a => a.EndsWith(":/opt/dshmobile", StringComparison.Ordinal));
        Assert.DoesNotContain("--import", argv);
    }

    [Fact]
    public void DshCommand_WithStartupFsCacheShim_AddsSecondImportAfterLinkShim_AndKeepsOnInPlaceRestart()
    {
        var (layout, _, _) = DeviceLikeLayout();
        var cacheShimHost = GuestAssetProvisioner.StartupFsCacheShimHostPath(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(cacheShimHost)!);
        File.WriteAllText(cacheShimHost, "// fs cache shim");

        var builder = new ProotCommandBuilder(layout);
        var first = builder.DshCommand();
        var linkImportIdx = first.ToList().IndexOf(RuntimeConstants.LinkShimGuestPath);
        var cacheImportIdx = first.ToList().IndexOf(GuestAssetProvisioner.GuestStartupFsCacheShim);
        var entryIdx = first.ToList().IndexOf(RuntimeConstants.GuestDshBin);

        Assert.True(linkImportIdx > 0);
        Assert.Equal(linkImportIdx + 2, cacheImportIdx);
        Assert.Equal("--import", first[cacheImportIdx - 1]);
        Assert.True(cacheImportIdx < entryIdx);

        // PR-01 (N-01-01): inPlaceRestart preserves guest-cache and startup-fs-cache-shim.mjs.
        var restart = builder.DshCommand(true);
        Assert.Contains(GuestAssetProvisioner.GuestStartupFsCacheShim, restart);
        Assert.Contains(RuntimeConstants.LinkShimGuestPath, restart);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DshCommand_TrimmedWeb_PassesTrimPatchBeforeOverlays_AndNoOpenAtEnd(bool inPlaceRestart)
    {
        var (layout, _, _) = DeviceLikeLayout();
        var trimHost = GuestAssetProvisioner.WebTrimPatchHostPath(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(trimHost)!);
        File.WriteAllText(trimHost, "- id: modules\n  disabled: true\n");

        var uiOverlay = Path.Combine
            (layout.UserDataDir, ".dsh/dshmobile/dsh-official-plugin/dsh-official-plugin-overlay.yml");
        Directory.CreateDirectory(Path.GetDirectoryName(uiOverlay)!);
        File.WriteAllText(uiOverlay, "- insert: []\n");

        var argv = new ProotCommandBuilder(layout).DshCommand(inPlaceRestart, true).ToList();
        var patches = argv.Select((a, i) => (a, i)).Where(t => t.a == "--patch").Select(t => argv[t.i + 1]).ToList();
        Assert.Equal
            (
             [
                 GuestAssetProvisioner.GuestWebTrimPatch,
                 "/root/projects/.dsh/dshmobile/dsh-official-plugin/dsh-official-plugin-overlay.yml"
             ],
             patches
            );
        Assert.Equal("--no-open", argv[^1]);
        // 原地重启也必须保留 guest-cache 挂载，否则重启后裁剪层与 ui_* 脚本都会读不到。
        Assert.Contains(argv, a => a.EndsWith(":/opt/dshmobile-cache", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DshHost_BuildDshArgv_KeepsTrimmedWeb_OnFirstStartAndInPlaceRestart(bool inPlaceRestart)
    {
        var (layout, _, _) = DeviceLikeLayout();
        var trimHost = GuestAssetProvisioner.WebTrimPatchHostPath(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(trimHost)!);
        File.WriteAllText(trimHost, "- id: modules\n  disabled: true\n");

        var argv = DshHost.BuildDshArgv
            (
             new ProotCommandBuilder(layout),
             new DshHostOptions(true),
             inPlaceRestart
            ).ToList();

        var patchIndex = argv.IndexOf("--patch");
        Assert.True(patchIndex > 0);
        Assert.Equal(GuestAssetProvisioner.GuestWebTrimPatch, argv[patchIndex + 1]);
        Assert.Equal("--no-open", argv[^1]);
        Assert.Contains(argv, a => a.EndsWith(":/opt/dshmobile-cache", StringComparison.Ordinal));
    }

    [Fact]
    public void DshHost_BuildDshArgv_FullWebHasNoTrimPatchAndDoesNotOpenGuestBrowser()
    {
        var (layout, _, _) = DeviceLikeLayout();

        var argv = DshHost.BuildDshArgv(new ProotCommandBuilder(layout), new DshHostOptions(), false);

        Assert.DoesNotContain(GuestAssetProvisioner.GuestWebTrimPatch, argv);
        Assert.Equal("--no-open", argv[^1]);
    }

    [Fact]
    public void DshCommand_PassesOnlyNonEmptyOverlays_InLegacyOrder()
    {
        var (layout, _, _) = DeviceLikeLayout();

        void Overlay(string rel, string content)
        {
            var p = Path.Combine(layout.UserDataDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, content);
        }

        Overlay(".dsh/dshmobile/safe-mode/absolute-safe-mode.yml", "x: 1");
        Overlay(".dsh/dshmobile/plugin-market/market-and-safe-mode-overlay.yml", ""); // empty: skipped
        Overlay(".dsh/dshmobile/dsh-official-plugin/dsh-official-plugin-overlay.yml", "y: 2");
        var argv = new ProotCommandBuilder(layout).DshCommand();
        var patches = argv.Select((a, i) => (a, i)).Where(t => t.a == "--patch").Select(t => argv[t.i + 1]).ToList();
        Assert.Equal
            (
             [
                 "/root/projects/.dsh/dshmobile/dsh-official-plugin/dsh-official-plugin-overlay.yml",
                 "/root/projects/.dsh/dshmobile/safe-mode/absolute-safe-mode.yml"
             ], patches
            );
    }

    [Fact]
    public void Argv_ReadsExactNulSeparatedTokens()
    {
        var pid = Path.Combine(_dir, "proc", "42");
        Directory.CreateDirectory(pid);
        File.WriteAllText(Path.Combine(pid, "stat"), "42 (x) S 1 0");
        File.WriteAllText(Path.Combine(pid, "cmdline"), "/usr/bin/bash\0-c\0echo a b; true\0");
        Assert.Equal
            (["/usr/bin/bash", "-c", "echo a b; true"], ProcessTable.Read(Path.Combine(_dir, "proc"))!.Argv(42));
    }
}
