namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The main session of a trading day (change add-moex-shares, spec trading-calendar «Расписание основной сессии»): the
///     continuous trading from <see cref="Start" /> to <see cref="End" /> and the closing auction from <see cref="End" />
///     to <see cref="ClosingAuctionEnd" />, all in UTC. The minutes of the session are those opened in
///     [<see cref="Start" />, <see cref="ClosingAuctionEnd" />); the trading time of a duration runs only in
///     [<see cref="Start" />, <see cref="End" />).
/// </summary>
public sealed record MainSession
{
    public DateTimeOffset Start { get; }

    public DateTimeOffset End { get; }

    public DateTimeOffset ClosingAuctionEnd { get; }

    /// <exception cref="ArgumentException">The moments are not on minutes or not in order.</exception>
    public MainSession(DateTimeOffset start, DateTimeOffset end, DateTimeOffset closingAuctionEnd)
    {
        if (start.UtcTicks % TimeSpan.TicksPerMinute != 0 || end.UtcTicks % TimeSpan.TicksPerMinute != 0 || closingAuctionEnd.UtcTicks % TimeSpan.TicksPerMinute != 0)
        {
            throw new ArgumentException("The bounds of a session are on minutes.");
        }

        if (!(start < end && end <= closingAuctionEnd))
        {
            throw new ArgumentException($"The session {start:O}–{end:O}–{closingAuctionEnd:O} is not in order.");
        }

        Start = start.ToUniversalTime();
        End = end.ToUniversalTime();
        ClosingAuctionEnd = closingAuctionEnd.ToUniversalTime();
    }

    /// <summary>
    ///     The length of the continuous trading.
    /// </summary>
    public TimeSpan Trading => End - Start;
}
