namespace DshMobile.Application.Runtime;

/// <summary>Decide before revoking a portal or touching the host. No text or credential is collected.</summary>
public readonly record struct WebUiSwitchGuard(bool HasDraft, bool ActiveWork, bool TerminalOpen,
    bool PortalBusy, bool RelayActive, bool ProcessOwned, bool HostReady)
{
    public string Check(bool entering, WebUiProfile? running, bool provider)
    {
        if (entering && !provider) return "WEBUI_NO_BROWSER";
        if (HasDraft || ActiveWork || TerminalOpen || PortalBusy) return "WEBUI_BUSY";
        if (ProcessOwned && !HostReady) return "WEBUI_STOP_REQUIRED";
        // No read-only task signal is available yet. Do not infer that a browser's work is finished.
        if (!entering && ProcessOwned) return "WEBUI_STOP_REQUIRED";
        // Even a full-profile transfer loses the native conversation boundary.
        if (RelayActive) return "WEBUI_RELAY_ACTIVE";
        return "OK";
    }
}
