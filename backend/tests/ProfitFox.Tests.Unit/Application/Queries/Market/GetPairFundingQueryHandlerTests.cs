using System.Globalization;

using Microsoft.Extensions.Time.Testing;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Tests.Unit.Application.Services.Ideas;
using ProfitFox.Tests.Unit.Application.Services.Market;

namespace ProfitFox.Tests.Unit.Application.Queries.Market;

/// <summary>
///     Change redesign-pair-page, task 7.2: the funding of a pair — the sums of four periods with the days they cover, the
///     current rate, the step of the payments and the next one, the rate of a year (spec pair-funding-costs), the pages of
///     the payments («Таблица выплат»), the predicted rate of every candle of a page of the chart (spec pair-indicators
///     «Прогнозная ставка фандинга») and the open interest of a page as candles — for a share nothing, for a pair outside the
///     set no answer, the answers kept 60 seconds (design.md, decision 6).
/// </summary>
public sealed class GetPairFundingQueryHandlerTests
{
    // 18:00 UTC: the payments of SOLUSDT are at 00:00, 08:00 and 16:00.
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 8, 18, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Eight = TimeSpan.FromHours(8);

    // Scenario «Три выплаты за сутки».
    [Test]
    public async Task The_sum_of_a_day_is_that_of_the_rates_of_its_payments()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-400), 0.0001m);
        payments.RemoveAll(payment => payment.Time > Now.AddDays(-1));
        payments.AddRange([Payment(Now.AddHours(-18), 0.000080m), Payment(Now.AddHours(-10), 0.000148m), Payment(Now.AddHours(-2), 0.000184m)]);
        var history = new FundingHistory(payments);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Loading, Is.False);
        Assert.That(funding.Periods.Select(period => period.Days), Is.EqualTo(new[] { 1, 7, 30, 365 }));
        Assert.That(funding.Periods[0], Is.EqualTo(new FundingPeriodInternal(1, 0.000412m, 3, 1)));
        Assert.That(funding.Periods[1].Count, Is.EqualTo(21));
        Assert.That(funding.Periods[3], Is.EqualTo(new FundingPeriodInternal(365, (0.0001m * ((365 * 3) - 3)) + 0.000412m, 365 * 3, 365)));
        Assert.That(history.Reads.Single(), Is.EqualTo(("payments", Now.AddDays(-366), Now.AddSeconds(1))));
    }

    // Spec «Суммы выплат за периоды»: a period holds the payments later than its start and not later than now.
    [Test]
    public async Task A_period_holds_the_payments_later_than_its_start_and_the_one_of_now()
    {
        var history = new FundingHistory([Payment(Now.AddDays(-1), 0.0003m), Payment(Now, 0.0002m), Payment(Now.AddDays(-2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That((funding!.Periods[0].Sum, funding.Periods[0].Count), Is.EqualTo((0.0002m, 1)));
    }

    // Scenario «Пара моложе года».
    [Test]
    public async Task A_pair_younger_than_the_period_tells_the_days_its_sum_covers()
    {
        // The first payment at 16:00 eighty days and two hours ago: 80 whole days.
        var history = new FundingHistory(Every(Now.AddDays(-80).AddHours(-2), 0.0001m));

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        FundingPeriodInternal year = funding!.Periods[3];
        Assert.That((year.Count, year.CoveredDays), Is.EqualTo((history.Payments.Count, 80)));
        Assert.That(year.Sum, Is.EqualTo(0.0001m * history.Payments.Count));
        Assert.That(funding.Periods[2].CoveredDays, Is.EqualTo(30));
    }

    // Scenario «Выплат не было».
    [Test]
    public async Task A_day_without_payments_gives_zero_and_zero_payments()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-40), 0.0001m);
        payments.RemoveAll(payment => payment.Time > Now.AddDays(-1));
        var history = new FundingHistory(payments);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Periods[0], Is.EqualTo(new FundingPeriodInternal(1, 0m, 0, 1)));
    }

    // Scenario «Шаг восемь часов»: the rate of the next payment is that of the snapshot of the pair.
    [Test]
    public async Task The_step_is_the_time_between_the_last_two_payments_and_the_next_payment_one_step_after_the_last()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-10), 0.0001m), Payment(Now.AddHours(-2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history, rate: 0.0001m).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Rate, Is.EqualTo(0.0001m));
        Assert.That(funding.Step, Is.EqualTo(Eight));
        Assert.That(funding.NextPayment, Is.EqualTo(Now.AddHours(6)));
    }

    // Spec «Текущая ставка и шаг выплат»: with one payment known the step and the time to the payment are dashes.
    [Test]
    public async Task One_payment_gives_no_step_and_no_next_payment()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That((funding!.Step, funding.NextPayment), Is.EqualTo(((TimeSpan?)null, (DateTimeOffset?)null)));
    }

    // Review of group 7: the next payment is that of the snapshot of the pair — the time of Bybit the header shows —, also
    // when the exchange changed the step: from 8 hours to 1 at 16:00, the next payment is at 17:00.
    [Test]
    public async Task The_next_payment_is_that_of_the_snapshot_when_it_is_after_now()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-10), 0.0001m), Payment(Now.AddHours(-2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history, nextFunding: Now.AddHours(-1)).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);
        PairFundingInternal? changed = await Handler(history, nextFunding: Now.AddMinutes(30)).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.NextPayment, Is.EqualTo(Now.AddHours(6)), "a time of the snapshot not after now: counted from the payments");
        Assert.That(changed!.NextPayment, Is.EqualTo(Now.AddMinutes(30)));
        Assert.That(changed.Step, Is.EqualTo(Eight), "the step is that of the last two payments");
    }

    // The payment of the step after the last one may not be recorded yet: the next payment is the first step after now.
    [Test]
    public async Task The_next_payment_is_the_first_step_after_now()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-26), 0.0001m), Payment(Now.AddHours(-18), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.NextPayment, Is.EqualTo(Now.AddHours(6)));
    }

    // Scenarios «Тридцать дней» and «Короткая история» of «Годовая ставка»: the tab counts the rate of a year from the sum and
    // the days covered (review of group 11: the answer has no rate of a year of its own).
    [Test]
    public async Task The_sum_of_30_days_and_the_days_a_shorter_history_covers()
    {
        var full = new FundingHistory(Every(Now.AddDays(-90), 0.0001m));
        var young = new FundingHistory(Every(Now.AddDays(-12).AddHours(-2), 0.0001m));

        PairFundingInternal? year = await Handler(full).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);
        PairFundingInternal? none = await Handler(young).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(year!.Periods[2].Sum, Is.EqualTo(0.009m));
        Assert.That(year.Periods[2].CoveredDays, Is.EqualTo(30));
        Assert.That(none!.Periods[2].CoveredDays, Is.EqualTo(12));
    }

    // Review of group 7: the days covered are whole days the history reaches, rounded down — 29 days and 13 hours are 29.
    [TestCase(29.5, 29)]
    [TestCase(30, 30)]
    public async Task The_days_covered_are_rounded_down(double age, int days)
    {
        var history = new FundingHistory([Payment(Now.AddDays(-age), 0.0001m), Payment(Now.AddDays(-1).AddHours(2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Periods[2].CoveredDays, Is.EqualTo(days));
    }

    [Test]
    public async Task A_history_of_364_days_and_a_half_covers_364_days_of_the_year()
    {
        var history = new FundingHistory([Payment(Now.AddDays(-364.6), 0.0001m), Payment(Now.AddHours(-2), 0.0001m)]);

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Periods[3].CoveredDays, Is.EqualTo(364));
    }

    // A pair without a single payment covers no day: its tiles say «0 выплат» without «за 0 д».
    [Test]
    public async Task A_pair_without_payments_covers_no_day()
    {
        PairFundingInternal? funding = await Handler(new FundingHistory([])).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Periods.Select(period => (period.Count, period.CoveredDays)), Is.All.EqualTo((0, 0)));
    }

    [Test]
    public async Task A_share_has_nothing_and_a_pair_outside_the_set_no_answer()
    {
        var history = new FundingHistory(Every(Now.AddDays(-10), 0.0001m));
        var clock = new FakeTimeProvider(Now);
        var pairs = new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT") { ShareSymbols = ["SBER"] }, clock);
        var handler = new GetPairFundingQueryHandler(pairs, history, new MemoryMarketPairRepository(), clock, new AnswerMemory(clock));
        var payments = new GetPairFundingPaymentsQueryHandler(pairs, history, clock, new AnswerMemory(clock));
        var chart = new GetPairChartFundingRateQueryHandler(pairs, history, clock, new AnswerMemory(clock));

        PairFundingInternal? share = await handler.Handle(new GetPairFundingQuery("SBER"), CancellationToken.None);
        PairFundingPaymentsInternal? sharePayments = await payments.Handle(new GetPairFundingPaymentsQuery("SBER", 1), CancellationToken.None);
        PairChartFundingRateInternal? shareChart = await chart.Handle(new GetPairChartFundingRateQuery("SBER", "1h", null), CancellationToken.None);

        Assert.That((share!.Rate, share.Periods.Count), Is.EqualTo(((decimal?)null, 0)));
        Assert.That((sharePayments!.Items.Count, sharePayments.HasMore), Is.EqualTo((0, false)));
        Assert.That(shareChart!.Points, Is.Empty);
        Assert.That(history.Reads, Is.Empty);
        Assert.That(await handler.Handle(new GetPairFundingQuery("NOSUCHUSDT"), CancellationToken.None), Is.Null);
        Assert.That(await payments.Handle(new GetPairFundingPaymentsQuery("NOSUCHUSDT", 1), CancellationToken.None), Is.Null);
        Assert.That(await chart.Handle(new GetPairChartFundingRateQuery("NOSUCHUSDT", "1h", null), CancellationToken.None), Is.Null);
    }

    // Design.md, decision 6: the answer is kept 60 seconds — the sums are counted again at least once a minute — and a
    // failure 5.
    [Test]
    public async Task The_answer_is_kept_60_seconds_and_a_failure_5()
    {
        var history = new FundingHistory(Every(Now.AddDays(-10), 0.0001m)) { Failure = new HistoryUnavailableException("the service did not answer") };
        var clock = new FakeTimeProvider(Now);
        GetPairFundingQueryHandler handler = Handler(history, clock: clock);

        Assert.That(async () => await handler.Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None), Throws.InstanceOf<HistoryUnavailableException>());
        clock.Advance(TimeSpan.FromSeconds(6));
        history.Failure = null;
        await handler.Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        await handler.Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);
        Assert.That(history.Reads, Has.Count.EqualTo(2));

        clock.Advance(TimeSpan.FromSeconds(2));
        await handler.Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(history.Reads, Has.Count.EqualTo(3));
    }

    [Test]
    public async Task Payments_the_service_still_loads_are_told_so()
    {
        var history = new FundingHistory([]) { Loading = true };

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);
        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That((funding!.Loading, funding.Periods.Count), Is.EqualTo((true, 0)));
        Assert.That(page!.Loading, Is.True);
    }

    // Scenario «Первая страница» of «Таблица выплат»: 400 payments, 50 a page, the newest first.
    [Test]
    public async Task A_page_of_the_payments_has_fifty_the_newest_first_and_tells_that_older_ones_are_there()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-400 / 3.0).AddHours(1), 0.0001m);
        Assert.That(payments, Has.Count.EqualTo(400));
        var history = new FundingHistory(payments);

        PairFundingPaymentsInternal? first = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(first!.Page, Is.EqualTo(1));
        Assert.That(first.Items.Select(item => item.Time), Is.EqualTo(payments.TakeLast(50).Reverse().Select(payment => payment.Time)));
        Assert.That(first.Items[0].Rate, Is.EqualTo(0.0001m));
        Assert.That(first.HasMore, Is.True);
        Assert.That(history.Reads.Single(read => read.Kind == "payments"), Is.EqualTo(("payments", Now.AddSeconds(1).AddDays(-30), Now.AddSeconds(1))), "one window of 30 days holds the first page");
    }

    [Test]
    public async Task The_last_page_of_the_payments_tells_that_no_older_ones_are_there()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-400 / 3.0).AddHours(1), 0.0001m);
        var history = new FundingHistory(payments);
        GetPairFundingPaymentsQueryHandler handler = PaymentsHandler(history);

        PairFundingPaymentsInternal? last = await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 8), CancellationToken.None);
        PairFundingPaymentsInternal? past = await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 9), CancellationToken.None);

        Assert.That(last!.Items.Select(item => item.Time), Is.EqualTo(payments.Take(50).Reverse().Select(payment => payment.Time)));
        Assert.That(last.HasMore, Is.False);
        Assert.That((past!.Items.Count, past.HasMore), Is.EqualTo((0, false)));
    }

    [Test]
    public async Task A_page_of_the_payments_is_kept_60_seconds()
    {
        var history = new FundingHistory(Every(Now.AddDays(-10), 0.0001m));
        var clock = new FakeTimeProvider(Now);
        GetPairFundingPaymentsQueryHandler handler = PaymentsHandler(history, clock);

        await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);
        int asked = history.Reads.Count;
        clock.Advance(TimeSpan.FromSeconds(2));
        await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(history.Reads, Has.Count.GreaterThan(asked));
    }

    // Change redesign-pair-page, task 11.3: spec pair-funding-costs «График выплат», «Фандинг в ответе API» — the payments
    // of the last 30 days, oldest first, each with the sum of the rates of the 7 days up to it, from the payments of the year.
    [Test]
    public async Task The_answer_has_the_payments_of_30_days_with_the_sum_of_their_7_days()
    {
        var history = new FundingHistory(Every(Now.AddDays(-40), 0.0001m));

        PairFundingInternal? funding = await Handler(history).Handle(new GetPairFundingQuery("SOLUSDT"), CancellationToken.None);

        Assert.That(funding!.Recent, Has.Count.EqualTo(90));
        Assert.That(funding.Recent.Select(payment => payment.Time), Is.Ordered.Ascending);
        Assert.That(funding.Recent[0].Time, Is.GreaterThan(Now.AddDays(-30)));
        Assert.That(funding.Recent[^1], Is.EqualTo(new FundingRecentInternal(Now.AddHours(-2), 0.0001m, 0.0021m)));
        Assert.That(funding.Recent.Select(payment => payment.Accumulated7d), Is.All.EqualTo(0.0021m), "the 7 days before the oldest of the 30 are read too");
        Assert.That(history.Reads, Has.Count.EqualTo(1));
    }

    // Scenario «Строка выплаты»: the rate of a year by the step to the payment before, the sum of the 7 days up to the
    // payment and the open of the hourly candle of the hour of the payment.
    [Test]
    public async Task A_row_of_the_payments_has_its_rate_of_a_year_the_sum_of_its_7_days_and_the_price()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-20), 0.0001m);
        payments[^1] = Payment(payments[^1].Time, 0.000184m);
        var history = new FundingHistory(payments) { HourCandles = Hours(Now.AddDays(-30), Now) };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        FundingPaymentRowInternal newest = page!.Items[0];
        Assert.That(newest.Time, Is.EqualTo(Now.AddHours(-2)));
        Assert.That(newest.Rate, Is.EqualTo(0.000184m));
        Assert.That(newest.Annual, Is.EqualTo(0.000184m * 8760 / 8));
        Assert.That(newest.Accumulated7d, Is.EqualTo(0.000184m + (0.0001m * 20)));
        Assert.That(newest.Price, Is.EqualTo(OpenOf(Now.AddHours(-2))));
        Assert.That(page.Items[1].Accumulated7d, Is.EqualTo(0.0001m * 21));
        Assert.That(history.Reads.Count(read => read.Kind == "candles-1h"), Is.EqualTo(1), "the candles of the page in one read");
    }

    // Scenario «Самая старая выплата»: the first payment of the history takes the step of the next one.
    [Test]
    public async Task The_oldest_payment_known_takes_the_step_of_the_next_one()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-6), 0.0001m), Payment(Now.AddHours(-2), 0.0001m)]) { HourCandles = Hours(Now.AddDays(-1), Now) };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(page!.Items.Select(item => item.Annual), Is.EqualTo(new decimal?[] { 0.0001m * 8760 / 4, 0.0001m * 8760 / 4 }));
        Assert.That(page.Items[1].Accumulated7d, Is.EqualTo(0.0001m), "the start of the history sums what there is");
    }

    [Test]
    public async Task A_single_payment_has_no_rate_of_a_year()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-2), 0.0001m)]) { HourCandles = Hours(Now.AddDays(-1), Now) };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(page!.Items.Single().Annual, Is.Null);
    }

    // Every page has the 7 days before its oldest row: the fifth page needs a window more than its 251 payments do.
    [Test]
    public async Task Every_page_has_the_sum_of_the_7_days_of_its_oldest_row()
    {
        List<HistoryPayment> payments = Every(Now.AddDays(-400 / 3.0).AddHours(1), 0.0001m);
        var history = new FundingHistory(payments) { HourCandles = Hours(Now.AddDays(-140), Now) };
        GetPairFundingPaymentsQueryHandler handler = PaymentsHandler(history);

        for (int number = 1; number <= 7; number++)
        {
            PairFundingPaymentsInternal? page = await handler.Handle(new GetPairFundingPaymentsQuery("SOLUSDT", number), CancellationToken.None);

            Assert.That(page!.Items.Select(item => item.Accumulated7d), Is.All.EqualTo(0.0021m), $"page {number}");
            Assert.That(page.Items.Select(item => item.Annual), Is.All.EqualTo(0.0001m * 8760 / 8), $"page {number}");
            Assert.That(page.Items.Select(item => item.Price), Is.All.Not.Null, $"page {number}");
        }
    }

    // Scenario «Свечи нет».
    [Test]
    public async Task A_payment_without_its_hourly_candle_has_no_price()
    {
        var history = new FundingHistory([Payment(Now.AddHours(-10), 0.0001m), Payment(Now.AddHours(-2), 0.0001m)]) { HourCandles = Hours(Now.AddHours(-5), Now) };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(page!.Items.Select(item => item.Price), Is.EqualTo(new decimal?[] { OpenOf(Now.AddHours(-2)), null }));
    }

    // The hour of a payment of now is not closed: its price is the open of its first minute.
    [Test]
    public async Task A_payment_of_the_current_hour_takes_the_open_of_its_first_minute()
    {
        DateTimeOffset payment = Now.AddHours(-2);
        var clock = new FakeTimeProvider(payment.AddMinutes(10));
        var history = new FundingHistory([Payment(payment.AddHours(-8), 0.0001m), Payment(payment, 0.0001m)])
        {
            HourCandles = Hours(payment.AddDays(-1), payment),
            MinuteCandles = [Candle(payment, 250.5m), Candle(payment.AddMinutes(1), 251m)]
        };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history, clock).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(page!.Items[0].Price, Is.EqualTo(250.5m));
        Assert.That(page.Items[1].Price, Is.EqualTo(OpenOf(payment.AddHours(-8))));
        // Review of group 11: one candle of a minute, the first of the hour, is read.
        Assert.That(history.Reads.Single(read => read.Kind == "candles-1m"), Is.EqualTo(("candles-1m", payment, payment.AddMinutes(1))));
    }

    // Review of group 11, scenario «Свечи цены не пришли»: the candles of the prices that fail or load leave dashes in the
    // column «Цена», and the table comes.
    [TestCase(true)]
    [TestCase(false)]
    public async Task Candles_of_the_prices_that_fail_or_load_leave_dashes_and_the_table_comes(bool fails)
    {
        var history = new FundingHistory(Every(Now.AddDays(-20), 0.0001m))
        {
            CandlesFailure = fails ? new HistoryUnavailableException("the fake service failed") : null,
            CandlesLoading = !fails
        };

        PairFundingPaymentsInternal? page = await PaymentsHandler(history).Handle(new GetPairFundingPaymentsQuery("SOLUSDT", 1), CancellationToken.None);

        Assert.That(page!.Loading, Is.False);
        Assert.That(page.Items, Has.Count.EqualTo(50));
        Assert.That(page.Items.Select(item => item.Price), Is.All.Null);
        Assert.That(page.Items[0].Accumulated7d, Is.EqualTo(0.0021m));
    }

    // Review of group 11: the payments of a page of the chart that fail or load leave the line without dots.
    [TestCase(true)]
    [TestCase(false)]
    public async Task Payments_of_a_page_of_the_chart_that_fail_or_load_leave_the_line_without_dots(bool fails)
    {
        var history = new FundingHistory(Every(Now.AddDays(-3), 0.0001m))
        {
            Failure = fails ? new HistoryUnavailableException("the fake service failed") : null,
            Loading = !fails,
            Rates = [new FundingRatePoint(Now.AddHours(-2), 0.0001m)]
        };

        PairChartFundingRateInternal? chart = await ChartHandler(history, new FakeTimeProvider(Now)).Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Loading, Is.False);
        Assert.That(chart.Points, Has.Count.EqualTo(1));
        Assert.That(chart.Payments, Is.Empty);
        Assert.That(chart.Partial, Is.True, "closing review of group 11: kept as briefly as the table");
    }

    // Closing review of group 11: the line without dots after a failure of the payments is asked again in 5 seconds.
    [Test]
    public async Task The_line_without_dots_after_a_failure_of_the_payments_is_read_again_in_5_seconds()
    {
        var history = new FundingHistory(Every(Now.AddDays(-3), 0.0001m))
        {
            Failure = new HistoryUnavailableException("the fake service failed"),
            Rates = [new FundingRatePoint(Now.AddHours(-2), 0.0001m)]
        };
        var clock = new FakeTimeProvider(Now);
        GetPairChartFundingRateQueryHandler handler = ChartHandler(history, clock);

        await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", null), CancellationToken.None);
        history.Failure = null;
        clock.Advance(AnswerMemory.BriefKeep);
        PairChartFundingRateInternal? later = await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(later!.Payments, Is.Not.Empty);
        Assert.That(later.Partial, Is.False);
    }

    // Scenario «Ставка растёт к выплате»: the last point of every candle, the current one of the first page too.
    [Test]
    public async Task The_rate_of_a_candle_is_its_last_point_and_the_first_page_has_the_current_candle()
    {
        var history = new FundingHistory([])
        {
            Rates =
            [
                new FundingRatePoint(Now.AddHours(-5), 0.00001m),
                new FundingRatePoint(Now.AddHours(-5).AddMinutes(55), 0.000050m),
                new FundingRatePoint(Now.AddHours(-4).AddMinutes(55), 0.000081m),
                new FundingRatePoint(Now.AddMinutes(10), 0.000100m)
            ]
        };
        var clock = new FakeTimeProvider(Now.AddMinutes(12));
        GetPairChartFundingRateQueryHandler handler = ChartHandler(history, clock);

        PairChartFundingRateInternal? chart = await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(chart!.Points, Is.EqualTo(new[]
        {
            new FundingRatePoint(Now.AddHours(-5), 0.000050m),
            new FundingRatePoint(Now.AddHours(-4), 0.000081m),
            new FundingRatePoint(Now, 0.000100m)
        }));
        Assert.That(history.Reads.Single(read => read.Kind == "rates"), Is.EqualTo(("rates", Now - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), Now.AddHours(1))));
    }

    // Change redesign-pair-page, task 11.7: scenario «Точка выплаты» — the candles a payment fell in, one for a day of three.
    [Test]
    public async Task The_candles_a_payment_fell_in_are_marked_once()
    {
        var history = new FundingHistory(Every(Now.AddDays(-3), 0.0001m));
        var clock = new FakeTimeProvider(Now.AddMinutes(12));
        GetPairChartFundingRateQueryHandler handler = ChartHandler(history, clock);

        PairChartFundingRateInternal? hours = await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", null), CancellationToken.None);
        PairChartFundingRateInternal? days = await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1d", null), CancellationToken.None);

        Assert.That(hours!.Payments, Is.EqualTo(history.Payments.Select(payment => payment.Time)));
        Assert.That(hours.Payments[^1], Is.EqualTo(Now.AddHours(-2)));
        var today = new DateTimeOffset(Now.Date, TimeSpan.Zero);
        // The payments from 00:00 three days back: three a day, one mark a day.
        Assert.That(days!.Payments, Is.EqualTo(new[] { today.AddDays(-2), today.AddDays(-1), today }));
        Assert.That(history.Reads.Where(read => read.Kind == "payments").First(), Is.EqualTo(("payments", Now - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), Now.AddHours(1))), "the payments of the window of the page");
    }

    [Test]
    public async Task A_page_before_reads_the_window_of_its_candles_and_a_page_is_kept_60_seconds()
    {
        var history = new FundingHistory([]);
        var clock = new FakeTimeProvider(Now);
        GetPairChartFundingRateQueryHandler handler = ChartHandler(history, clock);
        DateTimeOffset before = Now.AddDays(-20);

        await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", before), CancellationToken.None);
        clock.Advance(TimeSpan.FromSeconds(59));
        await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1h", before), CancellationToken.None);

        Assert.That(history.Reads.Where(read => read.Kind == "rates"), Is.EqualTo(new[] { ("rates", before - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), before) }));
        Assert.That(history.Reads.Where(read => read.Kind == "payments"), Is.EqualTo(new[] { ("payments", before - (TimeSpan.FromHours(1) * GetPairChartQueryHandler.Page), before) }));
        Assert.That(async () => await handler.Handle(new GetPairChartFundingRateQuery("SOLUSDT", "1m", null), CancellationToken.None), Throws.InstanceOf<IdeasRequestException>());
    }

    // Spec pair-indicators «OI свечами»: the page of the open interest has its candles, the line drawn from their closes.
    [Test]
    public async Task The_open_interest_of_a_page_is_its_candles()
    {
        var candle = new OpenInterestCandle(Now.AddHours(-1), 1.10m, 1.16m, 1.08m, 1.14m);
        var history = new FundingHistory([]) { InterestCandles = [candle] };
        var clock = new FakeTimeProvider(Now);
        var handler = new GetPairOpenInterestQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock);

        PairOpenInterestInternal? interest = await handler.Handle(new GetPairOpenInterestQuery("SOLUSDT", "1h", null), CancellationToken.None);

        Assert.That(interest!.OpenInterest, Is.EqualTo(new[] { candle }));
    }

    private static GetPairFundingQueryHandler Handler(IRecentHistory history, decimal? rate = null, FakeTimeProvider? clock = null, DateTimeOffset? nextFunding = null)
    {
        clock ??= new FakeTimeProvider(Now);
        var market = new MemoryMarketPairRepository();
        market.ReplaceAsync([new MarketPair("SOLUSDT", 238.42m, null, null, null, null, null, null, rate, nextFunding, Now)], CancellationToken.None).GetAwaiter().GetResult();
        return new GetPairFundingQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, market, clock, new AnswerMemory(clock));
    }

    private static GetPairFundingPaymentsQueryHandler PaymentsHandler(IRecentHistory history, FakeTimeProvider? clock = null)
    {
        clock ??= new FakeTimeProvider(Now);
        return new GetPairFundingPaymentsQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock));
    }

    private static GetPairChartFundingRateQueryHandler ChartHandler(IRecentHistory history, FakeTimeProvider clock)
    {
        return new GetPairChartFundingRateQueryHandler(new ChartPairs(new ChartPairsTests.CountedCatalog("SOLUSDT"), clock), history, clock, new AnswerMemory(clock));
    }

    // The hourly candles closed in [from, to), each opening at 100 plus its hours since the epoch of the year, by 0.01.
    private static List<HistoryCandle> Hours(DateTimeOffset from, DateTimeOffset to)
    {
        List<HistoryCandle> candles = [];
        for (var time = new DateTimeOffset(from.UtcTicks - (from.UtcTicks % TimeSpan.TicksPerHour), TimeSpan.Zero); time + TimeSpan.FromHours(1) <= to; time += TimeSpan.FromHours(1))
        {
            candles.Add(Candle(time, OpenOf(time)));
        }

        return candles;
    }

    private static decimal OpenOf(DateTimeOffset hour)
    {
        return 100m + ((decimal)(hour - new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).TotalHours / 100m);
    }

    private static HistoryCandle Candle(DateTimeOffset open, decimal price)
    {
        string text = price.ToString(CultureInfo.InvariantCulture);
        return new HistoryCandle(open, text, text, text, text, "1", null, null);
    }

    private static HistoryPayment Payment(DateTimeOffset time, decimal rate)
    {
        return new HistoryPayment(time, rate.ToString(CultureInfo.InvariantCulture));
    }

    // A payment of `rate` every 8 hours from `from` to now.
    private static List<HistoryPayment> Every(DateTimeOffset from, decimal rate)
    {
        List<HistoryPayment> payments = [];
        var start = new DateTimeOffset(from.UtcTicks - (from.UtcTicks % Eight.Ticks), TimeSpan.Zero);
        for (DateTimeOffset time = start < from ? start + Eight : start; time <= Now; time += Eight)
        {
            payments.Add(Payment(time, rate));
        }

        return payments;
    }

    // The payments, the rates and the candles of open interest as the service keeps them; it records the reads.
    private sealed class FundingHistory(IReadOnlyList<HistoryPayment> payments) : IRecentHistory
    {
        public IReadOnlyList<HistoryPayment> Payments => payments;

        public List<(string Kind, DateTimeOffset From, DateTimeOffset To)> Reads { get; } = [];

        public IReadOnlyList<FundingRatePoint> Rates { get; init; } = [];

        public IReadOnlyList<OpenInterestCandle> InterestCandles { get; init; } = [];

        public IReadOnlyList<HistoryCandle> HourCandles { get; init; } = [];

        public IReadOnlyList<HistoryCandle> MinuteCandles { get; init; } = [];

        public Exception? CandlesFailure { get; init; }

        public bool CandlesLoading { get; init; }

        public Exception? Failure { get; set; }

        public bool Loading { get; init; }

        public Task<RecentRead<HistoryPayment>> Funding(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation)
        {
            Reads.Add(("payments", from, to));
            if (Failure is not null)
            {
                throw Failure;
            }

            return Task.FromResult(Loading
                ? RecentRead<HistoryPayment>.StillLoading
                : new RecentRead<HistoryPayment>(Loading: false, [.. payments.Where(payment => payment.Time >= from && payment.Time < to).OrderBy(payment => payment.Time)]));
        }

        public Task<RecentRead<FundingRatePoint>> FundingRates(string instrumentId, TimeSpan interval, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            Reads.Add(("rates", from, to));
            return Task.FromResult(new RecentRead<FundingRatePoint>(
                Loading: false,
                [
                    .. Rates
                        .Where(point => point.Time >= from && point.Time < to)
                        .GroupBy(point => new DateTimeOffset(point.Time.UtcTicks - (point.Time.UtcTicks % interval.Ticks), TimeSpan.Zero))
                        .OrderBy(group => group.Key)
                        .Select(group => group.MaxBy(point => point.Time)! with { Time = group.Key })
                ]));
        }

        public Task<RecentRead<OpenInterestCandle>> OpenInterestCandles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            return Task.FromResult(new RecentRead<OpenInterestCandle>(Loading: false, InterestCandles));
        }

        // The newest `limit` candles closed by `before`, oldest first, as the service gives them.
        public Task<RecentRead<HistoryCandle>> Candles(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            Reads.Add(($"candles-{(interval == TimeSpan.FromHours(1) ? "1h" : interval == TimeSpan.FromMinutes(1) ? "1m" : interval.ToString())}", before - (interval * limit), before));
            if (CandlesFailure is not null)
            {
                throw CandlesFailure;
            }

            if (CandlesLoading)
            {
                return Task.FromResult(RecentRead<HistoryCandle>.StillLoading);
            }

            IReadOnlyList<HistoryCandle> candles = interval == TimeSpan.FromHours(1) ? HourCandles : interval == TimeSpan.FromMinutes(1) ? MinuteCandles : [];
            return Task.FromResult(new RecentRead<HistoryCandle>(Loading: false, [.. candles.Where(candle => candle.OpenTime + interval <= before).OrderBy(candle => candle.OpenTime).TakeLast(limit)]));
        }

        public Task<RecentRead<HistoryCandle>> ShareCandles(string instrumentId, TradingCalendar calendar, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterest(string instrumentId, TimeSpan interval, DateTimeOffset before, int limit, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<OpenInterestPoint>> OpenInterestPoints(string instrumentId, TimeSpan interval, DateTimeOffset before, int count, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }

        public Task<RecentRead<LongShortPoint>> LongShortPoints(string instrumentId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellation, IReadSteps? steps = null)
        {
            throw new NotSupportedException();
        }
    }
}
