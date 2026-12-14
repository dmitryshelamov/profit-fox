namespace ProfitFox.Presentation.Contracts.Market;

/// <summary>
///     The long/short ratio of a pair (change redesign-pair-page, spec pair-long-short «Доля лонгов в ответе API»): its last
///     point, null without one, and the change of the share of longs in the ten windows of 5 minutes to 24 hours, null where
///     it cannot be told; <see cref="Loading" /> while the service loads it. A share of MOEX has no point and no windows.
/// </summary>
public sealed record PairLongShortResponse(string Symbol, bool Loading, LongShortPointResponse? Last, IReadOnlyList<LongShortWindowResponse> Windows);

/// <summary>
///     A point of the ratio: its time in milliseconds and the shares of the accounts in a long and in a short, fractions.
/// </summary>
public sealed record LongShortPointResponse(long Time, double Long, double Short);

/// <summary>
///     The change of the share of longs over a window of <see cref="Minutes" />, a fraction (+0.021 is +2.1 points).
/// </summary>
public sealed record LongShortWindowResponse(int Minutes, double? Change);
