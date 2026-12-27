namespace DshMobile.Runtime.Hosting;

// Ephemeral evidence only. No URL, token, cookie or browser state belongs in the runtime journal.
public readonly record struct WebGeneration(long Process, long Credential);
public readonly record struct WebStatus(WebGeneration Key, bool HttpAlive, bool CanIssue,
    bool Authenticated, bool Interactive, bool Observer, string? Error)
{
    // Holding an existing document never grants permission to request, upload or navigate.
    public WebPageState PageState(WebGeneration mounted, bool landed)
    {
        if (Key.Process == 0 || Key.Process != mounted.Process) return WebPageState.Process;
        if (Key.Credential == 0 || Key.Credential != mounted.Credential) return WebPageState.Credential;
        if (CanIssue) return WebPageState.Current;
        return landed ? WebPageState.Hold : WebPageState.Unavailable;
    }
}

public enum WebPageState { Current, Hold, Unavailable, Process, Credential }

internal sealed class WebReadiness(TimeProvider time, Func<long>? nextProcess = null)
{
    internal static readonly TimeSpan TokenBudget = TimeSpan.FromSeconds(15);
    private readonly Lock _sync = new();
    private WebGeneration _key;
    private long _next;
    private long? _waitingSince;
    private bool _http, _usable, _authenticated, _interactive, _observer;
    private WebGeneration? _observing;
    private long _retryFrom;
    private int _failures;

    public long Begin()
    {
        lock (_sync)
        {
            var process = nextProcess?.Invoke() ?? ++_next;
            Reset(new WebGeneration(process, 0));
            _http = _usable = false;
            return process;
        }
    }

    public void End()
    {
        lock (_sync)
        {
            Reset(default);
            _http = _usable = false;
        }
    }

    public void Rotate(long process)
    {
        lock (_sync)
        {
            if (process == 0 || process != _key.Process) return;
            Reset(new WebGeneration(process, _key.Credential + 1));
        }
    }

    private void Reset(WebGeneration key)
    {
        _key = key;
        _waitingSince = null;
        _authenticated = _interactive = _observer = false;
        _failures = 0;
        _observing = null;
    }

    public void Health(long process, bool alive, int? status)
    {
        lock (_sync)
        {
            if (process == 0 || process != _key.Process) return;
            if (!alive)
            {
                End();
                return;
            }
            _http = status is >= 200 and <= 599;
            _usable = status is 401 or (>= 200 and < 300);
            if (_http && _key.Credential == 0) _waitingSince ??= time.GetTimestamp();
            if (!_usable) _interactive = _authenticated = false;
        }
    }

    private bool CanIssue => _usable && _key.Credential > 0;

    public WebStatus Read()
    {
        lock (_sync)
        {
            var error = _waitingSince is { } start && time.GetElapsedTime(start) >= TokenBudget
                ? "WEB_TOKEN_TIMEOUT" : _failures > 0 ? "WEB_OBSERVER_OFFLINE" : null;
            return new WebStatus(_key, _http, CanIssue, _authenticated, _interactive, _observer, error);
        }
    }

    // Authentication and interaction are separate acknowledgements by the portal and its container.
    public bool Page(WebGeneration key, bool interactive)
    {
        lock (_sync)
        {
            if (key != _key || !CanIssue || (interactive && !_authenticated)) return false;
            _authenticated = true;
            _interactive |= interactive;
            return true;
        }
    }

    // Called from the health loop. No network or user callback runs under _sync.
    public async Task ObserveAsync(Func<CancellationToken, Task<DshHostResult>> observe, CancellationToken ct)
    {
        WebGeneration key;
        lock (_sync)
        {
            if (!CanIssue || _observer || _observing.HasValue || ct.IsCancellationRequested) return;
            if (_failures > 0 && time.GetElapsedTime(_retryFrom) < TimeSpan.FromSeconds(1 << _failures)) return;
            key = _key;
            _observing = key;
        }

        var ok = false;
        try
        {
            using var deadline = new CancellationTokenSource(TokenBudget, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            ok = (await observe(linked.Token).WaitAsync(linked.Token).ConfigureAwait(false)).Ok;
        }
        catch (Exception)
        {
            // Optional observer failures never control the lifetime of the server. Do not log payloads.
        }
        lock (_sync)
        {
            if (_key != key) return;
            _observing = null;
            if (ct.IsCancellationRequested) return;
            _observer = ok;
            _failures = ok ? 0 : Math.Min(5, _failures + 1);
            _retryFrom = time.GetTimestamp();
        }
    }
}
