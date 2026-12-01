using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     The broker T-Invest for the trades on the shares (change take-moex-idea-trades, design.md, decisions 1, 4–8, 14–16,
///     18 and 21). Every call goes with the deadline <c>TInvest:CallTimeout</c> and through the limiter of the requests: a
///     call over its budget throws <see cref="ExchangePausedException" /> at once and does not wait. A token the broker does
///     not take throws <see cref="ExchangeKeyRejectedException" />, a broker that does not answer
///     <see cref="ExchangeUnavailableException" />; the reads throw <see cref="ExchangeException" /> with the code for any
///     other refusal. The quantities of the bench are in shares, those of the broker in lots: the adapter turns one into the
///     other by the source (design.md, decision 1). The messages name a share by its <c>uid</c>.
/// </summary>
public interface IShareBroker
{
    /// <summary>
    ///     The last price of the share at the broker now; null when the broker has none.
    /// </summary>
    Task<decimal?> LastPriceAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken);

    /// <summary>
    ///     The word of the broker on the trading of the share now (design.md, decision 3), kept 5 seconds per share.
    /// </summary>
    Task<ShareTradingStatus> TradingStatusAsync(ExchangeCredentials credentials, string uid, CancellationToken cancellationToken);

    /// <summary>
    ///     The securities of the account: one position per share held, its size in shares <c>balance + blocked</c>, its side
    ///     by the sign of the balance, <see cref="ExchangePosition.OneWay" /> true, no stop and no target — the stop orders are
    ///     read by <see cref="StopOrdersAsync" />.
    /// </summary>
    Task<IReadOnlyList<ExchangePosition>> PositionsAsync(ExchangeCredentials credentials, CancellationToken cancellationToken);

    /// <summary>
    ///     How many lots the broker would sell short on the margin credit of the account at <paramref name="price" />
    ///     (<c>GetMaxLots</c>, <c>sell_margin_limits.sell_max_lots</c>).
    /// </summary>
    Task<long> MaxShortLotsAsync(ExchangeCredentials credentials, string uid, decimal price, CancellationToken cancellationToken);

    /// <summary>
    ///     Places a market order (design.md, decision 4). Accepted carries the number of the order of the broker; a request
    ///     the broker took before is <see cref="ExchangeAnswerKind.Duplicate" />. An outcome not known — no answer before the
    ///     deadline, <c>UNAVAILABLE</c>, <c>INTERNAL</c>, <c>ABORTED</c> — is <see cref="ExchangeAnswerKind.Temporary" />
    ///     with the code <see cref="ShareBrokerCodes.Unknown" />; <c>30098</c> and <c>30099</c> are Temporary with their
    ///     code; a refusal with the decision of the broker is <see cref="ExchangeAnswerKind.Refused" /> with its code and the
    ///     phrase of the bench (design.md, decision 14).
    /// </summary>
    Task<ExchangeAnswer> PostOrderAsync(ExchangeCredentials credentials, BrokerOrder order, CancellationToken cancellationToken);

    /// <summary>
    ///     The state of an order by the key of its request; null when the broker answers «not found» (<c>50005</c>), which
    ///     proves nothing alone (design.md, decision 16). The fills come from the stages of the order and are in shares.
    /// </summary>
    Task<BrokerOrderState?> OrderStateAsync(ExchangeCredentials credentials, Guid requestId, decimal lot, CancellationToken cancellationToken);

    /// <summary>
    ///     The stop orders of the account: active ones, or the executed ones with the number of the exchange order each placed.
    /// </summary>
    Task<IReadOnlyList<BrokerStopOrder>> StopOrdersAsync(ExchangeCredentials credentials, bool executed, CancellationToken cancellationToken);

    /// <summary>
    ///     Places a stop order «good till cancel» that executes by the market (design.md, decision 5). Accepted carries the
    ///     number of the stop order; the kinds of the answer are those of <see cref="PostOrderAsync" />, except a repeat of the
    ///     key: the broker has no read of a stop order by it, so it is <see cref="ExchangeAnswerKind.Temporary" /> with the
    ///     code <see cref="ShareBrokerCodes.Duplicate" />, and the caller finds the stop order among the active ones.
    /// </summary>
    Task<ExchangeAnswer> PostStopOrderAsync(ExchangeCredentials credentials, BrokerStopOrderRequest order, CancellationToken cancellationToken);

    /// <summary>
    ///     Cancels a stop order (design.md, decision 6). A stop order the broker no longer holds active — cancelled or executed,
    ///     told by <see cref="StopOrdersAsync" /> rather than by a code — is <see cref="ExchangeAnswerKind.Unchanged" />.
    /// </summary>
    Task<ExchangeAnswer> CancelStopOrderAsync(ExchangeCredentials credentials, string stopOrderId, CancellationToken cancellationToken);

    /// <summary>
    ///     The operations of the account from <paramref name="from" />, of one share or of all (design.md, decisions 8 and
    ///     16): the buys and the sells with their trades and fees, the forced closes and the charges for the carry.
    /// </summary>
    Task<IReadOnlyList<BrokerOperation>> OperationsAsync(ExchangeCredentials credentials, string? uid, DateTimeOffset from, CancellationToken cancellationToken);

    /// <summary>
    ///     The rate of the fee the broker names now for a buy of at least 100 000 ₽ of a liquid share, a fraction of the value,
    ///     without placing anything (design.md, decision 18); null when the broker named none.
    /// </summary>
    Task<decimal?> FeeRateAsync(ExchangeCredentials credentials, string uid, decimal price, decimal lot, CancellationToken cancellationToken);
}

