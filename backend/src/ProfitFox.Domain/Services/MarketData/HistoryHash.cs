using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using ProfitFox.Domain.ValueObjects.MarketData;

namespace ProfitFox.Domain.Services.MarketData;

/// <summary>
///     The hash of everything a run read (spec market-history): every read with its coverage and items, field by field in
///     the order they came. Covered history never changes, so reading the same windows again gives the same hash.
/// </summary>
public sealed class HistoryHash : IDisposable
{
    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    public void Add(string instrumentId, TimeSpan interval, HistoryRead<HistoryCandle> read)
    {
        Line("candles", instrumentId, ((long)interval.TotalMinutes).ToString(CultureInfo.InvariantCulture));
        AddCoverage(read.Coverage);
        foreach (HistoryCandle candle in read.Items)
        {
            Line(Ticks(candle.OpenTime), candle.Open, candle.High, candle.Low, candle.Close, candle.Volume, candle.Turnover ?? "", candle.BuyVolume ?? "");
        }
    }

    public void Add(string instrumentId, HistoryRead<HistoryPayment> read)
    {
        Line("funding", instrumentId);
        AddCoverage(read.Coverage);
        foreach (HistoryPayment payment in read.Items)
        {
            Line(Ticks(payment.Time), payment.Rate);
        }
    }

    /// <summary>
    ///     The points of open interest of a read (change add-idea-score, spec market-history «Граф с узлом OI»): read only for a
    ///     graph with the node «OI», so the hash of a run without it is the one it was.
    /// </summary>
    public void Add(string instrumentId, HistoryRead<OpenInterestPoint> read)
    {
        Line("open-interest", instrumentId);
        AddCoverage(read.Coverage);
        foreach (OpenInterestPoint point in read.Items)
        {
            Line(Ticks(point.Time), point.Value.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    ///     The days of the trading calendar of a run of shares within [<paramref name="from" />, <paramref name="to" />)
    ///     (change add-moex-shares, spec market-history «Расписание в хэше прочитанного»): a change of the schedule of a day
    ///     changes the hash. A run of pairs adds none, so its hash is the one it was.
    /// </summary>
    public void Add(TradingCalendar calendar, DateTimeOffset from, DateTimeOffset to)
    {
        Line("calendar");
        DateOnly first = TradingCalendar.DayOf(from);
        DateOnly last = TradingCalendar.DayOf(to);
        foreach (TradingDay day in calendar.Days.Where(day => day.Date >= first && day.Date <= last))
        {
            string date = day.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (day.Session is { } session)
            {
                Line(date, Ticks(session.Start), Ticks(session.End), Ticks(session.ClosingAuctionEnd));
            }
            else
            {
                Line(date);
            }
        }
    }

    public string Result()
    {
        return Convert.ToHexStringLower(_hash.GetCurrentHash());
    }

    public void Dispose()
    {
        _hash.Dispose();
    }

    private void AddCoverage(IReadOnlyList<TimeRange> coverage)
    {
        Line([.. coverage.SelectMany(range => new[] { Ticks(range.From), Ticks(range.Until) }).Prepend("coverage")]);
    }

    private void Line(params string[] fields)
    {
        _hash.AppendData(Encoding.UTF8.GetBytes(string.Join('\u001f', fields) + "\n"));
    }

    private static string Ticks(DateTimeOffset time)
    {
        return time.UtcTicks.ToString(CultureInfo.InvariantCulture);
    }
}
