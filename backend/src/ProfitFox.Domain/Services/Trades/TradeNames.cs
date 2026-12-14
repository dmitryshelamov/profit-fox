using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.ValueObjects.Trades.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     The words of the states, reasons, sources and kinds of a trade (change take-idea-trades), as the store keeps them and
///     the API sends them.
/// </summary>
public static class TradeNames
{
    public static string Of(TradeSide side)
    {
        return side == TradeSide.Long ? "long" : "short";
    }

    public static TradeSide Side(string name)
    {
        return name switch
        {
            "long" => TradeSide.Long,
            "short" => TradeSide.Short,
            _ => throw new InvalidOperationException($"{name} is not a side.")
        };
    }

    public static string Of(TradeState state)
    {
        return state switch
        {
            TradeState.Pending => "pending",
            TradeState.Open => "open",
            TradeState.Closing => "closing",
            TradeState.Closed => "closed",
            TradeState.Cancelled => "cancelled",
            _ => "error"
        };
    }

    public static TradeState State(string name)
    {
        foreach (TradeState state in Enum.GetValues<TradeState>())
        {
            if (Of(state) == name)
            {
                return state;
            }
        }

        throw new InvalidOperationException($"{name} is not a state of a trade.");
    }

    public static string Of(TradeCloseReason reason)
    {
        return reason switch
        {
            TradeCloseReason.Target => "target",
            TradeCloseReason.Stop => "stop",
            TradeCloseReason.Time => "time",
            TradeCloseReason.Manual => "manual",
            TradeCloseReason.Halt => "halt",
            TradeCloseReason.NoStop => "no-stop",
            TradeCloseReason.Liquidation => "liquidation",
            TradeCloseReason.Adl => "adl",
            TradeCloseReason.Breakeven => "breakeven",
            TradeCloseReason.Trailing => "trailing",
            TradeCloseReason.Milestone => "milestone",
            TradeCloseReason.LossLimit => "lossLimit",
            TradeCloseReason.MarginCall => "marginCall",
            _ => "exchange"
        };
    }

    public static TradeCloseReason? Reason(string? name)
    {
        if (name is null)
        {
            return null;
        }

        foreach (TradeCloseReason reason in Enum.GetValues<TradeCloseReason>())
        {
            if (Of(reason) == name)
            {
                return reason;
            }
        }

        throw new InvalidOperationException($"{name} is not a reason of a close.");
    }

    /// <summary>
    ///     The source of a stop: <c>idea</c>, <c>limit</c> or <c>hand</c> (change hand-stop-over-loss-limit, design.md,
    ///     decision 1).
    /// </summary>
    public static string Of(StopSource source)
    {
        return source switch
        {
            StopSource.Idea => "idea",
            StopSource.Limit => "limit",
            StopSource.Hand => "hand",
            _ => throw new InvalidOperationException($"{source} is not a source of a stop.")
        };
    }

    /// <exception cref="InvalidOperationException">The word is no source of a stop.</exception>
    public static StopSource Source(string name)
    {
        return name switch
        {
            "idea" => StopSource.Idea,
            "limit" => StopSource.Limit,
            "hand" => StopSource.Hand,
            _ => throw new InvalidOperationException($"{name} is not a source of a stop.")
        };
    }

    public static string Of(TradeOrderPurpose purpose)
    {
        return purpose switch
        {
            TradeOrderPurpose.Entry => "entry",
            TradeOrderPurpose.Milestone => "milestone",
            TradeOrderPurpose.Stop => "stop",
            TradeOrderPurpose.Target => "target",
            TradeOrderPurpose.Add => "add",
            _ => "close"
        };
    }

    public static TradeOrderPurpose Purpose(string name)
    {
        return name switch
        {
            "entry" => TradeOrderPurpose.Entry,
            "milestone" => TradeOrderPurpose.Milestone,
            "stop" => TradeOrderPurpose.Stop,
            "add" => TradeOrderPurpose.Add,
            "target" => TradeOrderPurpose.Target,
            _ => TradeOrderPurpose.Close
        };
    }

    /// <summary>
    ///     The trailing stop of a trade (change add-profit-protection): null for none, <c>placed</c>, <c>refused</c>, and
    ///     <c>clearing</c> while the exchange still holds one the owner took away (change edit-trade-stop-and-plan).
    /// </summary>
    public static string? Of(TrailingState state)
    {
        return state switch
        {
            TrailingState.Placed => "placed",
            TrailingState.Refused => "refused",
            TrailingState.Clearing => "clearing",
            _ => null
        };
    }

    public static TrailingState Trailing(string? name)
    {
        return name switch
        {
            "placed" => TrailingState.Placed,
            "refused" => TrailingState.Refused,
            "clearing" => TrailingState.Clearing,
            _ => TrailingState.None
        };
    }

    public static string Of(TradeOrderStatus status)
    {
        return status.ToString().ToLowerInvariant();
    }

    public static TradeOrderStatus Status(string name)
    {
        return Enum.Parse<TradeOrderStatus>(name, ignoreCase: true);
    }

    public static string Of(FillKind kind)
    {
        return kind.ToString().ToLowerInvariant();
    }

    public static FillKind Kind(string name)
    {
        return Enum.Parse<FillKind>(name, ignoreCase: true);
    }
}
