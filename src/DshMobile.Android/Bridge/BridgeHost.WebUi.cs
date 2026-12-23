using DshMobile.App.Automation.Relay;
using DshMobile.App.Ui;
using DshMobile.Application.Runtime;
using DshMobile.Runtime;
using DshMobile.Runtime.Hosting;
using DshMobile.Runtime.Guest;

namespace DshMobile.App.Bridge;

public sealed partial class BridgeHost
{
    private int _openingBrowser;

    internal async Task<GuestSandboxProbe?> CheckCommandSandboxAsync()
    {
        GuestSandboxProbe? result = null;
        await RunExclusive("sandbox.probe", async () =>
        {
            try
            {
                result = await GuestSandboxProbe.CheckAsync(new ProotGuestProcess(Layout), CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                result = new("error", "error");
            }
            Append($"sandbox.probe {result.Code} bwrap={result.Bubblewrap} landlock={result.Landlock}");
        }).ConfigureAwait(false);
        return result;
    }
    private readonly Lock _draftGate = new();
    private readonly HashSet<Guid> _drafts = [];
    private TaskCompletionSource<WebGeneration>? _landing;

    public bool BrowserSelected => UiPrefs.ReadWebUiPreferences(_context).Requested == WebUiMode.Browser;
    internal bool RequiresSingleRelayApproval => Runtime.Host?.WebPrimary == true ||
        RequestedMode == WebUiMode.Browser;
    private WebUiMode RequestedMode => Volatile.Read(ref _openingBrowser) != 0
        ? WebUiMode.Browser : UiPrefs.ReadWebUiPreferences(_context).Requested;

    public void TrackComposer(Guid id, bool pending)
    {
        lock (_draftGate)
        {
            if (pending) _drafts.Add(id);
            else _drafts.Remove(id);
        }
    }

    private void PageServed(WebGeneration key)
    {
        if (Runtime.Host?.Web is { Authenticated: true } current && current.Key == key)
            Volatile.Read(ref _landing)?.TrySetResult(key);
    }

    // RunExclusive serializes the host effects. Confirmation and provider lookup happen before entry.
    public async Task<string> SwitchBrowserAsync(bool enable, bool provider, Func<Uri, Task<bool>> launch)
    {
        var result = "WEBUI_BUSY";
        await RunExclusive("webui", async () =>
        {
            var before = UiPrefs.ReadWebUiPreferences(_context);
            if (enable == (before.Requested == WebUiMode.Browser)) { result = "WEBUI_STALE"; return; }
            var prior = Runtime.Host;
            var wasRunning = Runtime.HostOwnsProcesses;
            var running = !wasRunning ? null : Runtime.HostTrimmedWebAtStart switch
            {
                true => WebUiProfile.Trimmed,
                false => prior?.WebPrimary == true ? WebUiProfile.Full : WebUiProfile.Compatible,
                _ => (WebUiProfile?)null
            };
            if (wasRunning && running is null) { result = "WEBUI_STOP_REQUIRED"; return; }
            bool draft;
            lock (_draftGate) draft = _drafts.Count != 0;
            var guard = new WebUiSwitchGuard(draft, Governance.Leases.HasActiveLease || !Agent.IsAgentIdleForIdleStop,
                Runtime.Terminals.Count > 0, IsLocalWebUiPortalBusy(), CsRelay.GuestFacing, wasRunning,
                Runtime.HostState == DshHostState.Ready);
            result = guard.Check(enable, running, provider);
            if (result != "OK") { Report(false, result, null); return; }

            if (!enable)
            {
                // An explicit stop already drained the host. Do not start it again just to leave Browser.
                RevokeLocalWebUiPortal();
                result = UiPrefs.CommitBrowser(_context, false) ? "OK" : "WEBUI_SAVE_FAILED";
                Report(result == "OK", result, null);
                return;
            }

            var machine = new WebUiSwitch(before, new WebUiChoice(before.Requested), running);
            result = machine.Request(new WebUiChoice(WebUiMode.Browser), false);
            if (result != "OK") return;
            void Move(WebUiStep step, WebUiSignal signal)
            {
                if (machine.Advance(machine.Generation, step, signal) != "OK")
                    throw new InvalidOperationException("WEBUI_STALE");
            }
            Move(WebUiStep.Confirm, WebUiSignal.Confirmed);
            result = "WEBUI_SWITCH_FAILED";
            var stopped = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = deadline.Token;
            try
            {
                RevokeLocalWebUiPortal();
                Move(WebUiStep.Revoke, WebUiSignal.Revoked);
                if (machine.Step == WebUiStep.Stop)
                {
                    var stop = await Runtime.StopAsync(ct).ConfigureAwait(false);
                    if (!stop.Ok) { result = stop.Code; return; }
                    stopped = true;
                    Move(WebUiStep.Stop, WebUiSignal.Stopped);
                }
                Volatile.Write(ref _openingBrowser, 1);
                if (machine.Step == WebUiStep.Start)
                {
                    await Network.EnsureReadyAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
                    var start = await Runtime.StartAsync(DshProfile.Web, ct).ConfigureAwait(false);
                    if (!start.Ok) { result = start.Code; return; }
                    Move(WebUiStep.Start, WebUiSignal.Started);
                }

                var landing = new TaskCompletionSource<WebGeneration>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref _landing, landing);
                var host = Runtime.Host;
                if (host is not { WebPrimary: true }) return;
                var until = Environment.TickCount64 + 15000;
                while (!CanOpenLocalWebUiPortal && Environment.TickCount64 < until && host.State == DshHostState.Ready)
                    await Task.Delay(100, ct).ConfigureAwait(false);
                var key = host.Web.Key;
                var uri = TryIssueLocalWebUiPortalUri();
                if (uri is null) { result = host.Web.Error ?? "WEBUI_UNAVAILABLE"; return; }
                if (!await launch(uri).WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false))
                { result = "WEBUI_NO_BROWSER"; return; }
                var loaded = await landing.Task.WaitAsync(TimeSpan.FromSeconds(60), ct).ConfigureAwait(false);
                if (loaded != key || host.Web.Key != key || !host.Web.Authenticated || !CanOpenLocalWebUiPortal) return;
                Move(WebUiStep.Authenticate, WebUiSignal.Authenticated);
                Move(WebUiStep.Open, WebUiSignal.Opened);
                if (!UiPrefs.CommitBrowser(_context, true)) { result = "WEBUI_SAVE_FAILED"; return; }
                Volatile.Write(ref _userStopped, 0);
                result = "OK";
            }
            catch (Exception ex)
            {
                result = ex is TimeoutException or OperationCanceledException ? "WEBUI_TIMEOUT" : "WEBUI_SWITCH_FAILED";
            }
            finally
            {
                Volatile.Write(ref _landing, null);
                Volatile.Write(ref _openingBrowser, 0);
                if (result != "OK")
                {
                    RevokeLocalWebUiPortal();
                    try
                    {
                        if (stopped || !wasRunning)
                        {
                            var clean = !Runtime.HostOwnsProcesses ||
                                (await Runtime.StopAsync(CancellationToken.None).ConfigureAwait(false)).Ok;
                            if (!clean || stopped && !(await Runtime.StartAsync(DshProfile.Web, CancellationToken.None)
                                    .ConfigureAwait(false)).Ok) result = "WEBUI_RECOVERY_FAILED";
                        }
                    }
                    catch (Exception) { result = "WEBUI_RECOVERY_FAILED"; }
                }
                Report(result == "OK", result, null);
            }
        }).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    ///     仅在应用内切换官方 WebUI 对话模式（不检查、不拉起外部浏览器）；
    ///     确认并启动本机 DSH 完整 Web 配置后提交偏好，随后由界面直接切到应用内「对话」页签加载。
    /// </summary>
    public async Task<string> SwitchInlineWebUiAsync(bool enable)
    {
        var result = "WEBUI_BUSY";
        await RunExclusive("webui", async () =>
        {
            var before = UiPrefs.ReadWebUiPreferences(_context);
            if (enable == (before.Requested == WebUiMode.Browser)) { result = "WEBUI_STALE"; return; }
            var prior = Runtime.Host;
            var wasRunning = Runtime.HostOwnsProcesses;
            var running = !wasRunning ? null : Runtime.HostTrimmedWebAtStart switch
            {
                true => WebUiProfile.Trimmed,
                false => prior?.WebPrimary == true ? WebUiProfile.Full : WebUiProfile.Compatible,
                _ => (WebUiProfile?)null
            };
            if (wasRunning && running is null) { result = "WEBUI_STOP_REQUIRED"; return; }
            bool draft;
            lock (_draftGate) draft = _drafts.Count != 0;
            var guard = new WebUiSwitchGuard(draft, Governance.Leases.HasActiveLease || !Agent.IsAgentIdleForIdleStop,
                Runtime.Terminals.Count > 0, IsLocalWebUiPortalBusy(), CsRelay.GuestFacing, wasRunning,
                Runtime.HostState == DshHostState.Ready);
            result = guard.Check(enable, running, true);
            if (result != "OK") { Report(false, result, null); return; }

            if (!enable)
            {
                RevokeLocalWebUiPortal();
                result = UiPrefs.CommitBrowser(_context, false) ? "OK" : "WEBUI_SAVE_FAILED";
                Report(result == "OK", result, null);
                return;
            }

            var machine = new WebUiSwitch(before, new WebUiChoice(before.Requested), running);
            result = machine.Request(new WebUiChoice(WebUiMode.Browser), false);
            if (result != "OK") return;
            void Move(WebUiStep step, WebUiSignal signal)
            {
                if (machine.Advance(machine.Generation, step, signal) != "OK")
                    throw new InvalidOperationException("WEBUI_STALE");
            }
            Move(WebUiStep.Confirm, WebUiSignal.Confirmed);
            result = "WEBUI_SWITCH_FAILED";
            var stopped = false;
            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var ct = deadline.Token;
            try
            {
                RevokeLocalWebUiPortal();
                Move(WebUiStep.Revoke, WebUiSignal.Revoked);
                if (machine.Step == WebUiStep.Stop)
                {
                    var stop = await Runtime.StopAsync(ct).ConfigureAwait(false);
                    if (!stop.Ok) { result = stop.Code; return; }
                    stopped = true;
                    Move(WebUiStep.Stop, WebUiSignal.Stopped);
                }
                Volatile.Write(ref _openingBrowser, 1);
                if (machine.Step == WebUiStep.Start)
                {
                    await Network.EnsureReadyAsync(TimeSpan.FromMilliseconds(1500), ct).ConfigureAwait(false);
                    var start = await Runtime.StartAsync(DshProfile.Web, ct).ConfigureAwait(false);
                    if (!start.Ok) { result = start.Code; return; }
                    Move(WebUiStep.Start, WebUiSignal.Started);
                }

                var host = Runtime.Host;
                if (host is not { WebPrimary: true }) return;
                var until = Environment.TickCount64 + 15000;
                while (!CanOpenLocalWebUiPortal && Environment.TickCount64 < until && host.State == DshHostState.Ready)
                    await Task.Delay(100, ct).ConfigureAwait(false);
                if (!CanOpenLocalWebUiPortal) { result = host.Web.Error ?? "WEBUI_UNAVAILABLE"; return; }
                if (!UiPrefs.CommitBrowser(_context, true)) { result = "WEBUI_SAVE_FAILED"; return; }
                Volatile.Write(ref _userStopped, 0);
                result = "OK";
            }
            catch (Exception ex)
            {
                result = ex is TimeoutException or OperationCanceledException ? "WEBUI_TIMEOUT" : "WEBUI_SWITCH_FAILED";
            }
            finally
            {
                Volatile.Write(ref _openingBrowser, 0);
                if (result != "OK")
                {
                    RevokeLocalWebUiPortal();
                    try
                    {
                        if (stopped || !wasRunning)
                        {
                            var clean = !Runtime.HostOwnsProcesses ||
                                (await Runtime.StopAsync(CancellationToken.None).ConfigureAwait(false)).Ok;
                            if (!clean || stopped && !(await Runtime.StartAsync(DshProfile.Web, CancellationToken.None)
                                    .ConfigureAwait(false)).Ok) result = "WEBUI_RECOVERY_FAILED";
                        }
                    }
                    catch (Exception) { result = "WEBUI_RECOVERY_FAILED"; }
                }
                Report(result == "OK", result, null);
            }
        }).ConfigureAwait(false);
        return result;
    }
}
