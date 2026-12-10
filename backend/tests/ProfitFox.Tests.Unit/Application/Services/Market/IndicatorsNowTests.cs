using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Execution;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Domain.Services.Nodes;

namespace ProfitFox.Tests.Unit.Application.Services.Market;

/// <summary>
///     Change redesign-pair-page, task 8.1: the key levels and «Индикаторы сейчас» of a pair counted from its candles (spec
///     pair-summary «Ключевые уровни по свечам», «RSI и средние в «Индикаторах сейчас»», «Пара против BTC», «Место OI за
///     год»; design.md, decision 9).
/// </summary>
public sealed class IndicatorsNowTests
{
    private static readonly DateTimeOffset End = new DateTimeOffset(2026, 11, 22, 14, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);

    // Scenario «Шесть уровней»: the closed hours of 30 days around 230–240, the highs and lows of the three terms apart.
    [Test]
    public void The_six_levels_stand_from_the_highest_down_with_their_distance_from_the_price()
    {
        List<ClosedCandle> hours = Hours(720, _ => (240m, 230m));
        Spike(hours, 3, 241.10m, 229.30m);
        Spike(hours, 100, 252.80m, 221.75m);
        Spike(hours, 500, 264.00m, 198.40m);

        IReadOnlyList<KeyLevel> levels = IndicatorsNow.Levels(hours, 238.42m);

        Assert.That(levels.Select(level => level.Price), Is.EqualTo(new[] { 264.00m, 252.80m, 241.10m, 229.30m, 221.75m, 198.40m }));
        Assert.That(levels.Select(level => Math.Round(level.Distance * 100, 1)), Is.EqualTo(new[] { 10.7m, 6.0m, 1.1m, -3.8m, -7.0m, -16.8m }));
        Assert.That(levels.Select(level => level.Marks.Single()), Is.EqualTo(new[]
        {
            new LevelMark(LevelSide.High, 30), new LevelMark(LevelSide.High, 7), new LevelMark(LevelSide.High, 1),
            new LevelMark(LevelSide.Low, 1), new LevelMark(LevelSide.Low, 7), new LevelMark(LevelSide.Low, 30)
        }));
    }

    // Scenario «Один максимум на два срока».
    [Test]
    public void One_price_that_is_the_high_of_7_and_30_days_is_one_level_with_both_names()
    {
        List<ClosedCandle> hours = Hours(720, _ => (240m, 230m));
        Spike(hours, 100, 264.00m, 229m);

        IReadOnlyList<KeyLevel> levels = IndicatorsNow.Levels(hours, 238.42m);

        KeyLevel high = levels.First();
        Assert.That(high.Price, Is.EqualTo(264.00m));
        Assert.That(high.Marks, Is.EqualTo(new[] { new LevelMark(LevelSide.High, 7), new LevelMark(LevelSide.High, 30) }));
    }

    // Scenario «Пара моложе срока».
    [Test]
    public void A_pair_of_10_days_has_no_levels_of_30_days()
    {
        List<ClosedCandle> hours = Hours(240, index => (240m + (index % 5), 230m - (index % 7)));

        IReadOnlyList<KeyLevel> levels = IndicatorsNow.Levels(hours, 238.42m);

        Assert.That(levels.SelectMany(level => level.Marks).Select(mark => mark.Days).Distinct(), Is.EquivalentTo(new[] { 1, 7 }));
    }

    // Review of group 8: the term of 30 days is told by the start of the history of the pair, not by its first hour, which
    // may have had no trades.
    [Test]
    public void A_first_hour_without_trades_keeps_the_levels_of_30_days()
    {
        List<ClosedCandle> hours = Hours(720, index => (240m + (index % 5), 230m - (index % 7)));
        DateTimeOffset since = hours[0].OpenTime;
        hours.RemoveAt(0);

        IReadOnlyList<KeyLevel> levels = IndicatorsNow.Levels(hours, 238.42m, since);

        Assert.That(levels.SelectMany(level => level.Marks).Select(mark => mark.Days).Distinct(), Is.EquivalentTo(new[] { 1, 7, 30 }));
        Assert.That(IndicatorsNow.Levels(hours, 238.42m, since.AddHours(1)).SelectMany(level => level.Marks).Select(mark => mark.Days), Has.None.EqualTo(30), "a pair younger than 30 days");
    }

