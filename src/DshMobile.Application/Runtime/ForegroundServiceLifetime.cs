namespace DshMobile.Application.Runtime;

/// <summary>
/// One process-wide runtime owns the service. A stop requested before Android has delivered
/// the start must wait for promotion, even if starting the guest failed synchronously.
/// </summary>
public sealed class ForegroundServiceLifetime
{
    private enum Phase { Idle, Starting, StopAfterPromotion, Running }

    private readonly Lock _gate = new();
    private Phase _phase;

    // Serialize the platform calls with transitions. None of these callbacks waits for OnStartCommand.
    public void Acquire(Action dispatchStart)
    {
        ArgumentNullException.ThrowIfNull(dispatchStart);
        lock (_gate)
        {
            // A retry can reuse the outstanding start and cancel its deferred stop.
            if (_phase is not (Phase.Starting or Phase.StopAfterPromotion))
                dispatchStart(); // A denied start leaves the previous state intact.
            _phase = Phase.Starting;
        }
    }

    public void Release(Action stop)
    {
        ArgumentNullException.ThrowIfNull(stop);
        lock (_gate)
        {
            if (_phase == Phase.Starting)
                _phase = Phase.StopAfterPromotion;
            else if (_phase == Phase.Running)
            {
                stop();
                _phase = Phase.Idle;
            }
        }
    }

    /// <summary>Called only after StartForeground succeeds. Stop just the delivered start ID.</summary>
    public void Promoted(Action stopSelf)
    {
        ArgumentNullException.ThrowIfNull(stopSelf);
        lock (_gate)
        {
            if (_phase is Phase.StopAfterPromotion or Phase.Idle)
            {
                stopSelf();
                _phase = Phase.Idle;
            }
            else
                _phase = Phase.Running;
        }
    }
}
