namespace DshMobile.Runtime.Hosting;

/// <summary>
/// One activity's explicit request to enter the local portal. HTTP readiness may precede
/// the first credential on stdout. Retain the tap during that gap, never the credential.
/// All calls are on the UI thread. No request is persisted across activities.
/// </summary>
public sealed class PortalEntryRequest(TimeProvider time)
{
    private long _waitingForProcess;
    private long _since;

    public bool Requested { get; private set; }

    public void Set(bool requested)
    {
        Requested = requested;
        _waitingForProcess = 0;
    }

    public void Reconcile(bool browserSelected, bool canOpen, bool starting, bool webHostReady, WebStatus web)
    {
        if (!Requested) return;
        if (!browserSelected || _waitingForProcess != 0 &&
            (web.Key.Process != _waitingForProcess || time.GetElapsedTime(_since) >= WebReadiness.TokenBudget))
        {
            Set(false);
            return;
        }

        if (canOpen)
        {
            _waitingForProcess = 0;
            return;
        }

        if (starting) return;
        if (webHostReady && web is { HttpAlive: true, Key.Process: > 0, Key.Credential: 0, Error: null })
        {
            if (_waitingForProcess == 0)
            {
                _waitingForProcess = web.Key.Process;
                _since = time.GetTimestamp();
            }
            return;
        }

        Set(false);
    }
}