    // Review of group 8: the pair and BTCUSDT are compared over one span — up to the last hour both have.
    [Test]
    public void Against_btc_both_end_at_the_last_hour_both_have()
    {
        List<ClosedCandle> pair = Hours(721, _ => (101m, 99m), close: index => index == 720 ? 120m : index == 720 - 168 ? 100m : index == 719 ? 110m : index == 719 - 168 ? 100m : 100m);
        List<ClosedCandle> btc = Hours(720, _ => (101m, 99m), close: index => index == 719 ? 105m : 100m, start: pair[0].OpenTime);

        decimal? against = IndicatorsNow.ChangeAgainst(pair, btc, 7 * Day);

        Assert.That(against, Is.EqualTo(0.10m - 0.05m), "the hour of the pair BTC has no candle of yet is left out");
    }

    // Design.md, decision 9: RSI is the one of the node «rsi» on the same closes.
    [Test]
    public void Rsi_is_that_of_the_node_on_the_same_closes()
    {
        ClosedCandle[] candles = [.. IndicatorNodeTests.RandomCandles(new Random(7), 400)];

        decimal? rsi = IndicatorsNow.Rsi([.. candles.Select(candle => candle.Close)]);

        Assert.That(rsi, Is.EqualTo(NodeGraphs.Numbers(NodeGraphs.OfClose("rsi", "value", "\"length\": 14"), candles).Last()));
    }

    [Test]
    public void Rsi_of_fewer_than_15_closes_is_empty()
    {
        Assert.That(IndicatorsNow.Rsi([.. Enumerable.Range(0, 14).Select(index => 100m + index)]), Is.Null);
    }

    // Design.md, decision 9: the candles of 4h from those of 1h, the last one as far as it went.
    [Test]
    public void The_candles_of_4_hours_are_made_of_those_of_an_hour()
    {
        List<ClosedCandle> hours = Hours(6, index => (100m + index, 90m - index), start: new DateTimeOffset(2026, 11, 22, 0, 0, 0, TimeSpan.Zero));

        IReadOnlyList<ClosedCandle> four = IndicatorsNow.FourHours(hours);

        Assert.That(four.Select(candle => (candle.OpenTime.Hour, candle.High, candle.Low, candle.Close)), Is.EqualTo(new[]
        {
            (0, 103m, 87m, hours[3].Close),
            (4, 105m, 85m, hours[5].Close)
        }));
    }

