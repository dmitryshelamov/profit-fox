using System.Globalization;
using System.Text.Json;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Infrastructure.Clients.MarketData;

/// <summary>
///     The trading calendar from the schedule of the market-data service (change add-moex-shares, design.md, decision 3; spec
///     trading-calendar «Расписание основной сессии», «День без расписания»): <c>GET api/trading-schedule/tinvest?from=&amp;to=</c>
///     by days, each <c>{ date, mainSession: { start, end, closingAuctionEnd } | null, source }</c> with moments of UTC; a day
///     the service does not know is not in the answer, and the calendar does not know it either. The days are read from the
///     start of the history of shares to two weeks after today in windows of at most 366 days, kept in the memory of the
///     process and read again once an hour — after a minute while it does not know today — ; a read that fails keeps the
///     calendar read before, writes a warning once and is tried again after a minute (second round, finding 6). Bybit
///     trades round the clock and asks nothing; with the shares off the calendar of T-Invest knows no day and the service is
///     not asked.
/// </summary>
public sealed class TradingScheduleClient(HttpClient http, TInvestSettings settings, TimeProvider time, ILogger? logger = null) : ITradingCalendarProvider
{
    /// <summary>
    ///     The longest window the service gives in one answer.
    /// </summary>
    public const int MaxDays = 366;

    /// <summary>
    ///     How long a read calendar is used before it is read again.
    /// </summary>
    public static readonly TimeSpan Refresh = TimeSpan.FromHours(1);

    /// <summary>
    ///     How soon a calendar is read again when the read failed or the calendar does not know today (second round,
    ///     finding 6): the minutes of today wait for it.
    /// </summary>
    public static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);

    // How far after today the days are asked: the service knows about a week ahead and leaves out what it does not know.
    private static readonly TimeSpan Ahead = TimeSpan.FromDays(14);

    private static readonly TradingCalendar Empty = new TradingCalendar([]);

    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private TradingCalendar? _calendar;
    private DateTimeOffset _readAt;
    private DateTimeOffset _freshUntil;
    private bool _failing;

    public async ValueTask<TradingCalendar> Get(Exchange exchange, CancellationToken cancellation)
    {
        if (exchange == Exchange.Bybit)
        {
            return TradingCalendar.Always;
        }

        if (!settings.Enabled)
        {
            return Empty;
        }

        DateTimeOffset now = time.GetUtcNow();
        if (_calendar is { } fresh && now < _freshUntil)
        {
            return fresh;
        }

        await _gate.WaitAsync(cancellation);
        try
        {
            if (_calendar is { } read && now < _freshUntil)
            {
                return read;
            }

            try
            {
                _calendar = await Read(now, cancellation);
                _readAt = now;
                _failing = false;
                // A calendar that does not know today is read again soon: the service may not know today before its first
                // read of the day.
                _freshUntil = now + (_calendar.Knows(TradingCalendar.DayOf(now)) ? Refresh : Retry);
            }
            catch (HistoryUnavailableException exception) when (_calendar is not null)
            {
                if (!_failing)
                {
                    logger?.LogWarning(exception, "The trading schedule of tinvest was not read again: {Reason}. The calendar read at {ReadAt:O} is kept.", exception.Reason, _readAt);
                }

                // The calendar before still counts; the read is tried again soon, and written once until it succeeds.
                _failing = true;
                _freshUntil = now + Retry;
            }

            return _calendar!;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<TradingCalendar> Read(DateTimeOffset now, CancellationToken cancellation)
    {
        DateOnly from = TradingCalendar.DayOf(settings.HistoryStartAt(now));
        DateOnly until = TradingCalendar.DayOf(now + Ahead);
        List<TradingDay> days = [];
        // «from» and «to» are both in the answer: windows of 366 days, each starting the day after the one before.
        for (DateOnly start = from; start <= until; start = start.AddDays(MaxDays))
        {
            DateOnly end = start.AddDays(MaxDays - 1) < until ? start.AddDays(MaxDays - 1) : until;
            days.AddRange(Parse(await Answer(start, end, cancellation)));
        }

        return new TradingCalendar(days);
    }

    private async Task<string> Answer(DateOnly from, DateOnly to, CancellationToken cancellation)
    {
        string request = $"api/trading-schedule/tinvest?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        try
        {
            using HttpResponseMessage response = await http.GetAsync(request, cancellation);
            if (!response.IsSuccessStatusCode)
            {
                string reason = $"The market-data service answered {(int)response.StatusCode} to the trading schedule";
                throw new HistoryUnavailableException(reason, reason: reason);
            }

            return await response.Content.ReadAsStringAsync(cancellation);
        }
        catch (HttpRequestException exception)
        {
            const string Reason = "The trading schedule of the market-data service did not answer";
            throw new HistoryUnavailableException($"{Reason}.", exception, reason: Reason);
        }
        catch (TaskCanceledException exception) when (!cancellation.IsCancellationRequested)
        {
            const string Reason = "The trading schedule of the market-data service did not answer in time";
            throw new HistoryUnavailableException($"{Reason}.", exception, reason: Reason);
        }
    }

    /// <summary>
    ///     The days of an answer: a list of <c>{ date: yyyy-MM-dd, mainSession: { start, end, closingAuctionEnd } | null,
    ///     source }</c> with moments of UTC (<c>+00:00</c>). A day with null in <c>mainSession</c> has no main session.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a schedule.</exception>
    public static IReadOnlyList<TradingDay> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            List<TradingDay> days = [];
            foreach (JsonElement item in document.RootElement.EnumerateArray())
            {
                var date = DateOnly.ParseExact(item.GetProperty("date").GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture);
                MainSession? session = null;
                if (item.TryGetProperty("mainSession", out JsonElement main) && main.ValueKind == JsonValueKind.Object)
                {
                    session = new MainSession(Moment(main, "start"), Moment(main, "end"), Moment(main, "closingAuctionEnd"));
                }

                days.Add(new TradingDay(date, session));
            }

            return days;
        }
        catch (Exception exception) when (exception is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            const string Reason = "The trading schedule of the market-data service is not a schedule";
            throw new HistoryUnavailableException($"{Reason}: {exception.Message}", exception, reason: Reason);
        }
    }

    private static DateTimeOffset Moment(JsonElement session, string name)
    {
        return DateTimeOffset.Parse(session.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }
}
