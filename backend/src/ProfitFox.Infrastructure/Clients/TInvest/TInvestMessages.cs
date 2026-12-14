using Google.Protobuf.WellKnownTypes;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

using Tinkoff.InvestApi.V1;

using StreamOrderState = Tinkoff.InvestApi.V1.OrderStateStreamResponse.Types.OrderState;

namespace ProfitFox.Infrastructure.Clients.TInvest;

/// <summary>
///     The messages of T-Invest as those of the ports (change take-moex-idea-trades, design.md, decisions 1 and 7): the
///     update of an order, its fills in shares with the key <c>ti:{order_id}:{trade_id}</c>, the position by the sign of the
///     balance. One translation per kind serves the stream and the read, and a message that does not translate throws, so the
///     stream tells the caller to read the account by a request.
/// </summary>
internal static class TInvestMessages
{
    /// <summary>
    ///     The key of a fill of the bench: the number of the order of the broker and the number of the trade.
    /// </summary>
    public static string ExecId(string orderId, string tradeId)
    {
        return $"ti:{orderId}:{tradeId}";
    }

    /// <summary>
    ///     The securities as the positions of the port: one for a share held, its size <c>balance + blocked</c> in shares — an
    ///     active sell blocks the shares, and by <c>balance</c> alone it would look like a part sold by hand —, its side by the
    ///     sign of that size. The securities that are no share are not told. An empty one is not told by a read, which lists the
    ///     shares held, and is told as <see cref="ExchangePosition.Empty" /> by the stream, which names the share that changed:
    ///     that is how the bench hears a position closed.
    /// </summary>
    public static IEnumerable<ExchangePosition> Positions(IEnumerable<PositionsSecurities> securities, bool includeEmpty)
    {
        foreach (PositionsSecurities security in securities)
        {
            if (string.IsNullOrEmpty(security.InstrumentUid) || security.InstrumentType is { Length: > 0 } type && !string.Equals(type, "share", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            long size = security.Balance + security.Blocked;
            if (size == 0)
            {
                if (includeEmpty)
                {
                    yield return ExchangePosition.Empty(security.InstrumentUid);
                }

                continue;
            }

            yield return new ExchangePosition(security.InstrumentUid, size > 0 ? TradeSide.Long : TradeSide.Short, Math.Abs(size), null, null, null, 1m, true, null, null);
        }
    }

    /// <summary>
    ///     The state of an order of <c>OrderStateStream</c>: the update, then the fills of its trades — in shares as they come —,
    ///     the key of the request of the order as its text, the fills of an order marked as the forced close typed as such.
    /// </summary>
    /// <exception cref="ExchangeException">The message cannot be told: no share, no side, no lot or no status.</exception>
    public static IReadOnlyList<ExchangeMessage> Order(StreamOrderState order)
    {
        if (string.IsNullOrEmpty(order.InstrumentUid) || order.LotSize <= 0 || order.Direction == OrderDirection.Unspecified || string.IsNullOrEmpty(order.OrderId))
        {
            throw new ExchangeException("Т-Инвест прислал заявку без акции, стороны, лота или номера") { Exchange = Exchange.TInvest };
        }

        string? requestId = order.HasOrderRequestId && order.OrderRequestId.Length > 0 ? RequestKey(order.OrderRequestId) : null;
        TradeSide side = Side(order.Direction);
        bool marginCall = order.HasMarker && order.Marker == OrderStateStreamResponse.Types.MarkerType.MarkerMargin;
        var messages = new List<ExchangeMessage>
        {
            new ExchangeOrderUpdate(
                order.InstrumentUid,
                requestId,
                order.OrderId,
                State(order.ExecutionReportStatus),
                TInvestUnits.SharesOfLotsExecuted(order.LotsExecuted, order.LotSize),
                Cause(order))
        };
        foreach (OrderTrade trade in order.Trades)
        {
            messages.Add(new ExchangeFill(
                ExecId(order.OrderId, trade.TradeId),
                order.InstrumentUid,
                requestId,
                side,
                TInvestUnits.Of(trade.Price),
                TInvestUnits.SharesOfStreamTrade(trade.Quantity),
                0m,
                marginCall ? ExchangeFillType.MarginCall : ExchangeFillType.Trade,
                ExchangeStopType.None,
                Time(trade.DateTime) ?? Time(order.CreatedAt) ?? DateTimeOffset.UtcNow));
        }

        return messages;
    }

    /// <summary>
    ///     The state of an order of <c>GetOrderState</c>.
    /// </summary>
    /// <exception cref="ExchangeException">The answer names no share, side or status.</exception>
    public static ExchangeOrderUpdate Update(Guid requestId, OrderState state, decimal lot)
    {
        if (string.IsNullOrEmpty(state.InstrumentUid) || string.IsNullOrEmpty(state.OrderId))
        {
            throw new ExchangeException("Т-Инвест прислал состояние заявки без акции или номера") { Exchange = Exchange.TInvest };
        }

        return new ExchangeOrderUpdate(
            state.InstrumentUid,
            requestId.ToString(),
            state.OrderId,
            State(state.ExecutionReportStatus),
            TInvestUnits.SharesOfLotsExecuted(state.LotsExecuted, lot),
            state.ExecutionReportStatus == OrderExecutionReportStatus.ExecutionReportStatusRejected ? "брокер отклонил заявку" : null);
    }

    /// <summary>
    ///     The fills of the stages of <c>GetOrderState</c>: the quantity of a stage is in lots.
    /// </summary>
    public static IReadOnlyList<ExchangeFill> Fills(Guid requestId, OrderState state, decimal lot, bool marginCall)
    {
        return
        [
            .. state.Stages.Select(stage => new ExchangeFill(
                ExecId(state.OrderId, stage.TradeId),
                state.InstrumentUid,
                requestId.ToString(),
                Side(state.Direction),
                TInvestUnits.Of(stage.Price),
                TInvestUnits.SharesOfStage(stage.Quantity, lot),
                0m,
                marginCall ? ExchangeFillType.MarginCall : ExchangeFillType.Trade,
                ExchangeStopType.None,
                Time(stage.ExecutionTime) ?? Time(state.OrderDate) ?? DateTimeOffset.UtcNow))
        ];
    }

    /// <summary>
    ///     The side of the order that goes to the broker: a buy is <see cref="TradeSide.Long" />, a sell
    ///     <see cref="TradeSide.Short" />, as the fills of Bybit tell the side of their order.
    /// </summary>
    public static TradeSide Side(OrderDirection direction)
    {
        return direction switch
        {
            OrderDirection.Buy => TradeSide.Long,
            OrderDirection.Sell => TradeSide.Short,
            _ => throw new ExchangeException("Т-Инвест прислал заявку без стороны") { Exchange = Exchange.TInvest }
        };
    }

    public static ExchangeOrderState State(OrderExecutionReportStatus status)
    {
        return status switch
        {
            OrderExecutionReportStatus.ExecutionReportStatusNew => ExchangeOrderState.New,
            OrderExecutionReportStatus.ExecutionReportStatusPartiallyfill => ExchangeOrderState.PartiallyFilled,
            OrderExecutionReportStatus.ExecutionReportStatusFill => ExchangeOrderState.Filled,
            OrderExecutionReportStatus.ExecutionReportStatusRejected => ExchangeOrderState.Rejected,
            OrderExecutionReportStatus.ExecutionReportStatusCancelled => ExchangeOrderState.Cancelled,
            _ => throw new ExchangeException("Т-Инвест прислал заявку без состояния") { Exchange = Exchange.TInvest }
        };
    }

    /// <summary>
    ///     The text of the key of a request as the bench wrote it: the canonical text of its <see cref="Guid" />, whatever
    ///     case or braces the broker returned it in.
    /// </summary>
    public static string RequestKey(string requestId)
    {
        return Guid.TryParse(requestId, out Guid guid) ? guid.ToString() : requestId;
    }

    public static DateTimeOffset? Time(Timestamp? timestamp)
    {
        return timestamp is null || timestamp.Seconds == 0 && timestamp.Nanos == 0 ? null : timestamp.ToDateTimeOffset();
    }

    // Why a rejected or cancelled order of the stream was: the cause of the broker as a word of the bench.
    private static string? Cause(StreamOrderState order)
    {
        if (!order.HasStatusInfo)
        {
            return null;
        }

        return order.StatusInfo switch
        {
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseCancelledByExchange => "отменена биржей",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseCancelledNotEnoughPosition => "не хватает бумаг",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseCancelledByClientBlock => "отменена блокировкой клиента",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseRejectedByBroker => "отклонена брокером",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseRejectedByExchange => "отклонена биржей",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseCancelledByBroker => "отменена брокером",
            OrderStateStreamResponse.Types.StatusCauseInfo.CauseCancelledByClient => "отменена клиентом",
            _ => null
        };
    }
}
