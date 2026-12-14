using System.Globalization;
using System.Text.Json;

using Microsoft.AspNetCore.Http;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     A day of the trading schedule of the fake service (change add-moex-shares), answered as the contract of
///     <c>add-trading-schedule</c> gives it: <c>{ date, mainSession: { start, end, closingAuctionEnd } | null, source, venue }</c>
///     — a day of the calendar of the service, as the real one answers it on 2026-11-30, has <c>venue</c> null (change
///     add-moex-ideas, the check on the real service)
///     with moments of UTC written <c>+00:00</c>; «from» and «to» are both in the answer; a window of more than 366 days is refused, and a day the service does not know is not in the
///     answer.
/// </summary>
public sealed record FakeScheduleDay(TradingDay Day)
{
    public static async Task<IResult> Answer(FakeMarketData data, HttpRequest request)
    {
        lock (data)
        {
            data.ScheduleQueries.Add($"{request.Path}{request.QueryString}");
        }

        if (data.ScheduleGate is { } gate)
        {
            await gate.Task;
        }

        if (data.ScheduleFailure is { } failure)
        {
            return Results.StatusCode(failure);
        }

        if (!DateOnly.TryParseExact(request.Query["from"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly from)
            || !DateOnly.TryParseExact(request.Query["to"], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly to)
            || to < from
            || to.DayNumber - from.DayNumber + 1 > 366)
        {
            return Results.BadRequest("from and to are dates, at most 366 days");
        }

        FakeScheduleDay[] days;
        lock (data)
        {
            days = [.. data.Schedule.Where(day => day.Day.Date >= from && day.Day.Date <= to)];
        }

        return Results.Text(JsonSerializer.Serialize(days.Select(day => new
        {
            date = day.Day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            mainSession = day.Day.Session is { } session
                ? new { start = Stamp(session.Start), end = Stamp(session.End), closingAuctionEnd = Stamp(session.ClosingAuctionEnd) }
                : null,
            source = "calendar",
            venue = (string?)null
        })), "application/json");
    }

    private static string Stamp(DateTimeOffset moment)
    {
        return moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'+00:00'", CultureInfo.InvariantCulture);
    }
}
