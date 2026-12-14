using MediatR;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The liquidations of a pair (change redesign-pair-page, spec pair-liquidations «Ликвидации в ответе API»): its ten
///     windows and the twenty largest minutes of the day.
/// </summary>
public sealed record GetPairLiquidationsQuery(string Symbol) : IRequest<PairLiquidationsInternal?>;

/// <summary>
///     The liquidations of the ten windows of the snapshot, 5 minutes to 24 hours, that end now, and the twenty largest
///     minutes of the last 24 hours by their sum, largest first; <see cref="Loading" /> while the service loads them. A share
///     of MOEX has no window and no minute. Null for a pair outside the set.
/// </summary>
public sealed record PairLiquidationsInternal(bool Loading, IReadOnlyList<LiquidationWindowInternal> Windows, IReadOnlyList<LiquidationMinuteInternal> Largest);

/// <summary>
///     The liquidations of longs and of shorts of the window of <see cref="Minutes" /> in USDT, 0 without any;
///     <see cref="Incomplete" /> when a minute of it was heard not wholly (spec «Неполные минуты»).
/// </summary>
public sealed record LiquidationWindowInternal(int Minutes, decimal Longs, decimal Shorts, bool Incomplete);

/// <summary>
///     A minute of liquidations: its open, the liquidations of longs and of shorts in USDT, how many liquidations there were,
///     and whether it was heard not wholly.
/// </summary>
public sealed record LiquidationMinuteInternal(DateTimeOffset Time, decimal Longs, decimal Shorts, int Count, bool Incomplete);
