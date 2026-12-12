using ProfitFox.Domain.Services.MarketData;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Tests.Unit.Domain.Services.MarketData;

/// <summary>
///     Change add-pair-order-book, task 1.1: the counts of the tab «Стакан» (spec pair-order-book «Наименьший размер стены»,
///     «Плитки перевеса и ближайших стен», «Плитки крупнейшей стены и числа стен», «Статус стены»).
/// </summary>
public sealed class OrderBookTabsTests
{
    private static readonly DateTimeOffset Now = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero);

    // Scenario «Ступени SOLUSDT».
    [Test]
    public void The_steps_of_SOLUSDT_are_the_threshold_times_1_2_5_and_10_on_two_digits_and_the_first_is_chosen()
    {
        OrderBookTab tab = OrderBookTabs.Of(Book(812_400m, []), multiplier: null, lastHour: null);

        Assert.That(tab.Steps, Is.EqualTo(new[] { new BookStep(1, 810_000m), new BookStep(2, 1_600_000m), new BookStep(5, 4_100_000m), new BookStep(10, 8_100_000m) }));
        Assert.That((tab.Step, tab.MinSize), Is.EqualTo((1, 810_000m)));
    }

    [Test]
    public void A_multiplier_outside_the_four_chooses_the_first_step()
    {
        OrderBookTab tab = OrderBookTabs.Of(Book(812_400m, []), multiplier: 3, lastHour: null);

        Assert.That((tab.Step, tab.MinSize), Is.EqualTo((1, 810_000m)));
    }

    // Scenario «Подняли ступень».
    [Test]
    public void A_higher_step_leaves_out_the_smaller_walls_of_the_tiles_and_the_table()
    {
        OrderBookNow book = Book(812_400m, [Wall(BookSide.Ask, 240m, 900_000m), Wall(BookSide.Ask, 243m, 1_700_000m), Wall(BookSide.Bid, 233m, 3_100_000m)]);

        OrderBookTab tab = OrderBookTabs.Of(book, multiplier: 2, lastHour: null);

        Assert.That(tab.MinSize, Is.EqualTo(1_600_000m));
        Assert.That(tab.Tiles!.Open, Is.EqualTo(2));
        Assert.That(tab.Walls.Select(row => row.Wall.Price), Is.EqualTo(new[] { 243m, 233m }));
    }

    // Scenario «Перевес покупок».
    [Test]
    public void The_shares_of_the_walls_are_whole_percents_of_their_sums()
    {
        OrderBookNow book = Book(500_000m, [Wall(BookSide.Ask, 240m, 3_400_000m), Wall(BookSide.Bid, 236m, 2_000_000m), Wall(BookSide.Bid, 233m, 3_600_000m)]);

        BookTiles tiles = OrderBookTabs.Of(book, 1, null).Tiles!;

        Assert.That((tiles.BidShare, tiles.AskShare), Is.EqualTo((62, 38)));
        Assert.That(tiles.BidSum, Is.EqualTo(5_600_000m).Within(0.01m));
        Assert.That(tiles.AskSum, Is.EqualTo(3_400_000m).Within(0.01m));
    }

    // Scenario «Ближайшая стена продаж».
    [Test]
    public void The_nearest_ask_is_the_closest_to_the_price_with_its_distance_and_size()
    {
        OrderBookNow book = Book(750_000m, [Wall(BookSide.Ask, 243m, 1_100_000m), Wall(BookSide.Ask, 240m, 800_000m)]);

        BookWallRow nearest = OrderBookTabs.Of(book, 1, null).Tiles!.NearestAsk!;

        Assert.That(nearest.Wall.Price, Is.EqualTo(240m));
        Assert.That(nearest.Distance, Is.EqualTo((240m - 238.42m) / 238.42m).Within(0.000001m));
        Assert.That(Math.Round(nearest.Distance!.Value * 100, 1), Is.EqualTo(0.7m));
        Assert.That(nearest.Size, Is.EqualTo(800_000m).Within(0.01m));
    }

    // Scenario «Стен покупок нет».
    [Test]
    public void Without_bids_the_nearest_bid_is_empty_and_the_shares_are_0_to_100()
    {
        OrderBookNow book = Book(750_000m, [Wall(BookSide.Ask, 240m, 800_000m)]);

        BookTiles tiles = OrderBookTabs.Of(book, 1, null).Tiles!;

        Assert.That(tiles.NearestBid, Is.Null);
        Assert.That((tiles.BidShare, tiles.AskShare), Is.EqualTo((0, 100)));
    }

    [Test]
    public void Without_walls_the_shares_are_empty()
    {
        BookTiles tiles = OrderBookTabs.Of(Book(750_000m, []), 1, null).Tiles!;

        Assert.That((tiles.BidShare, tiles.AskShare, tiles.Open, tiles.Largest), Is.EqualTo(((int?)null, (int?)null, 0, (BookWallRow?)null)));
    }

    // Scenario «Крупнейшая стена».
    [Test]
    public void The_largest_wall_tells_its_side_price_size_and_how_long_it_stands()
    {
        OrderBookNow book = Book(750_000m, [Wall(BookSide.Ask, 240m, 800_000m), Wall(BookSide.Bid, 233m, 3_100_000m, Now.AddHours(-26)), Wall(BookSide.Bid, 236m, 1_600_000m)]);

        BookWallRow largest = OrderBookTabs.Of(book, 1, null).Tiles!.Largest!;

        Assert.That((largest.Wall.Side, largest.Wall.Price, largest.Seconds), Is.EqualTo((BookSide.Bid, 233m, 26L * 3600)));
        Assert.That(largest.Size, Is.EqualTo(3_100_000m).Within(0.01m));
    }

    // Scenario «Движение за час».
    [Test]
    public void The_last_hour_counts_the_walls_that_started_and_those_that_ended_cancelled()
    {
        List<BookWall> open = [.. Enumerable.Range(0, 14).Select(index => Wall(index % 2 == 0 ? BookSide.Ask : BookSide.Bid, index % 2 == 0 ? 240m + index : 236m - index, 900_000m, Now.AddHours(-3)))];
        List<BookWall> lastHour =
        [
            .. Enumerable.Range(0, 3).Select(index => Wall(BookSide.Ask, 250m + index, 900_000m, Now.AddMinutes(-10 - index))),
            Ended(Wall(BookSide.Bid, 230m, 900_000m, Now.AddMinutes(-40)), Now.AddMinutes(-20), WallEnd.Cancelled),
            Ended(Wall(BookSide.Bid, 229m, 900_000m, Now.AddMinutes(-50)), Now.AddMinutes(-30), WallEnd.Filled),
            Ended(Wall(BookSide.Ask, 255m, 900_000m, Now.AddHours(-5)), Now.AddMinutes(-5), WallEnd.Cancelled),
            Ended(Wall(BookSide.Ask, 256m, 900_000m, Now.AddHours(-5)), Now.AddHours(-2), WallEnd.Cancelled),
            Wall(BookSide.Ask, 260m, 900_000m, Now.AddHours(-2))
        ];

        BookTiles tiles = OrderBookTabs.Of(Book(750_000m, open), 1, lastHour).Tiles!;

        Assert.That((tiles.Open, tiles.PlacedLastHour, tiles.CancelledLastHour), Is.EqualTo((14, 5, 2)));
    }

    [Test]
    public void The_last_hour_counts_only_walls_placed_at_least_at_the_step()
    {
        List<BookWall> lastHour = [Wall(BookSide.Ask, 250m, 2_000_000m, Now.AddMinutes(-10)), Wall(BookSide.Ask, 251m, 900_000m, Now.AddMinutes(-10))];

        BookTiles tiles = OrderBookTabs.Of(Book(812_400m, []), 2, lastHour).Tiles!;

        Assert.That(tiles.PlacedLastHour, Is.EqualTo(1));
    }

    [Test]
    public void Without_the_history_of_the_hour_the_counts_of_the_hour_are_empty()
    {
        BookTiles tiles = OrderBookTabs.Of(Book(750_000m, []), 1, lastHour: null).Tiles!;

        Assert.That((tiles.PlacedLastHour, tiles.CancelledLastHour), Is.EqualTo(((int?)null, (int?)null)));
    }

    // Requirement «Таблица «Стены стакана»»: from the farthest ask to the farthest bid, the gap between the nearest ones.
    [Test]
    public void The_walls_go_from_the_farthest_ask_to_the_farthest_bid_with_the_gap_between_the_nearest()
    {
        OrderBookNow book = Book(750_000m, [Wall(BookSide.Bid, 236m, 900_000m), Wall(BookSide.Ask, 240m, 900_000m), Wall(BookSide.Bid, 230m, 900_000m), Wall(BookSide.Ask, 246.5m, 900_000m)]);

        OrderBookTab tab = OrderBookTabs.Of(book, 1, null);

        Assert.That(tab.Walls.Select(row => row.Wall.Price), Is.EqualTo(new[] { 246.5m, 240m, 236m, 230m }));
        Assert.That(Math.Round(tab.Gap!.Value * 100, 1), Is.EqualTo(1.7m));
    }

    // Requirement «Полоса «Глубина стакана»»: four bands; a band the book does not reach on a side shows the reach.
    [Test]
    public void A_band_past_the_reach_of_a_side_shows_the_reach_and_the_tab_has_four_bands()
    {
        OrderBookNow book = Book(750_000m, []) with
        {
            BidReach = 0.0021m,
            AskReach = 0.0023m,
            Bands = [new BookBand(0.25m, 100m, 120m), new BookBand(0.5m, null, null), new BookBand(1m, null, null), new BookBand(2m, null, null), new BookBand(5m, null, null)]
        };

        OrderBookTab tab = OrderBookTabs.Of(book, 1, null);

        Assert.That(tab.Bands.Select(band => band.Percent), Is.EqualTo(new[] { 0.5m, 1m, 2m, 5m }));
        Assert.That(tab.Bands.Select(band => band.Reach), Is.All.EqualTo(0.0021m));
    }

    [Test]
    public void A_band_the_book_reaches_has_its_numbers_and_no_reach()
    {
        OrderBookNow book = Book(750_000m, []) with { Bands = [new BookBand(1m, 11_460_000m, 21_400_000m)] };

        BookBandView band = OrderBookTabs.Of(book, 1, null).Bands.Single(item => item.Percent == 1m);

        Assert.That((band.Bid, band.Ask, band.Reach), Is.EqualTo(((decimal?)11_460_000m, (decimal?)21_400_000m, (decimal?)null)));
    }

    // Requirement «Вкладка без книги», scenario «Первый час сбора»: without a threshold, bands only.
    [Test]
    public void A_book_without_a_threshold_has_bands_but_no_steps_tiles_or_walls()
    {
        OrderBookNow book = Book(750_000m, []) with { WallThreshold = null, Bands = [new BookBand(1m, 1m, 2m)] };

        OrderBookTab tab = OrderBookTabs.Of(book, 1, null);

        Assert.That((tab.Steps.Count, tab.Tiles, tab.Walls.Count, tab.MinSize), Is.EqualTo((0, (BookTiles?)null, 0, (decimal?)null)));
        Assert.That(tab.Bands, Has.Count.EqualTo(4));
    }

    // Requirement «Статус стены».
    [TestCase(null, WallStatus.Standing)]
    [TestCase(WallEnd.Filled, WallStatus.Filled)]
    [TestCase(WallEnd.Cancelled, WallStatus.Cancelled)]
    [TestCase(WallEnd.OutOfView, WallStatus.OutOfView)]
    [TestCase(WallEnd.Lost, WallStatus.Lost)]
    public void The_status_of_a_wall_is_its_end(WallEnd? end, WallStatus status)
    {
        BookWall wall = Wall(BookSide.Ask, 240m, 800_000m) with { End = end, EndedAt = end is null ? null : Now };

        Assert.That(OrderBookTabs.Status(wall), Is.EqualTo(status));
    }

    // Scenario «Снятая стена» (owner's word 2026-12-12 «Да, показывать»): an ended wall shows what remained of its order
    // below the size of a wall when it ended, as the service tells it; placed = remaining + filled + cancelled.
    [Test]
    public void A_cancelled_wall_is_cancelled_and_shows_what_remained_of_it()
    {
        var wall = new BookWall(BookSide.Ask, 241.5m, Now.AddHours(-2), Now.AddHours(-1), WallEnd.Cancelled, 2_000_000m / 241.5m, 100_000m / 241.5m, 100_000m / 241.5m, 1_800_000m / 241.5m, 3);

        BookWallRow row = OrderBookTabs.Row(wall, 238.42m, Now);

        Assert.That(row.Status, Is.EqualTo(WallStatus.Cancelled));
        Assert.That(row.Wall.Remaining, Is.EqualTo(100_000m / 241.5m));
        Assert.That(row.RemainingUsd, Is.EqualTo(100_000m).Within(0.01m));
        Assert.That(row.PlacedUsd, Is.EqualTo(row.RemainingUsd + row.FilledUsd + row.CancelledUsd).Within(0.01m));
        Assert.That(row.Size, Is.EqualTo(2_000_000m).Within(0.01m), "the size of an ended wall is what was placed");
        Assert.That(row.Seconds, Is.EqualTo(3600));
    }

    // Scenario «Потерянная стена».
    [Test]
    public void A_lost_wall_is_lost()
    {
        BookWall wall = Ended(Wall(BookSide.Bid, 233m, 900_000m, Now.AddHours(-3)), Now.AddHours(-1), WallEnd.Lost);

        Assert.That(OrderBookTabs.Row(wall, 238.42m, Now).Status, Is.EqualTo(WallStatus.Lost));
    }

    // Requirement «Наименьший размер стены»: an open wall is sized by what remains, an ended one by what was placed.
    [Test]
    public void An_open_wall_is_sized_by_what_remains()
    {
        var wall = new BookWall(BookSide.Bid, 233m, Now.AddHours(-1), null, null, 3_400_000m / 233m, 3_100_000m / 233m, 300_000m / 233m, 0m, 12);

        BookWallRow row = OrderBookTabs.Row(wall, 238.42m, Now);

        Assert.That(row.Size, Is.EqualTo(3_100_000m).Within(0.01m));
        Assert.That((row.Status, row.Seconds), Is.EqualTo((WallStatus.Standing, 3600L)));
        Assert.That(row.Distance, Is.LessThan(0m));
    }

    private static OrderBookNow Book(decimal threshold, IReadOnlyList<BookWall> walls)
    {
        return new OrderBookNow(Now, 238.41m, 238.43m, 0.00008m, 0.0001m, 0.0001m, null, null, [new BookBand(1m, 11_460_000m, 21_400_000m)], threshold, walls);
    }

    private static BookWall Wall(BookSide side, decimal price, decimal usd, DateTimeOffset? started = null)
    {
        decimal coins = usd / price;
        return new BookWall(side, price, started ?? Now.AddMinutes(-6), null, null, coins, coins, 0m, 0m, 0);
    }

    private static BookWall Ended(BookWall wall, DateTimeOffset ended, WallEnd end)
    {
        return wall with { EndedAt = ended, End = end, Remaining = 0m, Cancelled = end == WallEnd.Cancelled ? wall.Placed : 0m, Filled = end == WallEnd.Filled ? wall.Placed : 0m };
    }
}
