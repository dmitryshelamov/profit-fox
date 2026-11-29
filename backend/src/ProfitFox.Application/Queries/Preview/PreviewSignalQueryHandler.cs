using MediatR;

using ProfitFox.Application.Contracts.MarketData.Converters;
using ProfitFox.Application.Contracts.Preview;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.Services.Signals;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Application.Queries.Preview;

/// <summary>
///     The events are computed like the orders of a backtest. The request is checked whole before any history is read;
///     history after the end of exploration, the start of the current UTC day, is never read; nothing is written. The history of the last pairs
///     stays in memory, so a second preview of the same pair and timeframe does not read it again.
/// </summary>
internal sealed class PreviewSignalQueryHandler(
    IHistorySource source,
    IInstrumentCatalog catalog,
    PreviewHistoryCache cache,
    TimeProvider time,
    ITradingCalendarProvider? calendars = null,
    TInvestSettings? tinvest = null)
    : IRequestHandler<PreviewSignalQuery, PreviewOutcomeInternal>
{
    /// <exception cref="HistoryUnavailableException">The market-data service did not give the pairs or the history.</exception>
    public async Task<PreviewOutcomeInternal> Handle(PreviewSignalQuery query, CancellationToken cancellationToken)
    {
        List<PreviewErrorInternal> errors = [];
        if (!Timeframes.TryParse(query.Timeframe, out TimeSpan timeframe))
        {
            errors.Add(new PreviewErrorInternal("InvalidTimeframe", $"the timeframe is one of {Timeframes.Listed}") { Field = "timeframe" });
        }

        Signal? signal = null;
        if (query.Signal is { } graph)
        {
            ReadResult<Signal> read = StrategyGraph.ReadSignal(graph);
            signal = read.Value;
            errors.AddRange(read.Errors.Select(PreviewErrorInternal.Of));
        }
        else
        {
            errors.Add(new PreviewErrorInternal("MissingField", "the signal graph is required") { Field = "signal" });
        }

        Instrument? pair = null;
        IReadOnlyList<Instrument> pairs = [];
        if (query.Instrument is not { Length: > 0 } symbol)
        {
            errors.Add(new PreviewErrorInternal("MissingField", "the pair is required") { Field = "instrument" });
        }
        else
        {
            pairs = await catalog.LinearUsdtPerpetuals(cancellationToken);
            pair = pairs.FirstOrDefault(candidate => candidate.Symbol == symbol);
            if (pair is null)
            {
                // A share of the set of shares (change add-moex-shares): the events on the candles of its main session.
                (Instrument? share, IReadOnlyList<Instrument> shares) = await SharePreview.Find(catalog, tinvest, pairs, symbol, cancellationToken);
                if (share is not null)
                {
                    return await OnShare(signal, timeframe, share, shares, errors, cancellationToken);
                }

                errors.Add(new PreviewErrorInternal("UnknownInstrument", $"{symbol} is not a listed linear USDT perpetual") { Field = "instrument" });
            }
        }

        if (signal is not null && pair is not null)
        {
            errors.AddRange(StrategyGraph.CheckNamedPairs(signal.Graph, [.. pairs.Select(listed => listed.Symbol)]).Select(PreviewErrorInternal.Of));
        }

        if (errors.Count > 0 || signal is null || pair is null)
        {
            return new PreviewOutcomeInternal(Preview: null, errors);
        }

        DateTimeOffset end = PreviewPeriod.End(time.GetUtcNow());
        bool openInterest = GraphNeeds.OpenInterest(signal.Graph);
        PreviewHistory history = await cache.Get(pair.Id, timeframe, end, () => PreviewHistory.ReadAsync(source, pair.Id, timeframe, end, time, openInterest), cancellationToken, openInterest);
        HistoryRead<HistoryCandle> candles = history.Candles;
        HistoryRead<HistoryPayment> funding = history.Funding;
        IReadOnlyDictionary<string, IReadOnlyList<HistoryCandle>>? named = await PreviewHistory.NamedAsync(
            StrategyGraph.NamedPairs(signal.Graph),
            pairs,
            cache,
            source,
            timeframe,
            end,
            time,
            cancellationToken);
        IReadOnlyList<DateTimeOffset> events = PairEvents.Of(signal, timeframe, pair.Symbol, candles.Items, funding.Items, named, history.Points);

        var preview = new SignalPreviewInternal(
            pair.ToInternal(),
            timeframe,
            [.. candles.Items.Where(candle => candle.HasTrades)],
            candles.Coverage,
            events,
            end);
        return new PreviewOutcomeInternal(preview, Errors: []);
    }

    private async Task<PreviewOutcomeInternal> OnShare(Signal? signal, TimeSpan timeframe, Instrument share, IReadOnlyList<Instrument> shares, List<PreviewErrorInternal> errors, CancellationToken cancellationToken)
    {
        if (timeframe == TimeSpan.FromDays(1))
        {
            errors.Add(new PreviewErrorInternal("NotOnShares", "на акциях 1d не считается: дневная свеча всегда закрывается с концом торгов") { Field = "timeframe" });
        }

        if (signal is not null)
        {
            errors.AddRange(ShareGraphs.Check(signal.Graph, [.. shares.Select(listed => listed.Symbol)]).Select(PreviewErrorInternal.Of));
        }

        if (errors.Count > 0 || signal is null || calendars is null)
        {
            return new PreviewOutcomeInternal(Preview: null, errors);
        }

        TradingCalendar calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
        DateTimeOffset end = PreviewPeriod.End(time.GetUtcNow());
        PreviewHistory history = await SharePreview.ReadAsync(source, calendar, share, timeframe, end, time, cancellationToken);
        IReadOnlyDictionary<string, IReadOnlyList<HistoryCandle>>? named = await SharePreview.NamedAsync(StrategyGraph.NamedPairs(signal.Graph), shares, source, calendar, timeframe, end, time, cancellationToken);
        IReadOnlyList<DateTimeOffset> events = PairEvents.Of(signal, timeframe, share.Symbol, history.Candles.Items, [], named);
        var preview = new SignalPreviewInternal(share.ToInternal(), timeframe, [.. history.Candles.Items.Where(candle => candle.HasTrades)], history.Candles.Coverage, events, end);
        return new PreviewOutcomeInternal(preview, Errors: []);
    }
}
