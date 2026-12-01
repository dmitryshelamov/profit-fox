using MediatR;

using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Trades;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     What a limit of the loss of <paramref name="Percent" /> would do to the trades waiting for their entry and open (change
///     apply-loss-limit-to-open-trades, design.md, decision 6): the count of the trading Worker without the change —
///     <see cref="Trade.StopBy" />, as <see cref="Trade.Recount" /> counts, by the step of the price of its pair —, and an open
///     trade whose new stop is not on the side of the loss from the price of Bybit now closes; one at the breakeven does not. A trade whose stop stays is not told. Nothing is written; Bybit is only
///     read.
/// </summary>
public sealed record PreviewLossLimitQuery(decimal Percent, Exchange Exchange = Exchange.Bybit) : IRequest<IReadOnlyList<LossLimitPreviewRow>>;

internal sealed class PreviewLossLimitQueryHandler(ITradeRepository trades, ITradeSettingsRepository settings, IExchangeMarket market)
    : IRequestHandler<PreviewLossLimitQuery, IReadOnlyList<LossLimitPreviewRow>>
{
    /// <exception cref="TradeSettingsRequestException">The limit is refused by the rules of the settings, at its field.</exception>
    public async Task<IReadOnlyList<LossLimitPreviewRow>> Handle(PreviewLossLimitQuery request, CancellationToken cancellationToken)
    {
        TradeSettings risk = await settings.GetAsync(request.Exchange, cancellationToken);
        SettingsProblem[] problems = [.. TradeSettingsRules.Check(risk with { MaxLossPercent = request.Percent }, request.Exchange).Where(problem => problem.Field == "maxLossPercent")];
        if (problems.Length > 0)
        {
            throw new TradeSettingsRequestException(problems);
        }

        if (request.Exchange != Exchange.Bybit)
        {
            // The limit of T-Invest does not move the stop orders of the open trades on the shares (change
            // take-moex-idea-trades, design.md, decision 20): nothing changes and nothing closes.
            return [];
        }

        var rows = new List<LossLimitPreviewRow>();
        foreach (TradeBook book in await trades.HoldingAsync(Exchange.Bybit, cancellationToken))
        {
            if (book.Trade.State is not (TradeState.Pending or TradeState.Open))
            {
                continue;
            }

            Trade trade = book.Trade;
            (decimal stop, StopSource source) = trade.StopBy(request.Percent, await TickAsync(trade.Symbol, cancellationToken));
            if (stop == trade.Stop)
            {
                continue;
            }

            decimal? price = await PriceAsync(trade.Symbol, cancellationToken);
            int sign = (int)trade.Side;
            // A new stop farther than the breakeven in force does not act (change edit-trade-stop-and-plan, design.md, decision 3).
            bool inForce = trade.BreakevenStop is not { } breakeven || (stop - breakeven) * sign > 0;
            bool closes = price is { } now && trade.State == TradeState.Open && inForce && (now - stop) * sign <= 0;
            decimal? loss = price is { } current ? decimal.Round((current - trade.ClickPrice) * sign / trade.ClickPrice * 100m, 2) : null;
            rows.Add(new LossLimitPreviewRow(trade.Id, trade.Symbol, trade.Side, trade.Stop, stop, source, closes, loss, price is not null));
        }

        return rows;
    }

    // The step of the price of the pair; without the rules the stop is counted without the step.
    private async Task<decimal> TickAsync(string symbol, CancellationToken cancellationToken)
    {
        try
        {
            return (await market.RulesAsync(symbol, cancellationToken))?.TickSize ?? 0m;
        }
        catch (ExchangeUnavailableException)
        {
            return 0m;
        }
    }

    private async Task<decimal?> PriceAsync(string symbol, CancellationToken cancellationToken)
    {
        try
        {
            return await market.PriceAsync(symbol, cancellationToken) is { } price and > 0 ? price : null;
        }
        catch (ExchangeUnavailableException)
        {
            return null;
        }
    }
}
