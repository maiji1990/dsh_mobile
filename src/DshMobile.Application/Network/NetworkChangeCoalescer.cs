namespace DshMobile.Application.Network;

/// <summary>
/// Collapses a burst of connectivity events into one probe (ADR-0040 decision 4, 1.5 s). It is pure: the caller owns
/// the timer, which keeps the debounce testable without an Android looper.
/// </summary>
public sealed class NetworkChangeCoalescer(TimeSpan debounce, TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _gate = new();
    private DateTimeOffset? _scheduledAt;

    /// <summary>1.5 s is the product value; tests use shorter windows.</summary>
    public static TimeSpan DefaultDebounce { get; } = TimeSpan.FromMilliseconds(1500);

    /// <summary>True when the caller should schedule the (single) probe; false while one is already pending.</summary>
    public bool Offer()
    {
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_scheduledAt is { } at && now - at < debounce)
            {
                return false;
            }
            _scheduledAt = now;
            return true;
        }
    }

    /// <summary>Clears the pending marker once the timer fired (the next change schedules again).</summary>
    public void Reset()
    {
        lock (_gate)
        {
            _scheduledAt = null;
        }
    }
}
