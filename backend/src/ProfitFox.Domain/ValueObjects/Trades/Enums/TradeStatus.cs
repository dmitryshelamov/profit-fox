namespace ProfitFox.Domain.ValueObjects.Trades.Enums;

/// <summary>
///     Whether a trade counts, or why it is left out.
/// </summary>
public enum TradeStatus
{
    Ok,

    /// <summary>
    ///     The horizon leaves the coverage of minute candles.
    /// </summary>
    Coverage,

    /// <summary>
    ///     No minute of the horizon had trades.
    /// </summary>
    NoTrade,

    /// <summary>
    ///     The horizon leaves the coverage of funding payments.
    /// </summary>
    Funding,

    /// <summary>
    ///     The entry order gave no trade plan: its time, stop or target is missing or not allowed (spec strategy-position
    ///     «Недопустимая заявка»).
    /// </summary>
    Plan,

    /// <summary>
    ///     The entry order of a share came on a candle of the end of trading (change add-moex-shares, spec trade-plan-outcome
    ///     «Заявка на свече конца торгов»): after it the market takes no entry that day.
    /// </summary>
    Session,

    /// <summary>
    ///     A short of a share without the flag «шорт разрешён» (spec trade-plan-outcome «Шорт по акции»).
    /// </summary>
    Short
}
