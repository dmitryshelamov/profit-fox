using System.Globalization;
using System.Text.Json;

using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Services.Backtests;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.Services.Runs;
using ProfitFox.Domain.Services.Strategies;
using ProfitFox.Domain.ValueObjects.Backtests;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Strategies.Enums;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Backtests;

using static ProfitFox.Tests.Shared.Calendars.MoexDays;

namespace ProfitFox.Tests.Unit.Domain.Services.Backtests;

/// <summary>
///     Change add-moex-shares, task 6.3: the preview of a strategy on a share and the backtest of one set on the same history
///     give the same trades (spec strategy-preview «Предпросмотр на акции», «Предпросмотр на SBER») — the candles of the main
///     session, the trading time and the refusal <c>session</c> in one place.
/// </summary>
public sealed class SharePreviewParityTests
{
    private static readonly DateOnly Monday = new DateOnly(2026, 11, 2);

    private static readonly TradingCalendar Calendar = Calendar(Monday, Monday.AddDays(28));

    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    [Test]
    public async Task The_trades_of_a_set_on_a_share_are_those_of_its_preview()
    {
        HistoryCandle[] minutes = Minutes();
        DateTimeOffset start = Msk(Monday, 0);
        DateTimeOffset end = Msk(Monday.AddDays(21), 0);
        HistoryRead<HistoryCandle> candles = await ShareCandles.Read(Calendar, Hour, start, end, (interval, from, to, _) => Task.FromResult(Service(minutes, interval, from, to)), CancellationToken.None);
        TradingStrategy strategy = Strategy();
        var venue = new TradeVenue(Calendar, ShortAllowed: false);
        var costs = TradeCosts.For(Exchange.TInvest, ShareCosts.Default);
        var design = new BacktestDesign(start, end, Hour, "seed", costs) { Venue = venue };
        var plan = new BacktestPlan(1, strategy, design);
        var funding = new HistoryRead<HistoryPayment>([], []);

        PairSetResult backtest = (await PairBacktest.RunAsync("SBER", StrategyKind.Idea, [plan], new Dictionary<TimeSpan, IReadOnlyList<HistoryCandle>> { [Hour] = candles.Items }, funding, (from, to, _) => Task.FromResult(Minutes(minutes, from, to)), CancellationToken.None)).Single();
        var steps = PairSteps.Of(strategy, Hour, "SBER", candles.Items, []);
        var orders = new PairOrders(steps, start, end, costs, maxWeeks: 100, venue: venue);
        foreach (long week in orders.Weeks)
        {
            (DateTimeOffset from, DateTimeOffset to) = orders.Span(week);
            orders.Evaluate(week, MinutePaths.Build(from, to, Minutes(minutes, from, to), funding, Calendar));
        }

        TradeOutcome[] preview = [.. orders.Outcomes().Where(order => order.Result == OrderResult.Filled).Select(order => order.Trade!)];
        TradeOutcome[] trades = [.. backtest.Rows.Where(row => row.Status == TradeStatus.Ok).Select(row => row.Outcome!)];
        Assert.That(preview, Has.Length.GreaterThan(3));
        Assert.That(trades, Is.EqualTo(preview), "the same moments and prices of entry and exit and the same result");
        Assert.That(backtest.Numbers.Excluded.Session, Is.EqualTo(orders.Outcomes().Count(order => order.Exclusion == OrderExclusion.Session)));
        Assert.That(backtest.Numbers.Excluded.Session, Is.GreaterThan(0), "an order at the close of 19:00 is refused in both");
        Assert.That(trades.All(trade => Calendar.Contains(trade.EntryTime!.Value) && Calendar.Contains(trade.ExitTime!.Value.AddMinutes(-1))), Is.True);
    }

    // The strategy of a long on the rise of the close above 100 with a time of 1 hour.
    private static TradingStrategy Strategy()
    {
        using var document = JsonDocument.Parse(ShareStrategies.CloseLong.Replace("\"after\": \"4h\"", "\"after\": \"1h\"", StringComparison.Ordinal));
        GraphDefinition graph = StrategyGraph.ReadForm(document.RootElement).Value!;
        return StrategyGraph.ReadStrategy(graph, StrategyKind.Idea).Value!;
    }

    // Minutes of every session, the evening ones too; the price is above 100 in the hours of Moscow 10, 12, 14, 16 and 18.
    private static HistoryCandle[] Minutes()
    {
        List<HistoryCandle> minutes = [];
        for (DateOnly day = Monday; day < Monday.AddDays(28); day = day.AddDays(1))
        {
            for (DateTimeOffset open = Msk(day, 7); open < Msk(day, 23); open += TimeSpan.FromMinutes(1))
            {
                int hour = (open + TradingCalendar.Moscow).Hour;
                decimal price = (hour % 2 == 0 ? 100.5m : 99.5m) + (open.Minute * 0.01m) - (day.Day * 0.02m);
                string text = price.ToString(CultureInfo.InvariantCulture);
                minutes.Add(new HistoryCandle(open, text, (price + 0.3m).ToString(CultureInfo.InvariantCulture), (price - 0.3m).ToString(CultureInfo.InvariantCulture), text, "10", "1000", "5"));
            }
        }

        return [.. minutes];
    }

    private static HistoryRead<HistoryCandle> Minutes(HistoryCandle[] minutes, DateTimeOffset from, DateTimeOffset to)
    {
        return new HistoryRead<HistoryCandle>([new TimeRange(from, to)], [.. minutes.Where(minute => minute.OpenTime >= from && minute.OpenTime < to)]);
    }

    // The candles of the service of an interval from the minutes.
    private static HistoryRead<HistoryCandle> Service(HistoryCandle[] minutes, TimeSpan interval, DateTimeOffset from, DateTimeOffset to)
    {
        List<HistoryCandle> candles = [];
        foreach (IGrouping<long, HistoryCandle> group in minutes.Where(minute => minute.OpenTime >= from && minute.OpenTime < to).GroupBy(minute => minute.OpenTime.UtcTicks / interval.Ticks))
        {
            HistoryCandle[] items = [.. group];
            decimal Max(Func<HistoryCandle, string> pick) => items.Max(item => decimal.Parse(pick(item), CultureInfo.InvariantCulture));
            decimal Min(Func<HistoryCandle, string> pick) => items.Min(item => decimal.Parse(pick(item), CultureInfo.InvariantCulture));
            decimal Sum(Func<HistoryCandle, string> pick) => items.Sum(item => decimal.Parse(pick(item), CultureInfo.InvariantCulture));
            candles.Add(new HistoryCandle(
                new DateTimeOffset(group.Key * interval.Ticks, TimeSpan.Zero),
                items[0].Open,
                Max(item => item.High).ToString(CultureInfo.InvariantCulture),
                Min(item => item.Low).ToString(CultureInfo.InvariantCulture),
                items[^1].Close,
                Sum(item => item.Volume).ToString(CultureInfo.InvariantCulture),
                Sum(item => item.Turnover!).ToString(CultureInfo.InvariantCulture),
                Sum(item => item.BuyVolume!).ToString(CultureInfo.InvariantCulture)));
        }

        return new HistoryRead<HistoryCandle>([new TimeRange(from, to)], candles);
    }
}