    // Design.md, decision 9: the candles of a week from those of a day, from Monday UTC.
    [Test]
    public void The_candles_of_a_week_are_made_of_those_of_a_day_from_monday()
    {
        // Friday 2026-11-20 to Wednesday 2026-11-25: Friday to Sunday, then Monday to Wednesday.
        List<ClosedCandle> days = [.. Enumerable.Range(0, 6).Select(index => Candle(new DateTimeOffset(2026, 11, 20, 0, 0, 0, TimeSpan.Zero) + (index * Day), Day, 10 + index, 1, 5 + index))];

        IReadOnlyList<ClosedCandle> weeks = IndicatorsNow.Weeks(days);

        Assert.That(weeks.Select(candle => (candle.OpenTime, candle.Close)), Is.EqualTo(new[]
        {
            (new DateTimeOffset(2026, 11, 16, 0, 0, 0, TimeSpan.Zero), 7m),
            (new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero), 10m)
        }));
    }

    // Scenario «Восходящий порядок».
    [Test]
    public void A_price_over_sma_50_over_sma_200_is_rising()
    {
        Assert.That(IndicatorsNow.Order(238.42m, 221.00m, 187.50m), Is.EqualTo(SmaOrder.Rising));
        Assert.That(IndicatorsNow.Order(180m, 221.00m, 230m), Is.EqualTo(SmaOrder.Falling));
        Assert.That(IndicatorsNow.Order(225m, 221.00m, 230m), Is.EqualTo(SmaOrder.Mixed));
        Assert.That(Math.Round(238.42m / 221.00m - 1, 3), Is.EqualTo(0.079m));
    }

    // Scenario «Истории мало».
    [Test]
    public void With_120_daily_closes_sma_200_and_the_order_are_empty()
    {
        decimal[] closes = [.. Enumerable.Range(0, 120).Select(index => 100m + index)];

        Assert.That(IndicatorsNow.Sma(closes, 50), Is.EqualTo(closes[^50..].Average()));
        Assert.That(IndicatorsNow.Sma(closes, 200), Is.Null);
        Assert.That(IndicatorsNow.Order(250m, IndicatorsNow.Sma(closes, 50), null), Is.Null);
    }

    // Scenario «Сильнее BTC»: over 7 days the pair rose by 9.0 %, BTC by 2.5 % — +6.5 points.
    [Test]
    public void The_change_of_7_days_is_from_the_close_7_days_before_the_last()
    {
        List<ClosedCandle> pair = Hours(720, index => index < 720 - 168 ? (101m, 99m) : (110m, 108m), close: index => index < 720 - 168 ? 100m : 109m);
        List<ClosedCandle> btc = Hours(720, index => index < 720 - 168 ? (101m, 99m) : (103m, 101m), close: index => index < 720 - 168 ? 100m : 102.5m);

        decimal? against = IndicatorsNow.Change(pair, 7 * Day) - IndicatorsNow.Change(btc, 7 * Day);

        Assert.That(against, Is.EqualTo(0.065m));
    }

    // Scenario «Бета»: the hourly changes of the pair are twice those of BTC, of the same sign.
    [Test]
    public void Twice_the_hourly_changes_of_btc_give_a_correlation_of_1_and_a_beta_of_2()
    {
        var random = new Random(3);
        decimal[] moves = [.. Enumerable.Range(0, 720).Select(_ => (decimal)((random.NextDouble() - 0.5) * 0.01))];
        List<ClosedCandle> btc = Walk(moves, 1);
        List<ClosedCandle> pair = Walk(moves, 2);

        (decimal? correlation, decimal? beta) = IndicatorsNow.AgainstBtc(pair, btc);

        Assert.That(Math.Round(correlation!.Value, 2), Is.EqualTo(1.00m));
        Assert.That(Math.Round(beta!.Value, 2), Is.EqualTo(2.00m));
    }

    // Design.md, decision 9: fewer than 240 hours that both pairs have — no correlation and no beta.
    [Test]
    public void Fewer_than_240_common_hours_give_no_correlation_and_no_beta()
    {
        decimal[] moves = [.. Enumerable.Range(0, 720).Select(index => (index % 2 == 0 ? 0.001m : -0.002m))];
        List<ClosedCandle> btc = Walk(moves, 1);
        List<ClosedCandle> pair = Walk(moves, 2)[^239..];

        Assert.That(IndicatorsNow.AgainstBtc(pair, btc), Is.EqualTo(((decimal?)null, (decimal?)null)));
        Assert.That(IndicatorsNow.AgainstBtc(Walk(moves, 2)[^241..], btc).Correlation, Is.Not.Null, "240 changes of 241 hours");
    }

    // Spec «Пара против BTC»: the volatility is the standard deviation of the daily changes of 30 days times √365, a rate of
    // a year (change redesign-pair-page, task 11.11).
    [Test]
    public void The_volatility_is_the_deviation_of_the_daily_changes_of_30_days_times_the_root_of_365()
    {
        decimal[] moves = [.. Enumerable.Range(0, 60).Select(index => index % 2 == 0 ? 0.03m : -0.01m)];
        List<ClosedCandle> days = Walk(moves, 1, Day);

        decimal? volatility = IndicatorsNow.Volatility(days);

        Assert.That(Math.Round(volatility!.Value, 6), Is.EqualTo(Math.Round(0.02m * (decimal)Math.Sqrt(365), 6)), "changes of +3 % and −1 % around +1 %");
    }

    // Scenario «Волатильность годовых»: a deviation of 3.87 % a day is 74 % a year.
    [Test]
    public void A_deviation_of_3_87_percent_a_day_is_74_percent_a_year()
    {
        decimal[] moves = [.. Enumerable.Range(0, 60).Select(index => index % 2 == 0 ? 0.0387m : -0.0387m)];

        decimal? volatility = IndicatorsNow.Volatility(Walk(moves, 1, Day));

        Assert.That(Math.Round(volatility!.Value * 100), Is.EqualTo(74m));
    }

    // Scenario «RSI дня высоко» (review of group 11): over 340 of the 365 values of the days before, the current one not
    // among them.
    [Test]
    public void A_value_over_340_of_the_365_days_before_is_over_93_percent_of_the_year()
    {
        List<decimal> values = [.. Enumerable.Range(0, 400).Select(index => index < 400 - 366 ? 90m : index < 400 - 366 + 340 ? 40m : 70m)];
        values[^1] = 62.8m;

        RsiPlace? place = IndicatorsNow.Place(values);

        Assert.That(place, Is.EqualTo(new RsiPlace(340m / 365, 365, 365) { Percent = 93 }));
        Assert.That(Math.Floor(place!.Share * 100), Is.EqualTo(93m));
    }

    // Scenario «Максимум года»: over all the days before is a share of one, not over 100 % with the current one counted.
    [Test]
    public void A_value_over_all_the_days_before_is_a_share_of_one()
    {
        List<decimal> values = [.. Enumerable.Range(0, 366).Select(index => (decimal)index)];

        Assert.That(IndicatorsNow.Place(values), Is.EqualTo(new RsiPlace(1m, 365, 365) { Percent = 100 }));
        Assert.That(IndicatorsNow.Place([.. Enumerable.Range(0, 366).Select(index => (decimal)(366 - index))]), Is.EqualTo(new RsiPlace(0m, 365, 365) { Percent = 0 }));
    }

    // Scenarios «RSI за неполный год» and «RSI меньше месяца»: the days before the current one are counted.
    [Test]
    public void A_short_history_tells_its_days_and_one_shorter_than_30_has_no_place()
    {
        List<decimal> young = [.. Enumerable.Range(0, 121).Select(index => index < 96 ? 10m : 90m)];
        young[^1] = 50m;

        Assert.That(IndicatorsNow.Place(young), Is.EqualTo(new RsiPlace(96m / 120, 120, 365) { Percent = 80 }));
        Assert.That(IndicatorsNow.Place([.. Enumerable.Range(0, 30).Select(index => (decimal)index)]), Is.Null, "29 days before");
        Assert.That(IndicatorsNow.Place([.. Enumerable.Range(0, 31).Select(index => (decimal)index)]), Is.EqualTo(new RsiPlace(1m, 30, 365) { Percent = 100 }));
    }

    // Closing review of group 11: the whole percent is counted on the server by whole numbers — 29 of 100 is 29, which the
    // double of the browser floored to 28.
    [Test]
    public void The_whole_percent_of_the_place_is_counted_by_whole_numbers()
    {
        List<decimal> values = [.. Enumerable.Range(0, 101).Select(index => index < 29 ? 10m : 90m)];
        values[^1] = 50m;

        RsiPlace? place = IndicatorsNow.Place(values);

        Assert.That(place!.Percent, Is.EqualTo(29));
        Assert.That(IndicatorsNow.Place([.. Enumerable.Range(0, 366).Select(index => (decimal)index)])!.Percent, Is.EqualTo(100));
    }

    // Scenario «Год акции»: a year of a share is 252 trading days.
    [Test]
    public void The_year_of_a_share_is_252_trading_days()
    {
        List<decimal> values = [.. Enumerable.Range(0, 301).Select(index => index < 301 - 253 ? 90m : index < 301 - 253 + 126 ? 10m : 90m)];
        values[^1] = 50m;

        Assert.That(IndicatorsNow.Place(values, 252), Is.EqualTo(new RsiPlace(126m / 252, 252, 252) { Percent = 50 }));
    }

    // Scenario «Волатильность акции»: a deviation of 2 % a trading day is 32 % a year by √252.
    [Test]
    public void The_volatility_of_a_share_is_by_the_root_of_252()
    {
        decimal[] moves = [.. Enumerable.Range(0, 60).Select(index => index % 2 == 0 ? 0.02m : -0.02m)];

        decimal? volatility = IndicatorsNow.Volatility(Walk(moves, 1, Day), 252);

        Assert.That(Math.Round(volatility!.Value * 100), Is.EqualTo(32m));
    }

    // The daily RSI of every closed day the period allows, the last one that of the block.
    [Test]
    public void The_series_of_rsi_ends_with_the_rsi_of_the_block()
    {
        decimal[] moves = [.. Enumerable.Range(0, 500).Select(index => index % 3 == 0 ? 0.02m : -0.009m)];
        List<decimal> closes = [.. Walk(moves, 1, Day).Select(candle => candle.Close)];

        IReadOnlyList<decimal> series = IndicatorsNow.RsiSeries(closes);

        Assert.That(series[^1], Is.EqualTo(IndicatorsNow.Rsi(closes)));
        Assert.That(series, Has.Count.GreaterThanOrEqualTo(365));
    }

    // Scenario «Высокий OI»: over 343 of 365 daily values.
    [Test]
    public void The_open_interest_over_343_of_365_daily_values_is_over_94_percent_of_the_year()
    {
        List<OpenInterestPoint> days = [.. Enumerable.Range(0, 365).Select(index => new OpenInterestPoint(End - ((366 - index) * Day), index < 343 ? 100m : 200m))];
        days.Add(new OpenInterestPoint(End, 150m));

        decimal? place = IndicatorsNow.InterestPlace(days);

        Assert.That(Math.Round(place!.Value * 100), Is.EqualTo(94m));
    }

    // Scenario «Молодая пара».
    [Test]
    public void A_pair_with_12_daily_values_has_no_place_of_its_open_interest()
    {
        List<OpenInterestPoint> days = [.. Enumerable.Range(0, 12).Select(index => new OpenInterestPoint(End - ((12 - index) * Day), 100m + index))];

        Assert.That(IndicatorsNow.InterestPlace(days), Is.Null);
    }

    // The closed hours that end at End, the high and the low of each by its index, the close between them unless given.
    private static List<ClosedCandle> Hours(int count, Func<int, (decimal High, decimal Low)> range, Func<int, decimal>? close = null, DateTimeOffset? start = null)
    {
        DateTimeOffset first = start ?? End - (count * Hour);
        return
        [
            .. Enumerable.Range(0, count).Select(index =>
            {
                (decimal high, decimal low) = range(index);
                return Candle(first + (index * Hour), Hour, high, low, close?.Invoke(index) ?? (high + low) / 2);
            })
        ];
    }

    // The candle of `back` hours before the last one given a high and a low beyond the others.
    private static void Spike(List<ClosedCandle> hours, int back, decimal high, decimal low)
    {
        int index = hours.Count - 1 - back;
        hours[index] = hours[index] with { High = high, Low = low };
    }

    private static ClosedCandle Candle(DateTimeOffset open, TimeSpan length, decimal high, decimal low, decimal close)
    {
        return new ClosedCandle(open, open + length, close, high, low, close, 1);
    }

    // The candles of a price that moves by `factor` times each change, from 100.
    private static List<ClosedCandle> Walk(IReadOnlyList<decimal> moves, decimal factor, TimeSpan? length = null)
    {
        TimeSpan step = length ?? Hour;
        decimal price = 100;
        List<ClosedCandle> candles = [Candle(End - ((moves.Count + 1) * step), step, price, price, price)];
        for (int index = 0; index < moves.Count; index++)
        {
            price *= 1 + (factor * moves[index]);
            candles.Add(Candle(End - ((moves.Count - index) * step), step, price, price, price));
        }

        return candles;
    }
}
