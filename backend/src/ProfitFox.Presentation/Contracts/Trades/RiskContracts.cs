namespace ProfitFox.Presentation.Contracts.Trades;

/// <summary>
///     A level of the plan of the protection of the profit (change add-profit-protection): the move of the price from the
///     entry in percent, and the share of the position to sell there, a whole percent.
/// </summary>
public sealed record ProfitLevelRequest(decimal Trigger, decimal Share);

/// <summary>
///     A level of the plan as saved.
/// </summary>
public sealed record ProfitLevelResponse(decimal Trigger, decimal Share);

/// <summary>
///     The settings of the risk module (spec trade-risk «Настройки риска», «Сроки и попытки»): the default account and amount,
///     the leverage, the limits — empty ones are not set —, and the three numbers of time and attempts; with the moment of the
///     last save in milliseconds, empty before the first. Then the protection of the profit (change add-profit-protection,
///     design.md, decision 9): the switch, the trigger of the breakeven, the levels — empty when there are none —, the trigger
///     and the distance of the trailing stop, in percent; an empty part is not set.
/// </summary>
public sealed record TradeSettingsResponse(
    Guid? DefaultAccountId,
    decimal? DefaultAmount,
    int? Leverage,
    decimal? MaxAmount,
    int? MaxOpenTrades,
    decimal? MaxTotalAmount,
    decimal? MaxLossPercent,
    decimal? MaxDayLoss,
    int ExpiryMarginMinutes,
    int EntryWaitSeconds,
    int StopAttempts,
    long? SavedAt,
    bool ProfitProtection = false,
    decimal? BreakevenTrigger = null,
    IReadOnlyList<ProfitLevelResponse>? ProfitLevels = null,
    decimal? TrailingTrigger = null,
    decimal? TrailingDistance = null,
    decimal? FeePercent = null);

/// <summary>
///     The settings to save; an empty time or number of attempts is its default, an empty switch is off, an empty part of the
///     plan is not set. A refused level answers at the field <c>profitLevels</c>.
/// </summary>
public sealed record TradeSettingsRequest(
    Guid? DefaultAccountId,
    decimal? DefaultAmount,
    int? Leverage,
    decimal? MaxAmount,
    int? MaxOpenTrades,
    decimal? MaxTotalAmount,
    decimal? MaxLossPercent,
    decimal? MaxDayLoss,
    int? ExpiryMarginMinutes,
    int? EntryWaitSeconds,
    int? StopAttempts,
    bool? ProfitProtection = null,
    decimal? BreakevenTrigger = null,
    IReadOnlyList<ProfitLevelRequest>? ProfitLevels = null,
    decimal? TrailingTrigger = null,
    decimal? TrailingDistance = null,
    decimal? FeePercent = null);

/// <summary>
///     The emergency stop: when it went off, the loss and the limit — empty while entries are allowed —, the pairs of the trades
///     in «Ошибка» it does not close, and when the ban was last lifted; moments in milliseconds.
/// </summary>
public sealed record HaltResponse(long? HaltedAt, decimal? Loss, decimal? Limit, IReadOnlyList<string> NotClosed, long? LiftedAt);

/// <summary>
///     An account the trading Worker polls, and since when in milliseconds.
/// </summary>
public sealed record PolledAccountResponse(Guid Id, string Name, long Since);

/// <summary>
///     The state of the risk module (spec trade-risk «Раздел „Риск“», «Риск в „Сделках“»): whether the limits are set and those
///     that are not; the loss of the day — positive for a loss — with the sum of the outcomes and results it comes from, its
///     limit and the start of its count; the trades that hold their pairs and the sum of their amounts with their limits; the
///     emergency stop; whether a trading Worker works and which; the number of accounts, those on the stream and those polled;
///     the number of accounts of Bybit, the only ones an entry takes (change add-tinvest-accounts).
/// </summary>
public sealed record RiskStateResponse(
    bool LimitsSet,
    IReadOnlyList<string> Missing,
    decimal DayLoss,
    decimal DaySum,
    decimal? DayLimit,
    long DayFrom,
    int OpenTrades,
    int? MaxOpenTrades,
    decimal OpenAmount,
    decimal? MaxTotalAmount,
    HaltResponse Halt,
    bool TraderAlive,
    string? Trader,
    int Accounts,
    int Streamed,
    IReadOnlyList<PolledAccountResponse> Polled,
    int BybitAccounts = 0,
    string Exchange = "bybit",
    string Currency = "USDT",
    int ExchangeAccounts = 0,
    bool TradingEnabled = true,
    bool ShortsEnabled = true,
    bool? SessionOpen = null,
    long? Opens = null);

/// <summary>
///     The rate of the fee the broker names now in percent per side, the rate saved, whether they differ, and why there is
///     no rate (change take-moex-idea-trades, spec trade-risk «Подсказка ставки комиссии»).
/// </summary>
public sealed record FeeProbeResponse(decimal? Percent, decimal? Saved, bool Differs, string? Problem);
