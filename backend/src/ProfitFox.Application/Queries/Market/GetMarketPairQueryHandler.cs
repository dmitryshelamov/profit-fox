using MediatR;

using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A pair is of the set when the catalog lists it now; a share (change add-moex-shares) when the set of shares has it,
///     with the state of its trading by the calendar.
/// </summary>
internal sealed class GetMarketPairQueryHandler(
    IInstrumentCatalog catalog,
    IMarketPairRepository market,
    TimeProvider? time = null,
    ITradingCalendarProvider? calendars = null) : IRequestHandler<GetMarketPairQuery, MarketPairInternal?>
{
    /// <exception cref="Exceptions.HistoryUnavailableException">The catalog did not answer.</exception>
    public async Task<MarketPairInternal?> Handle(GetMarketPairQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyList<Instrument> listed = await catalog.LinearUsdtPerpetuals(cancellationToken);
        if (listed.FirstOrDefault(pair => pair.Symbol == request.Symbol) is { } found)
        {
            return new MarketPairInternal(found, await market.FindAsync(found.Symbol, cancellationToken));
        }

        if ((await catalog.Shares(cancellationToken)).FirstOrDefault(share => share.Symbol == request.Symbol) is not { } share)
        {
            return null;
        }

        TradingState? trading = null;
        if (calendars is not null)
        {
            TradingCalendar calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
            DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
            bool open = calendar.Contains(now);
            trading = new TradingState(open, open ? null : calendar.NextOpen(now));
        }

        return new MarketPairInternal(share, await market.FindAsync(share.Symbol, cancellationToken)) { Trading = trading };
    }
}
