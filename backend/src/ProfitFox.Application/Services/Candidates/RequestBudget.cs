namespace ProfitFox.Application.Services.Candidates;

/// <summary>
///     The shared budget of the public requests of the pilot (change add-idea-candidate-shadow, design.md, decision 2): a
///     bucket of <c>perMinute</c> requests refilled evenly, and a pause of every request after a refusal for the limit of the
///     exchange. Safe for the requests that go at once.
/// </summary>
public sealed class RequestBudget(int perMinute, TimeProvider time)
{
    private readonly Lock _gate = new Lock();
    private double _tokens = perMinute;
    private DateTimeOffset _filled = time.GetUtcNow();
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;

    /// <summary>
    ///     How many requests were taken.
    /// </summary>
    public int Taken { get; private set; }

    /// <summary>
    ///     Takes a request; false while the budget is spent or paused.
    /// </summary>
    public bool TryTake()
    {
        lock (_gate)
        {
            DateTimeOffset now = time.GetUtcNow();
            if (now < _pausedUntil)
            {
                return false;
            }

            _tokens = Math.Min(perMinute, _tokens + (now - _filled).TotalMinutes * perMinute);
            _filled = now;
            if (_tokens < 1)
            {
                return false;
            }

            _tokens -= 1;
            Taken++;
            return true;
        }
    }

    /// <summary>
    ///     No request for <paramref name="pause" />: the exchange refused for its limit.
    /// </summary>
    public void Pause(TimeSpan pause)
    {
        lock (_gate)
        {
            DateTimeOffset until = time.GetUtcNow() + pause;
            if (until > _pausedUntil)
            {
                _pausedUntil = until;
            }
        }
    }
}
