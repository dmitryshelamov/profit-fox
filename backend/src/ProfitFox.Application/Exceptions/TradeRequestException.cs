namespace ProfitFox.Application.Exceptions;

/// <summary>
///     A request about a trade in a form its exchange does not take (change edit-share-trade-stop-and-end, design.md, decision
///     4): the end of a trade on Bybit is a moment, that of a trade on a share a duration in trading time. The API answers 400
///     with the reason. Nothing was written.
/// </summary>
public sealed class TradeRequestException(string reason) : Exception(reason);
