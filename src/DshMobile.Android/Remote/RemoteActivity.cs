#region

using _Microsoft.Android.Resource.Designer;
using Android.Content;
using Android.Content.Res;
using Android.Graphics;
using Android.Views;
using DshMobile.App.Bridge;
using DshMobile.App.Chat;
using DshMobile.App.LocalNetwork;
using DshMobile.App.Plugins;
using DshMobile.App.Ui;
using DshMobile.Application.LocalNetwork;
using DshMobile.Core.Contracts;
using DshMobile.Runtime;
using DshMobile.Runtime.Remote;
using Google.Android.Material.Button;
using Google.Android.Material.Dialog;
using Google.Android.Material.ProgressIndicator;
using System.Globalization;
using Exception = Java.Lang.Exception;
using Object = Java.Lang.Object;
using String = Java.Lang.String;

#endregion

namespace DshMobile.App.Remote;

/// <summary>
///     Remote DSH host over SSH (TASK-012, ADR-0006). Shows the phone's SSH public key (private key stays in Android
///     Keystore), edits one host profile, connects over C# SSH.NET with explicit host-key confirmation (ADR-0012), starts
///     /
///     stops the remote <c>dsh web</c> (ADR-0013) and reports what the remote really offers. Remote never gets this
///     phone's
///     ui_*. ADR-0021: the same steps as a Material 3 page (connection, host profile, public key).
/// </summary>
[Activity(Label = "@string/remote_title", Exported = false, WindowSoftInputMode = SoftInput.AdjustResize)]
public sealed class RemoteActivity : DshActivity
{
    private BridgeHost _bridge = null!;
    private Button[] _buttons = [];

    private MaterialButton _connect = null!,
                           _disconnect = null!,
                           _start = null!,
                           _stop = null!,
                           _openChat = null!,
                           _openWebUi = null!,
                           _remove = null!;

    private View _connectedActions = null!;
    private TextView _key = null!;
    private TextView _keyMeta = null!;
    private EditText _label = null!, _host = null!, _port = null!, _user = null!, _dshPort = null!;
    private LinearProgressIndicator _progress = null!;
    private string? _publicKeyLine;
    private RemoteHost? _selected;
    private ImageView _statusIcon = null!;
    private TextView _statusText = null!;
    private TextView _statusTitle = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetScreen(ResourceConstant.Layout.activity_remote, ResourceConstant.String.remote_title);
        _bridge = DshMobileApplication.Current.Bridge;
        _progress = FindViewById<LinearProgressIndicator>(ResourceConstant.Id.remote_progress)!;
        _key = FindViewById<TextView>(ResourceConstant.Id.remote_key)!;
        _keyMeta = FindViewById<TextView>(ResourceConstant.Id.remote_key_meta)!;
        _statusTitle = FindViewById<TextView>(ResourceConstant.Id.remote_status_title)!;
        _statusIcon = FindViewById<ImageView>(ResourceConstant.Id.remote_status_icon)!;
        _statusText = FindViewById<TextView>(ResourceConstant.Id.remote_status)!;
        _connectedActions = FindViewById(ResourceConstant.Id.remote_connected_actions)!;
        _label = FindViewById<EditText>(ResourceConstant.Id.remote_label)!;
        _host = FindViewById<EditText>(ResourceConstant.Id.remote_host)!;
        _port = FindViewById<EditText>(ResourceConstant.Id.remote_port)!;
        _user = FindViewById<EditText>(ResourceConstant.Id.remote_user)!;
        _dshPort = FindViewById<EditText>(ResourceConstant.Id.remote_dsh_port)!;

