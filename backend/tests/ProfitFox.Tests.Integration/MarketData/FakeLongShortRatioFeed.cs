using Google.Protobuf.WellKnownTypes;

using Grpc.Core;

using ProfitFox.Infrastructure.Clients.MarketData.Protos;

namespace ProfitFox.Tests.Integration.MarketData;

/// <summary>
///     The long/short ratio of the fake market-data service (change redesign-pair-page, task 6.1): as the real service, the
///     stored points of past days by <c>History</c> — the coverage of every instrument first, then a point every 5 minutes of
///     58.12 % longs and 41.88 % shorts —; a window that ends after the start of the current UTC day is refused, and an
///     instrument of <see cref="FakeMarketData.NoLongShort" /> has no points and no coverage.
/// </summary>
public sealed class FakeLongShortRatioFeed(FakeMarketData data) : LongShortRatioFeed.LongShortRatioFeedBase
{
    private static readonly TimeSpan Step = TimeSpan.FromMinutes(5);

    public override async Task History(LongShortRatioHistoryRequest request, IServerStreamWriter<LongShortRatioHistoryItem> responseStream, ServerCallContext context)
    {
        lock (data.LongShortRequests)
        {
            data.LongShortRequests.Add(request);
        }

        if (data.Failure is { } failure)
        {
            throw new RpcException(new Status(failure, "the fake service is stopping"));
        }

        if (request.To.ToDateTimeOffset() <= request.From.ToDateTimeOffset())
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "the window must end after it starts"));
        }

        data.CheckPastDays(request.To);
        List<InstrumentCoverage> coverages =
        [
            .. request.InstrumentIds.Order(StringComparer.Ordinal)
                .Select(id => data.NoLongShort.Contains(id) ? new InstrumentCoverage { InstrumentId = id } : FakeMarketData.CoverageOf(id, request.From, request.To))
        ];
        foreach (InstrumentCoverage coverage in coverages)
        {
            await responseStream.WriteAsync(new LongShortRatioHistoryItem { Coverage = coverage });
        }

        IEnumerable<(DateTimeOffset Time, string Id)> points = coverages
            .SelectMany(coverage => coverage.Ranges.SelectMany(range => Times(range.From.ToDateTimeOffset(), range.Until.ToDateTimeOffset()).Select(time => (time, coverage.InstrumentId))))
            .OrderBy(point => point.Item1)
            .ThenBy(point => point.Item2, StringComparer.Ordinal);
        foreach ((DateTimeOffset time, string id) in points)
        {
            await responseStream.WriteAsync(new LongShortRatioHistoryItem
            {
                Point = new LongShortRatioUpdate { InstrumentId = id, Time = Timestamp.FromDateTimeOffset(time), Long = "0.5812", Short = "0.4188" }
            });
        }
    }

    private static IEnumerable<DateTimeOffset> Times(DateTimeOffset from, DateTimeOffset until)
    {
        long ticks = from.UtcTicks % Step.Ticks;
        for (DateTimeOffset time = ticks == 0 ? from : from.AddTicks(Step.Ticks - ticks); time < until; time += Step)
        {
            yield return time;
        }
    }
}
