using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     Where an entry order of a strategy becomes a trade (change add-moex-shares, design.md, decisions 4 and 5): the trading
///     time of the exchange, which ends the horizon of a trade, and whether a short of the instrument is allowed. An order on
///     a candle of the end of trading is refused <see cref="TradeStatus.Session" />, a short that is not allowed
///     <see cref="TradeStatus.Short" /> — in a backtest, in the preview and for a random entry alike. A pair of Bybit trades
///     round the clock and may be shorted: <see cref="Bybit" />.
/// </summary>
public sealed record TradeVenue(TradingCalendar Calendar, bool ShortAllowed = true)
{
    public static readonly TradeVenue Bybit = new TradeVenue(TradingCalendar.Always);

    /// <summary>
    ///     The refusal of an entry at <paramref name="moment" /> — the close of its candle — on <paramref name="side" />, or
    ///     null when it may become a trade.
    /// </summary>
    public TradeStatus? Refusal(DateTimeOffset moment, EntrySide side)
    {
        if (Calendar.EndsTrading(moment))
        {
            return TradeStatus.Session;
        }

        return side == EntrySide.Short && !ShortAllowed ? TradeStatus.Short : null;
    }

    /// <summary>
    ///     The end of a time of <paramref name="after" /> from <paramref name="moment" /> in the trading time; null through a
    ///     day the calendar does not know.
    /// </summary>
    public DateTimeOffset? End(DateTimeOffset moment, TimeSpan after)
    {
        return Calendar.Add(moment, after);
    }

    /// <summary>
    ///     How far the minutes of such a trade may be read: the end of its time, and for a share the end of the session of
    ///     that end — a share that met no trade before the end of its time leaves at the first trade after it in that session
    ///     (second round of add-moex-shares, finding 8). Null through a day the calendar does not know.
    /// </summary>
    public DateTimeOffset? PathEnd(DateTimeOffset moment, TimeSpan after)
    {
        if (End(moment, after) is not { } end)
        {
            return null;
        }

        return !Calendar.AlwaysOpen && Calendar.SessionOf(TradingCalendar.DayOf(end)) is { } session && session.ClosingAuctionEnd > end ? session.ClosingAuctionEnd : end;
    }
}
