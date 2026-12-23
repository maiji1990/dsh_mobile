namespace DshMobile.Application.Runtime;

// ADR-0050. Only local choices are durable. Never store the remote endpoint or a launch URI here.
public enum WebUiMode { Native, Compatible, Browser, Embedded }
public enum WebUiTarget { Local, Remote }
public enum WebUiSurface { Native, Browser, Embedded }
public enum WebUiProfile { Trimmed, Full, Compatible }

public readonly record struct WebUiChoice(WebUiMode Mode, WebUiTarget Target = WebUiTarget.Local)
{
    public WebUiSurface Surface => Mode switch
    {
        WebUiMode.Browser => WebUiSurface.Browser,
        WebUiMode.Embedded => WebUiSurface.Embedded,
        _ => WebUiSurface.Native
    };

    // Remote selections do not own the local DSH process.
    public WebUiProfile? LocalProfile => Target != WebUiTarget.Local ? null :
        Mode switch
        {
            WebUiMode.Native => WebUiProfile.Trimmed,
            WebUiMode.Compatible => WebUiProfile.Compatible,
            _ => WebUiProfile.Full
        };

    public bool IsAllowed(bool embeddedEnabled, bool remoteIsolated) =>
        Enum.IsDefined(Mode) && Enum.IsDefined(Target) &&
        (Mode != WebUiMode.Embedded || embeddedEnabled) &&
        (Target == WebUiTarget.Local || remoteIsolated && Mode is WebUiMode.Browser or WebUiMode.Embedded);
}

public readonly record struct WebUiPreferences(WebUiMode Requested, WebUiMode? LastSuccessful)
{
    // Pure read migration. Missing keys do not modify the old compatibility switch.
    public static WebUiPreferences Restore(bool legacyFull, string? requested, string? successful)
    {
        var last = Parse(successful);
        var legacy = legacyFull ? WebUiMode.Compatible : WebUiMode.Native;
        var desired = requested == null ? legacy : Parse(requested) ?? WebUiMode.Native;
        // Interrupted switches must never select an unconfirmed Web surface on restart.
        if (desired is WebUiMode.Browser or WebUiMode.Embedded && desired != last)
            desired = last ?? legacy;
        return new WebUiPreferences(desired, last);
    }

    private static WebUiMode? Parse(string? text) => text switch
    {
        "native" => WebUiMode.Native,
        "compatible" => WebUiMode.Compatible,
        "browser" => WebUiMode.Browser,
        "embedded" => WebUiMode.Embedded,
        _ => null
    };

    public static string Key(WebUiMode mode) => mode switch
    {
        WebUiMode.Native => "native",
        WebUiMode.Compatible => "compatible",
        WebUiMode.Browser => "browser",
        WebUiMode.Embedded => "embedded",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };
}

public enum WebUiStep { Idle, Confirm, Revoke, Stop, Start, Authenticate, Open, Recover }
public enum WebUiSignal { Confirmed, Revoked, Stopped, Started, Authenticated, Opened, Failed, Canceled, Recovered }

/// <summary>
/// Serialized by the caller. Each effect is dispatched after leaving the runtime lock.
/// An acknowledgement must match both the pending effect and its generation.
/// </summary>
public sealed class WebUiSwitch(WebUiPreferences preferences, WebUiChoice? active, WebUiProfile? running)
{
    public WebUiPreferences Preferences { get; private set; } = preferences;
    public WebUiChoice? Active { get; private set; } = active;
    public WebUiProfile? Running { get; private set; } = running;
    public WebUiChoice? Pending { get; private set; }
    public WebUiStep Step { get; private set; }
    public long Generation { get; private set; }

    // Codes are mapped to localized messages at the presentation boundary.
    public string Request(WebUiChoice target, bool busy, bool embeddedEnabled = false, bool remoteIsolated = false)
    {
        if (busy || Step != WebUiStep.Idle) return "WEBUI_BUSY";
        if (!target.IsAllowed(embeddedEnabled, remoteIsolated)) return "WEBUI_UNAVAILABLE";
        Generation++;
        Pending = target;
        Step = WebUiStep.Confirm;
        return "OK";
    }

    public void Invalidate(WebUiProfile? observedProfile)
    {
        Generation++;
        Running = observedProfile;
        Active = null;
        Finish();
    }

    public string Advance(long generation, WebUiStep expected, WebUiSignal signal)
    {
        if (generation != Generation || Step != expected || Pending is not { } next) return "WEBUI_STALE";
        if (Step == WebUiStep.Recover)
        {
            if (signal != WebUiSignal.Recovered) return "WEBUI_STALE";
            Finish();
            return "OK";
        }

        if (signal is WebUiSignal.Failed or WebUiSignal.Canceled)
        {
            if (Step == WebUiStep.Confirm) Finish();
            else
            {
                Active = null;
                Step = WebUiStep.Recover;
            }
            return signal == WebUiSignal.Canceled ? "WEBUI_CANCELED" : "WEBUI_SWITCH_FAILED";
        }

        switch (Step, signal)
        {
            case (WebUiStep.Confirm, WebUiSignal.Confirmed):
                Step = WebUiStep.Revoke;
                break;
            case (WebUiStep.Revoke, WebUiSignal.Revoked):
                Active = null;
                Step = next.LocalProfile is { } profile && profile != Running
                    ? Running == null ? WebUiStep.Start : WebUiStep.Stop
                    : PageStep(next);
                break;
            case (WebUiStep.Stop, WebUiSignal.Stopped):
                Running = null;
                Step = WebUiStep.Start;
                break;
            case (WebUiStep.Start, WebUiSignal.Started):
                Running = next.LocalProfile;
                Step = PageStep(next);
                break;
            case (WebUiStep.Authenticate, WebUiSignal.Authenticated):
                Step = WebUiStep.Open;
                break;
            case (WebUiStep.Open, WebUiSignal.Opened):
                Active = next;
                if (next.Target == WebUiTarget.Local)
                    Preferences = new WebUiPreferences(next.Mode, next.Mode);
                Finish();
                break;
            default:
                return "WEBUI_STALE";
        }
        return "OK";
    }

    private static WebUiStep PageStep(WebUiChoice choice) =>
        choice.Surface == WebUiSurface.Native ? WebUiStep.Open : WebUiStep.Authenticate;

    private void Finish()
    {
        Pending = null;
        Step = WebUiStep.Idle;
    }
}
