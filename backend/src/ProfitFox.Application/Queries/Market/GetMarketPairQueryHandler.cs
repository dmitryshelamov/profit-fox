using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A pair is of the set when the catalog lists it now; a share (change add-moex-shares) when the set of shares has it,
///     with the state of its trading by the calendar. The pairs are looked up first; the set of shares is read only for a symbol
///     that is not a pair, and a set of shares that does not answer makes the symbol unknown, not the page refused (second
///     round, finding 3). The lists are those of <see cref="ChartPairs" /> (change redesign-pair-page, defect 3a of the
///     stand): a catalog that stops answering leaves the list read last, so the header of a pair stays with the snapshot of
///     the base.
/// </summary>
internal sealed class GetMarketPairQueryHandler(
    ChartPairs pairs,
    IMarketPairRepository market,
    TimeProvider? time = null,
    ITradingCalendarProvider? calendars = null,
    IPumpSettingsRepository? pumps = null) : IRequestHandler<GetMarketPairQuery, MarketPairInternal?>
{
    /// <exception cref="HistoryUnavailableException">The catalog of pairs has never answered.</exception>
    public async Task<MarketPairInternal?> Handle(GetMarketPairQuery request, CancellationToken cancellationToken)
    {
        if (await pairs.Find(request.Symbol, cancellationToken) is not { } found)
        {
            return null;
        }

        if (found.Exchange != Exchange.TInvest)
        {
            return new MarketPairInternal(found, await market.FindAsync(found.Symbol, cancellationToken, await PumpSinceAsync(cancellationToken)));
        }

        TradingState? trading = null;
        if (calendars is not null)
        {
            TradingCalendar calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
            DateTimeOffset now = (time ?? TimeProvider.System).GetUtcNow();
            bool open = calendar.Contains(now);
            trading = new TradingState(open, open ? null : calendar.NextOpen(now));
        }

        return new MarketPairInternal(found, await market.FindAsync(found.Symbol, cancellationToken)) { Trading = trading };
    }

    // The events of the pump of the row count from now less the showing of the settings (change add-pump-events, design.md,
    // decision 9); without the settings the row has none.
    private async Task<DateTimeOffset?> PumpSinceAsync(CancellationToken cancellationToken)
    {
        return pumps is null ? null : (time ?? TimeProvider.System).GetUtcNow() - TimeSpan.FromHours((await pumps.GetAsync(cancellationToken)).ShownHours);
    }
}
