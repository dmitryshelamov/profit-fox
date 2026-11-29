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
///     process and read again once an hour; a read that fails keeps the calendar read before and writes a warning. Bybit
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

    // How far after today the days are asked: the service knows about a week ahead and leaves out what it does not know.
    private static readonly TimeSpan Ahead = TimeSpan.FromDays(14);

    private static readonly TradingCalendar Empty = new TradingCalendar([]);

    private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
    private TradingCalendar? _calendar;
    private DateTimeOffset _readAt;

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
        if (_calendar is { } fresh && now - _readAt < Refresh)
        {
            return fresh;
        }

        await _gate.WaitAsync(cancellation);
        try
        {
            if (_calendar is { } read && now - _readAt < Refresh)
            {
                return read;
            }

            try
            {
                _calendar = await Read(now, cancellation);
            }
            catch (HistoryUnavailableException exception) when (_calendar is not null)
            {
                logger?.LogWarning(exception, "The trading schedule of tinvest was not read again: {Reason}. The calendar read at {ReadAt:O} is kept.", exception.Reason, _readAt);
            }

            // A failed read is asked again in an hour too: the calendar before it still counts.
            _readAt = now;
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
        // Windows of 366 days that share their last day with the next one: whether the service counts «to» in or not, no day
        // falls between two windows.
        for (DateOnly start = from; start <= until; start = start.AddDays(MaxDays - 1))
        {
            DateOnly end = start.AddDays(MaxDays - 1) < until ? start.AddDays(MaxDays - 1) : until;
            days.AddRange(Parse(await Answer(start, end, cancellation)));
            if (end == until)
            {
                break;
            }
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
    ///     The days of an answer: a list of days, or an object with the list in <c>days</c>. A day without
    ///     <c>mainSession</c> or with null there has no main session.
    /// </summary>
    /// <exception cref="HistoryUnavailableException">The answer is not a schedule.</exception>
    public static IReadOnlyList<TradingDay> Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            JsonElement items = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("days", out JsonElement listed) ? listed : root;
            List<TradingDay> days = [];
            foreach (JsonElement item in items.EnumerateArray())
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
