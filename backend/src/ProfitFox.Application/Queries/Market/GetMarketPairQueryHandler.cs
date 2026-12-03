using MediatR;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Market;

/// <summary>
///     A pair is of the set when the catalog lists it now; a share (change add-moex-shares) when the set of shares has it,
///     with the state of its trading by the calendar. The pairs are looked up first; the set of shares is read only for a symbol
///     that is not a pair, and a set of shares that does not answer makes the symbol unknown, not the page refused (second
///     round, finding 3).
/// </summary>
internal sealed class GetMarketPairQueryHandler(
    IInstrumentCatalog catalog,
    IMarketPairRepository market,
    TimeProvider? time = null,
    ITradingCalendarProvider? calendars = null,
    ILogger<GetMarketPairQueryHandler>? logger = null,
    IPumpSettingsRepository? pumps = null) : IRequestHandler<GetMarketPairQuery, MarketPairInternal?>
{
    /// <exception cref="HistoryUnavailableException">The catalog of pairs did not answer.</exception>
    public async Task<MarketPairInternal?> Handle(GetMarketPairQuery request, CancellationToken cancellationToken)
    {
        IReadOnlyList<Instrument> listed = await catalog.LinearUsdtPerpetuals(cancellationToken);
        if (listed.FirstOrDefault(pair => pair.Symbol == request.Symbol) is { } found)
        {
            return new MarketPairInternal(found, await market.FindAsync(found.Symbol, cancellationToken, await PumpSinceAsync(cancellationToken)));
        }

        IReadOnlyList<Instrument> shares;
        try
        {
            shares = await catalog.Shares([.. listed.Select(pair => pair.Symbol)], cancellationToken);
        }
        catch (HistoryUnavailableException exception)
        {
            logger?.LogWarning(exception, "The set of shares was not read; {Symbol} is not a pair and is answered as unknown.", request.Symbol);
            return null;
        }

        if (shares.FirstOrDefault(share => share.Symbol == request.Symbol) is not { } share)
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

    // The events of the pump of the row count from now less the showing of the settings (change add-pump-events, design.md,
    // decision 9); without the settings the row has none.
    private async Task<DateTimeOffset?> PumpSinceAsync(CancellationToken cancellationToken)
    {
        return pumps is null ? null : (time ?? TimeProvider.System).GetUtcNow() - TimeSpan.FromHours((await pumps.GetAsync(cancellationToken)).ShownHours);
    }
}
