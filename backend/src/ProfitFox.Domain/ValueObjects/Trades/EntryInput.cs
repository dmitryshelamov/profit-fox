using ProfitFox.Domain.Entities.Ideas;

namespace ProfitFox.Domain.ValueObjects.Trades;

/// <summary>
///     The account of an entry as the exchange shows it now: why its key is refused — null when it is taken —, its margin
///     mode as Bybit names it, the positions of the pair on it, and its free USDT. What could not be read is null.
/// </summary>
public sealed record EntryAccount(Guid Id, string Name, string? KeyProblem, string? MarginMode, IReadOnlyList<ExchangePosition> Positions, decimal? Free);

/// <summary>
///     What the base tells of the entry: whether the emergency stop holds, whether a trading Worker works, the trades that
///     hold their pairs and the sum of their amounts, and whether a trade holds the pair on the account.
/// </summary>
public sealed record EntryCounters(bool Halted, bool TraderAlive, int OpenTrades, decimal OpenAmount, bool PairTaken);

/// <summary>
///     Everything an entry is counted from, read anew for each count (design.md, decision 7): what the entry goes into — an
///     idea, or the levels typed by hand (change add-manual-trades, design.md, decision 3) —, the settings of the risk module,
///     the amount, the account — null when there is none —, the last price of the exchange, the rules of the pair — null when
///     the exchange does not know it —, the counters and the moment.
/// </summary>
public sealed record EntryInput(EntryIntent Intent, TradeSettings Settings, decimal Amount, EntryAccount? Account, decimal Price, PairRules? Rules, EntryCounters Counters, DateTimeOffset Now)
{
    /// <summary>
    ///     The entry into <paramref name="idea" />.
    /// </summary>
    public EntryInput(Idea idea, TradeSettings settings, decimal amount, EntryAccount? account, decimal price, PairRules? rules, EntryCounters counters, DateTimeOffset now)
        : this(EntryIntent.Of(idea), settings, amount, account, price, rules, counters, now)
    {
    }

    /// <summary>
    ///     The idea of the entry; null for an entry by hand.
    /// </summary>
    public Idea? Idea => Intent.Idea;

    /// <summary>
    ///     What an entry into an idea of a share reads besides (change take-moex-idea-trades); null for an idea of Bybit.
    /// </summary>
    public ShareEntry? Share { get; init; }
}
