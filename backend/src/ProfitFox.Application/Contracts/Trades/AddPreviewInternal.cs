using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Contracts.Trades;

/// <summary>
///     The count of an add to the position of a trade for its block and its dialog (change add-to-trade, design.md, decisions 2
///     and 9): the count with every check, and the free USDT of the account of the trade; null when not read.
/// </summary>
public sealed record AddPreviewInternal(AddCalculation Calculation, decimal? Free);
