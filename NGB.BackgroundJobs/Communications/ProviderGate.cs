using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Persistence.Communications;

namespace NGB.BackgroundJobs.Communications;

internal sealed class ProviderGate(DeliveryOptions options, TimeProvider clock)
{
    private const int FailureThreshold = 3;

    private static readonly TimeSpan ProbeDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan RateWindow = TimeSpan.FromMinutes(1);

    private readonly Queue<long> _starts = new();
    private readonly Lock _lock = new();

    private int _failures;
    private long? _opened;
    private bool _authenticationRequired;
    private bool _probing;
    private long _lastSeen = clock.GetTimestamp();

    public TimeSpan Idle => clock.GetElapsedTime(Volatile.Read(ref _lastSeen));

    public void Heartbeat() => Volatile.Write(ref _lastSeen, clock.GetTimestamp());

    public ProviderGateState State
    {
        get
        {
            lock (_lock)
            {
                if (_authenticationRequired)
                    return ProviderGateState.AuthenticationRequired;

                if (_probing)
                    return ProviderGateState.HalfOpen;

                return _opened.HasValue ? ProviderGateState.Open : ProviderGateState.Closed;
            }
        }
    }

    public int Capacity(int requested)
    {
        lock (_lock)
        {
            if (_authenticationRequired || _probing)
                return 0;

            if (_opened.HasValue)
            {
                if (clock.GetElapsedTime(_opened.Value) < ProbeDelay)
                    return 0;

                requested = 1;
            }

            if (options.RateLimitPerMinute == 0)
                return requested;

            while (_starts.TryPeek(out var start) && clock.GetElapsedTime(start) >= RateWindow)
            {
                _starts.Dequeue();
            }

            return Math.Min(requested, options.RateLimitPerMinute - _starts.Count);
        }
    }

    public void Start()
    {
        lock (_lock)
        {
            _probing = _opened.HasValue;
            if (options.RateLimitPerMinute > 0)
                _starts.Enqueue(clock.GetTimestamp());
        }
    }

    public void Complete(DeliveryResult? result)
    {
        lock (_lock)
        {
            var probe = _probing;
            _probing = false;

            if (result?.ProviderOutcome == AttemptOutcome.AuthenticationRequired)
            {
                _authenticationRequired = true;
            }
            else if (result?.ProviderOutcome is AttemptOutcome.ProviderUnavailable or AttemptOutcome.Unknown)
            {
                if (++_failures >= FailureThreshold)
                    _opened = clock.GetTimestamp();
            }
            else if (result?.ProviderOutcome is AttemptOutcome.Accepted
                or AttemptOutcome.TemporaryFailure
                or AttemptOutcome.PermanentFailure && (probe || !_opened.HasValue))
            {
                _failures = 0;
                _opened = null;
            }
            else if (probe)
            {
                _opened = clock.GetTimestamp();
            }
        }
    }
}
