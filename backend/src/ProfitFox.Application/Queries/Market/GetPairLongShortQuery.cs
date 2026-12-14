using MediatR;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     The long/short ratio of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов в ответе API»): its last
///     point and its change in the ten windows of the snapshot.
/// </summary>
public sealed record GetPairLongShortQuery(string Symbol) : IRequest<PairLongShortInternal?>;

/// <summary>
///     The last point of the ratio of a pair with its time, null without one, and the change of the share of longs in each
///     window, as a fraction, null where it cannot be told; <see cref="Loading" /> while the service loads the ratio. A share
///     of MOEX has no point and no windows. Null for a pair outside the set.
/// </summary>
public sealed record PairLongShortInternal(bool Loading, LongShortPoint? Last, IReadOnlyList<LongShortWindowInternal> Windows);

/// <summary>
///     The change of the share of longs over the window of <see cref="Minutes" />, as a fraction.
/// </summary>
public sealed record LongShortWindowInternal(int Minutes, decimal? Change);
