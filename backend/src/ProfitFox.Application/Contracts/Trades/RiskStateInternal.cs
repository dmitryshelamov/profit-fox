using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Contracts.Trades;

/// <summary>
///     An account the trading Worker polls instead of streaming, and since when (spec idea-trades «Связь с биржей на экране»).
/// </summary>
public sealed record PolledAccountInternal(Guid Id, string Name, DateTimeOffset Since);

/// <summary>
///     The state of the risk module (change take-idea-trades, design.md, decision 13; spec trade-risk «Раздел „Риск“»): the
///     settings, the limits not set, the loss of the day since its start, the trades that hold their pairs and the sum of their
///     amounts, the emergency stop with the symbols of the trades in «Ошибка» it does not close, whether a trading Worker works
///     and which, the number of accounts, those on the stream and those polled, and the number of accounts of Bybit — the only
///     ones an entry takes (change add-tinvest-accounts, design.md, decision 4).
/// </summary>
public sealed record RiskStateInternal(
    TradeSettings Settings,
    IReadOnlyList<string> Missing,
    DayLoss Day,
    int OpenTrades,
    decimal OpenAmount,
    TradeHalt Halt,
    IReadOnlyList<string> NotClosed,
    bool TraderAlive,
    string? Trader,
    int Accounts,
    int Streamed,
    IReadOnlyList<PolledAccountInternal> Polled,
    int BybitAccounts = 0)
{
    /// <summary>
    ///     The exchange of the set (change take-moex-idea-trades, design.md, decision 9).
    /// </summary>
    public Exchange Exchange { get; init; } = Exchange.Bybit;

    /// <summary>
    ///     The accounts of the exchange of the set.
    /// </summary>
    public int ExchangeAccounts { get; init; }

    /// <summary>
    ///     The switches of the server for the trades on the shares; both true on Bybit, where there are none.
    /// </summary>
    public bool TradingEnabled { get; init; } = true;

    public bool ShortsEnabled { get; init; } = true;

    /// <summary>
    ///     Whether the continuous trading of the main session goes now by the calendar of the bench, and when it opens next
    ///     (change take-moex-idea-trades, spec idea-trades «Кнопка „Войти“ у идеи акции»); null on Bybit and while the
    ///     calendar is not read.
    /// </summary>
    public bool? SessionOpen { get; init; }

    public DateTimeOffset? Opens { get; init; }
}
