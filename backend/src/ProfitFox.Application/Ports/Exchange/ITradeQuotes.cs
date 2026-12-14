using ProfitFox.Domain.Entities.Trades;

namespace ProfitFox.Application.Ports.Exchange;

/// <summary>
///     The price and the step of the price of the pair of a trade (change edit-share-trade-stop-and-end, design.md, decision
///     1): of Bybit for a trade on Bybit, of the broker of the account of the trade and the terms of the share for a trade on
///     a share. «Сохранить стоп» and «Вернуть к риску» check the stop by them.
/// </summary>
public interface ITradeQuotes
{
    /// <summary>
    ///     The last price of the pair of the trade; null when it is not known — the exchange gave none or did not answer, the
    ///     account of the trade is gone or its token does not read.
    /// </summary>
    Task<decimal?> PriceAsync(Trade trade, CancellationToken cancellationToken);

    /// <summary>
    ///     The step of the price of the pair of the trade. A pair of Bybit without its rules has the step nought — its stop is
    ///     taken without the step, as before; a share whose terms are not known has none (null).
    /// </summary>
    Task<decimal?> TickAsync(Trade trade, CancellationToken cancellationToken);
}
