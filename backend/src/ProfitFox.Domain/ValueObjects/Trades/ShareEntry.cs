using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     What the entry into an idea of a share reads besides the input of Bybit (change take-moex-idea-trades, design.md,
///     decisions 3, 4 and 17): the terms of the share from the catalog — null when the catalog has no such share —, the
///     calendar of the trading time, the switches of the server, and the words of the broker: whether the share takes
///     market orders now, the margin trading of the account, how many lots it would sell short, the free roubles, the shares
///     of the account not of a trade of the bench, and why a read was put off by the limiter. A word not read is null.
/// </summary>
public sealed record ShareEntry(
    ShareTerms? Terms,
    TradingCalendar Calendar,
    bool TradingEnabled,
    bool ShortsEnabled,
    bool? BrokerOpen = null,
    bool? Margin = null,
    long? ShortLots = null,
    decimal? Free = null,
    bool Recounting = false,
    decimal Foreign = 0m,
    string? Paused = null);