        var copy = Wire(ResourceConstant.Id.remote_copy_key, CopyKey);
        var save = Wire(ResourceConstant.Id.remote_save, Save);
        _connect = Wire(ResourceConstant.Id.remote_connect, () => _ = ConnectAsync());
        _start = Wire(ResourceConstant.Id.remote_start, StartDsh);
        _stop = Wire(ResourceConstant.Id.remote_stop, StopDsh);
        _openChat = Wire(ResourceConstant.Id.remote_open_chat, OpenRemoteNativeChat);
        _openWebUi = Wire(ResourceConstant.Id.remote_open_webui, OpenRemoteWebUi);
        _disconnect = Wire
            (
             ResourceConstant.Id.remote_disconnect, () =>
             {
                 _bridge.Agent.DetachRemoteHost();
                 CsRemoteConnection.Clear();
                 SetStatus(GetString(ResourceConstant.String.remote_cs_disconnected));
                 _bridge.Note("remote disconnect");
             }
            );
        _remove = Wire(ResourceConstant.Id.remote_remove, ConfirmRemove);
        _buttons = [copy, save, _connect, _start, _stop, _openChat, _openWebUi, _disconnect, _remove];
        ShowConnection();
    }

    /// <summary>The status block; <see cref="ShowConnection" /> keeps the title and buttons in step with the session.</summary>
    private void SetStatus(string text)
    {
        _statusText.Text = text;
        _statusText.Visibility = text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        ShowConnection();
    }

    private void ShowConnection()
    {
        var session = CsRemoteConnection.Session;
        var connected = session is not null;
        var ready = connected && session!.LoopbackBaseUri is not null && !string.IsNullOrEmpty(session.Token);
        _statusTitle.SetText
            (
             connected
                 ? ResourceConstant.String.remote_connected_title
                 : ResourceConstant.String.remote_not_connected_title
            );
        _statusIcon.ImageTintList = ColorStateList.ValueOf
            (
             new Color
                 (
                  connected
                      ? Rows.Color(_statusIcon, ResourceConstant.Attribute.colorPrimary)
                      : Rows.Color(_statusIcon, ResourceConstant.Attribute.colorOnSurfaceVariant)
                 )
            );
        _connect.Visibility = connected ? ViewStates.Gone : ViewStates.Visible;
        _connectedActions.Visibility = connected ? ViewStates.Visible : ViewStates.Gone;
        _disconnect.Visibility = connected ? ViewStates.Visible : ViewStates.Gone;
        _start.Visibility = connected ? ViewStates.Visible : ViewStates.Gone;
        _stop.Visibility = connected ? ViewStates.Visible : ViewStates.Gone;
        _openChat.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
        _openWebUi.Visibility = ready ? ViewStates.Visible : ViewStates.Gone;
        _remove.Visibility = _selected is null ? ViewStates.Gone : ViewStates.Visible;
    }

    /// <summary>
    ///     经一次性回环票据在应用内浏览器打开远程完整 WebUI（ADR-0036）：确认后即时签发，远程启动令牌与
    ///     代理 Cookie 绝不进入浏览器 URL。不可用时通过状态行提示。
    /// </summary>
    private void OpenRemoteWebUi()
    {
        if (!CsRemoteConnection.HasIsolatedBrowser)
        {
            SetStatus("当前浏览器无法保证本机与远程网页数据隔离。请使用原生 SSH 会话。");
            return;
        }
        PluginBrowserDialogs.ConfirmAndOpenRemoteWebUi
            (
             this,
             _openWebUi,
             () => CsRemoteConnection.CanOpenRemoteWebUiPortal,
             () => CsRemoteConnection.TryIssueRemoteWebUiPortalUri(),
             () => SetStatus(GetString(ResourceConstant.String.remote_webui_unavailable))
            );
    }

    private void OpenRemoteNativeChat()
    {
        if (CsRemoteConnection.Session is not { } session ||
            session.LoopbackBaseUri is null ||
            string.IsNullOrEmpty(session.Token))
        {
            SetStatus(GetString(ResourceConstant.String.remote_not_connected));
            return;
        }

        var label = _selected?.Label is { Length: > 0 } l ? l : session.Profile.Label;
        _bridge.Agent.AttachRemoteHost(label, session);
        var intent = new Intent(this, typeof(ChatActivity));
        intent.PutExtra(ChatActivity.ExtraIsRemote, true);
        StartActivity(intent);
    }

    protected override void OnResume()
    {
        base.OnResume();
        _ = LoadAsync();
    }

    /// <summary>The SSH identity (Keystore key created on first use) and the stored profiles.</summary>
    private async Task LoadAsync()
    {
        Enable(false);
        SshIdentityFacts id;
        try
        {
            id = await Task.Run
                     (() =>
                      {
                          try
                          {
                              AndroidSshKeySource.Ensure();
                          }
                          catch (Exception e)
                          {
                              return new SshIdentityFacts
                                  (false, null, null, null, null, $"create key: {e.GetType().Name}: {e.Message}");
                          }

                          return SshIdentity.Probe(new AndroidSshKeySource());
                      }
                     );
        }
        finally
        {
            Enable(true);
        }

        if (id is { PublicKeyLine: { } line, Fingerprint: { } fp })
        {
            var hw = id.HardwareBacked switch
                     {
                         true  => GetString(ResourceConstant.String.remote_key_hw),
                         false => GetString(ResourceConstant.String.remote_key_sw), null => "?"
                     };
            _publicKeyLine = line;
            _key.Text = line;
            _keyMeta.Text = $"{fp} · {hw}"
                          + (id.SelfTestVerified == false
                                 ? "\n" + Fmt(ResourceConstant.String.remote_key_selftest_failed, id.Error ?? "?")
                                 : "");
        }
        else
        {
            _publicKeyLine = null;
            _key.Text = "";
            _keyMeta.Text = Fmt(ResourceConstant.String.remote_key_unavailable, id.Error ?? "no key");
        }

        // The public line is what the user copies into authorized_keys anyway (not a secret).
        _bridge.Note
            (
             $"remote identity: present={id.KeyPresent} hw={id.HardwareBacked?.ToString() ?? "?"} selftest={id.SelfTestVerified?.ToString() ?? "-"} key={id.PublicKeyLine ?? "-"} {id.Fingerprint ?? ""}"
            );
        var hosts = CsRemoteHosts.List(this);
        if (hosts.Count > 0) Select(CsRemoteHosts.ToDto(hosts[^1]));
        if (CsRemoteConnection.Status() is { } cs) ShowCs(cs);
    }

    private void Select(RemoteHost h)
    {
        _selected = h;
        _remove.Visibility = ViewStates.Visible;
        _label.Text = h.Label;
        _host.Text = h.Host;
        _port.Text = h.Port.ToString(CultureInfo.InvariantCulture);
        _user.Text = h.User;
        _dshPort.Text = h.DshPort.ToString(CultureInfo.InvariantCulture);
    }

    private void Save()
    {
        if (!int.TryParse(_port.Text, out var port) || !int.TryParse(_dshPort.Text, out var dshPort))
        {
            SetStatus(GetString(ResourceConstant.String.remote_bad_port));
            return;
        }

        var req = new RemoteHostRequest
            (_selected?.Id, _label.Text ?? "", (_host.Text ?? "").Trim(), port, (_user.Text ?? "").Trim(), dshPort);
        try
        {
            var cs = CsRemoteHosts.Save(this, req);
            _bridge.Note
                (
                 $"remote.hosts.save: {(req.Id is null ? "new" : "updated")} host, pin {(cs.PinnedFingerprint is null ? "none" : "kept")}"
                );
            Select(CsRemoteHosts.ToDto(cs));
            SetStatus
                (
                 GetString
                     (
                      cs.PinnedFingerprint is null
                          ? ResourceConstant.String.remote_saved_unpinned
                          : ResourceConstant.String.remote_saved_pinned
                     )
                );
        }
        catch (RemoteProfileException e)
        {
            SetStatus($"remote.hosts.save FAILED {RuntimeErrorCodes.BadRequest}: {e.Message}");
        }
    }

    /// <summary>
    ///     C# connect (ADR-0012): SSH.NET connects to the stored profile with its pin and the Keystore key and runs the probe.
    ///     An unknown key is refused and shown; the user may pin exactly that key after comparing it, then C# connects again.
    /// </summary>
    private async Task ConnectAsync()
    {
        if (_selected is null)
        {
            SetStatus(GetString(ResourceConstant.String.remote_save_first));
            return;
        }

        var hostId = _selected.Id;
        CsRemoteConnection.Clear();
        var profile = RemoteHostProfile.ParseStored(StoredHosts()).FirstOrDefault(p => p.Id == hostId);
        if (profile is null)
        {
            SetStatus(GetString(ResourceConstant.String.remote_save_first));
            return;
        }

        SetStatus(GetString(ResourceConstant.String.remote_cs_connecting));
        Enable(false);
        try
        {
            // ADR-0032: a private literal (192.168.x, .local, ...) cannot be reached on Android 17 without the LAN
            // permission; ask first so the user sees a prompt instead of a 30 s timeout. A public host is not gated,
            // and a denial still falls through to the real connect so the failure is the platform's, not ours.
            var lan = LocalNetworkDecision.NotRequired;
            if (LocalNetworkPolicy.IsPrivateHost
                    (profile.Host))
                lan = await LocalNetworkAccess.EnsureAsync(this, profile.Host).ConfigureAwait(true);
            var connector = CsRemoteConnection.Connector();
            var attempt = await Task.Run(() => connector.ConnectAsync(profile));
            CsRemoteConnection.Set(profile, attempt);
            // The key this attempt was shown is the only one a following trust may pin.
            CsRemoteHosts.Presented(profile, attempt);
            _bridge.Note
                (
                 $"remote connect: state={attempt.State} code={attempt.Code}"
               + (lan == LocalNetworkDecision.NeedsPermission
                      ? $" lan={LocalNetworkCodes.PermissionDenied}"
                      : string.Empty)
                );
            if (CsRemoteConnection.Status() is { } st) ShowCs(st);
            if (attempt is { Code: RemoteCodes.HostKeyUnknown, Fingerprint: { } fp })
                ConfirmFingerprint(CsRemoteHosts.ToDto(profile), fp, attempt.KeyType);
        }
        catch (System.Exception e)
        {
            SetStatus(Fmt(ResourceConstant.String.remote_cs_failed, $"{e.GetType().Name}: {e.Message}"));
        }
        finally
        {
            Enable(true);
        }
    }

    /// <summary>Start / stop of the remote DSH on the open C# session (ADR-0013).</summary>
    private void StartDsh()
    {
        RemoteDsh(true);
    }

    private void StopDsh()
    {
        RemoteDsh(false);
    }

    private void RemoteDsh(bool start)
    {
        if (CsRemoteConnection.Session is { } cs)
        {
            _ = CsDshAsync(cs, start);
            return;
        }

        SetStatus(GetString(ResourceConstant.String.remote_not_connected));
    }

    private async Task CsDshAsync(RemoteSshSession session, bool start)
    {
        Enable(false);
        try
        {
            var d = await Task.Run(() => start ? session.StartDshAsync() : session.StopDshAsync());
            if (!start)
                // 停止远端 DSH 即失效：立即吊销一次性票据与全部代理会话。
                CsRemoteConnection.RevokeRemoteWebUiPortal();
            _bridge.Note
                (
                 $"remote {(start ? "start" : "stop")}: state={d.State} code={d.Code} http={d.HttpUnauthenticated?.ToString(CultureInfo.InvariantCulture) ?? "-"} still={d.RemoteDshStillRunning?.ToString() ?? "-"} token={d.HasLaunchToken}"
                );
            if (CsRemoteConnection.Status(d) is { } st) ShowCs(st);
        }
        catch (System.Exception e)
        {
            SetStatus(Fmt(ResourceConstant.String.remote_cs_failed, $"{e.GetType().Name}: {e.Message}"));
        }
        finally
        {
            Enable(true);
        }
    }

    private void ShowCs(RemoteStatusInfo s)
    {
        Show(s);
        var extra = GetString(ResourceConstant.String.remote_cs_marker);
        if (s.Code == RemoteCodes.HostKeyUnknown && s.Fingerprint is { } fp)
            extra += $"\n{s.KeyType ?? "?"} {fp}\n{GetString(ResourceConstant.String.remote_cs_unknown_hint)}";
        SetStatus(extra + "\n" + _statusText.Text);
    }

    /// <summary>
    ///     The user compares the fingerprint with the server's own (ssh-keygen -lf) before trusting it. Only the key the last
    ///     C# attempt was shown can be pinned; then C# connects again.
    /// </summary>
    private void ConfirmFingerprint(RemoteHost host, string fingerprint, string? keyType)
    {
        new MaterialAlertDialogBuilder(this)
           .SetIcon(ResourceConstant.Drawable.ic_key)!
           .SetTitle(ResourceConstant.String.remote_trust_title)!
           .SetMessage
                (
                 Fmt
                     (
                      ResourceConstant.String.remote_trust_message, $"{host.User}@{host.Host}:{host.Port}",
                      keyType ?? "?", fingerprint
                     )
                )!
           .SetPositiveButton
                (
                 ResourceConstant.String.remote_trust_yes, async (_, _) =>
                 {
                     try
                     {
                         var all = CsRemoteHosts.Trust(this, host.Id, fingerprint);
                         _bridge.Note("remote.trust: pinned the key the connection was shown");
                         if (all.FirstOrDefault(p => p.Id == host.Id) is { } pinned)
                         {
                             Select(CsRemoteHosts.ToDto(pinned));
                             await ConnectAsync();
                         }
                     }
                     catch (RemoteProfileException e)
                     {
                         SetStatus($"remote.trust FAILED {RuntimeErrorCodes.BadRequest}: {e.Message}");
                     }
                 }
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private void ConfirmRemove()
    {
        if (_selected is not { } h) return;
        new MaterialAlertDialogBuilder(this)
           .SetIcon(ResourceConstant.Drawable.ic_delete)!
           .SetTitle(Fmt(ResourceConstant.String.remote_remove_confirm, h.Label))!
           .SetPositiveButton
                (
                 ResourceConstant.String.remote_remove, (_, _) =>
                 {
                     _bridge.Agent.DetachRemoteHost();
                     CsRemoteConnection.Clear(); // removing a host also disconnects it
                     CsRemoteHosts.Remove(this, h.Id);
                     _bridge.Note("remote.hosts.remove");
                     _selected = null;
                     ShowConnection();
                     SetStatus(GetString(ResourceConstant.String.remote_removed));
                 }
                )
           .SetNegativeButton(Android.Resource.String.Cancel, (_, _) => { })
           .Show();
    }

    private void CopyKey()
    {
        var text = _publicKeyLine;
        if (text is null || !text.StartsWith("ecdsa-sha2-nistp256 ", StringComparison.Ordinal)) return;
        var cm = (ClipboardManager)GetSystemService(ClipboardService)!;
        cm.PrimaryClip = ClipData.NewPlainText("ssh public key", text);
        Toast.MakeText(this, ResourceConstant.String.remote_key_copied, ToastLength.Short)!.Show();
    }

    /// <summary>The profile list exactly as stored (SharedPreferences, same file and format as DSHBox RemoteHosts).</summary>
    private string? StoredHosts()
    {
        return CsRemoteHosts.Stored(this);
    }

    private void Show(RemoteStatusInfo s)
    {
        var lines = new List<string>
        {
            $"{GetString(ResourceConstant.String.remote_state)}：{s.State} · {s.Code}{(s.Label is { } l ? " · " + l : "")}"
        };
        if (s.Message is { } m) lines.Add(m);
        if (s.Probe is { } p)
        {
            lines.Add($"node：{(p.Node ? p.NodeVersion : GetString(ResourceConstant.String.remote_missing))}");
            lines.Add($"dsh：{(p.Dsh ? p.DshVersion : GetString(ResourceConstant.String.remote_missing))}");
        }

        if (s.LocalPort is { } lp)
            lines.Add
                ($"{GetString(ResourceConstant.String.remote_forward)}：127.0.0.1:{lp} → remote 127.0.0.1:{s.DshPort}");
        if (s.HttpUnauthenticated is { } http) lines.Add(Fmt(ResourceConstant.String.remote_http, http.ToString(CultureInfo.InvariantCulture)));
        lines.Add
            (
             GetString
                 (s.HasLaunchToken ? ResourceConstant.String.remote_token_yes : ResourceConstant.String.remote_token_no)
            );
        if (s.RemoteDshStillRunning is { } still)
            lines.Add
                (
                 GetString
                     (still ? ResourceConstant.String.remote_still_running : ResourceConstant.String.remote_stopped)
                );
        if (s.Code == RemoteCodes.HostKeyChanged) lines.Add(GetString(ResourceConstant.String.remote_key_changed));
        if (s.Code == RemoteCodes.AuthFailed) lines.Add(GetString(ResourceConstant.String.remote_auth_hint));
        SetStatus(string.Join('\n', lines));
    }

    private string Fmt(int resId, params string[] args)
    {
        return GetString(resId, args.Select(a => (Object)new String(a)).ToArray()) ?? "";
    }

    private MaterialButton Wire(int id, Action onClick)
    {
        var b = FindViewById<MaterialButton>(id)!;
        b.Click += (_, _) => onClick();
        return b;
    }

    private void Enable(bool on)
    {
        _progress.Visibility = on ? ViewStates.Gone : ViewStates.Visible;
        foreach (var b in _buttons) b.Enabled = on;
    }
}