/// <summary>
///     The streams of an account of T-Invest (change take-moex-idea-trades, design.md, decision 11): <c>OrderStateStream</c>
///     and <c>PositionsStream</c> with its first snapshot, the ping of 30 seconds set at each, the token read anew at each
///     opening, a stream silent for 90 seconds or ended taken as lost and opened again after 1, 2, 5, 10, then every 30
///     seconds. The messages are those of <see cref="IShareBroker" />: <see cref="ExchangeOrderUpdate" />,
///     <see cref="ExchangeFill" /> in shares, <see cref="ExchangePosition" /> and <see cref="ExchangeFeeUpdate" />; the key
///     of the request of an order of the bench is in <c>OrderLinkId</c> as the text of its <see cref="Guid" />.
/// </summary>
public interface IShareBrokerStream
{
    Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, Action<ExchangeMessage> onMessage, Action<ExchangeStreamState> onState, CancellationToken cancellationToken);
}

/// <summary>
///     The stream of the last prices of the shares (change take-moex-idea-trades, design.md, decision 11): opened by the token
///     of an account that holds trades now — asked anew at each opening —, the tickers name the
///     share by its <c>uid</c> and carry the last price.
/// </summary>
public interface ISharePriceStream
{
    Task<IExchangeSubscription> OpenAsync(Func<CancellationToken, Task<ExchangeCredentials?>> credentials, IReadOnlyCollection<string> uids, Action<ExchangeTicker> onTicker, Action<ExchangeStreamState> onState, CancellationToken cancellationToken);
}

/// <summary>
///     The word of the broker on the trading of a share (<c>GetTradingStatus</c>).
/// </summary>
/// <param name="Normal">The status is <c>NORMAL_TRADING</c>.</param>
/// <param name="ApiTrade">Orders by the API are taken.</param>
/// <param name="MarketOrders">Market orders are taken.</param>
public sealed record ShareTradingStatus(bool Normal, bool ApiTrade, bool MarketOrders)
{
    /// <summary>
    ///     Whether a market order of the bench may go now.
    /// </summary>
    public bool Open => Normal && ApiTrade && MarketOrders;
}

/// <summary>
///     A market order to the broker: <paramref name="Lots" /> whole lots of the share, the key of the request written before
///     the send, and the consent to an uncovered position only for a short (design.md, decision 4).
/// </summary>
public sealed record BrokerOrder(string Uid, TradeSide Side, long Lots, Guid RequestId, bool ConfirmMargin);

/// <summary>
///     The state of an order of the broker: the update of the bench, its fills from the stages in shares, the fee of the
///     whole order so far — zero until it comes — and whether the broker marked the order as its forced close.
/// </summary>
public sealed record BrokerOrderState(ExchangeOrderUpdate Update, IReadOnlyList<ExchangeFill> Fills, decimal Commission, bool MarginCall);

/// <summary>
///     The kind of a stop order of the broker.
/// </summary>
public enum BrokerStopKind
{
    StopLoss,
    TakeProfit,
    Other
}

/// <summary>
///     The state of a stop order of the broker.
/// </summary>
public enum BrokerStopState
{
    Active,
    Executed,
    Cancelled,
    Other
}

/// <summary>
///     A stop order of the account: its number, the share, its kind, the side of its exchange order, its lots and price, its
///     state and, once executed, the number of the exchange order it placed.
/// </summary>
public sealed record BrokerStopOrder(
    string StopOrderId,
    string Uid,
    BrokerStopKind Kind,
    TradeSide Side,
    long Lots,
    decimal StopPrice,
    BrokerStopState State,
    string? ExchangeOrderId,
    DateTimeOffset CreatedAt);

/// <summary>
///     A stop order «good till cancel» that executes by the market: the key of its request, the side that closes the trade,
///     its lots, its price on the step of the share, and the consent to an uncovered position (false for the sell of a long).
/// </summary>
public sealed record BrokerStopOrderRequest(string Uid, BrokerStopKind Kind, TradeSide Side, long Lots, decimal StopPrice, Guid RequestId, bool ConfirmMargin);

/// <summary>
///     The kind of an operation of the account.
/// </summary>
public enum BrokerOperationKind
{
    Buy,
    Sell,
    MarginCallBuy,
    MarginCallSell,
    CarryFee,
    Other
}

/// <summary>
///     An operation of the account: its id, the share, its kind, its price and quantity in shares, its fee — null when the
///     operation names none — the moment, the number of the order and the ids of the trades it carries.
/// </summary>
public sealed record BrokerOperation(
    string Id,
    string? Uid,
    BrokerOperationKind Kind,
    decimal Price,
    decimal Quantity,
    decimal Payment,
    decimal? Fee,
    DateTimeOffset Time,
    string? OrderId,
    IReadOnlyList<string> TradeIds);

/// <summary>
///     The codes of the answers of the broker the bench decides by (design.md, decision 14).
/// </summary>
public static class ShareBrokerCodes
{
    /// <summary>
    ///     The outcome of a call is not known: no answer before the deadline, or the broker did not finish it.
    /// </summary>
    public const string Unknown = "unknown";

    public const string Duplicate = "30057";

    public const string SessionClosed = "30098";

    public const string OutOfBand = "30099";

    public const string NotFound = "50005";
}
