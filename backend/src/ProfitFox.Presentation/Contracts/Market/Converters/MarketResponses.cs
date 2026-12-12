using ProfitFox.Application.Queries.Market;
using ProfitFox.Application.Services.Market;
using ProfitFox.Domain.ValueObjects.Lists;
using ProfitFox.Domain.ValueObjects.Market;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Presentation.Contracts.Market.Converters;

/// <summary>
///     The market as the API sends it.
/// </summary>
public static class MarketResponses
{
    public static MarketPairResponse Of(MarketPairRow row)
    {
        return new MarketPairResponse(
            row.Pair.Symbol,
            InstrumentKinds.Name(row.Pair.Kind),
            (double)row.Pair.Price,
            (double?)row.Pair.Change1h,
            (double?)row.Pair.Change4h,
            (double?)row.Pair.Change24h,
            (double?)row.Pair.Turnover24h,
            (double?)row.Pair.OpenInterest,
            (double?)row.Pair.OpenInterestUsdt,
            (double?)row.Pair.FundingRate,
            row.Pair.NextFunding?.ToUnixTimeMilliseconds(),
            row.Pair.UpdatedAt.ToUnixTimeMilliseconds(),
            [.. row.Ideas.Select(idea => new IdeaBadgeResponse(idea.Strategy, idea.Timeframe, idea.Side))],
            Exchanges.Name(row.Pair.Exchange),
            row.Pair.Currency,
            Terms(row.Pair.Share),
            Pump: row.Pump is { } pump ? new PumpBadgeResponse(pump.Moment.ToUnixTimeMilliseconds(), (double)pump.Price, (double)pump.Rise) : null);
    }

    /// <summary>
    ///     An event of the pump of a pair (change add-pump-events, design.md, decision 10).
    /// </summary>
    public static PumpEventResponse Of(PumpEvent pump)
    {
        return new PumpEventResponse(pump.Moment.ToUnixTimeMilliseconds(), (double)pump.Price, (double)pump.Rise, (double)pump.Turnover);
    }

    public static PumpSettingsResponse Of(PumpSettings settings)
    {
        return new PumpSettingsResponse(settings.Enabled, (double)settings.RisePercent, settings.WindowHours, settings.TurnoverUsdt, settings.PauseHours, settings.ShownHours);
    }

    public static PumpSettings Of(PumpSettingsRequest request)
    {
        return new PumpSettings
        {
            Enabled = request.Enabled,
            RisePercent = request.RisePercent,
            WindowHours = request.WindowHours,
            TurnoverUsdt = request.TurnoverUsdt,
            PauseHours = request.PauseHours,
            ShownHours = request.ShownHours
        };
    }

    private static ShareTermsResponse? Terms(ShareTerms? share)
    {
        return share is null ? null : new ShareTermsResponse(share.Uid, share.Name, (double)share.Lot, (double)share.PriceStep, share.ShortEnabled);
    }

    public static MarketPairResponse Of(MarketPairInternal pair)
    {
        // The kind of the pair page is the one of the catalog now, with a snapshot and before one.
        // The terms of a share are those of the catalog now, as its kind (change add-moex-shares).
        string kind = InstrumentKinds.Name(pair.Pair.Kind);
        TradingStateResponse? trading = pair.Trading is { } state ? new TradingStateResponse(state.Open, state.NextOpen?.ToUnixTimeMilliseconds()) : null;
        MarketPairResponse response = pair.Row is { } row
            ? Of(row) with { Kind = kind }
            : new MarketPairResponse(pair.Pair.Symbol, kind, null, null, null, null, null, null, null, null, null, null, [], Exchanges.Name(pair.Pair.Exchange), pair.Pair.Currency);
        return response with
        {
            Exchange = Exchanges.Name(pair.Pair.Exchange),
            Currency = pair.Pair.Currency,
            Share = Terms(pair.Pair.Share),
            Trading = trading,
            Windows = pair.Row is { Pair.Windows.Count: > 0 } snapshot ? [.. snapshot.Pair.Windows.Select(window => Of(window, snapshot.Pair.Exchange))] : null
        };
    }

    // A window of the page of one pair (change add-pair-window-stats, design.md, decision 6); a share has no open interest,
    // no funding and no status (change redesign-pair-page, spec pair-windows «Статус окна»).
    private static PairWindowResponse Of(PairWindow window, Exchange exchange)
    {
        bool share = exchange == Exchange.TInvest;
        return new PairWindowResponse(
            window.Minutes,
            (double?)window.Change,
            (double?)window.Turnover,
            (double?)window.Volume,
            (double?)window.BuyShare,
            (double?)window.NetBuys,
            share ? null : (double?)window.OpenInterestChange,
            share ? null : (double?)window.FundingSum,
            share ? null : StatusOf(window.Status));
    }

    // The status of a window as the page reads it.
    private static string? StatusOf(PairStatus? status)
    {
        return status switch
        {
            PairStatus.LongsOpening => "longsOpening",
            PairStatus.ShortsOpening => "shortsOpening",
            PairStatus.ShortsClosing => "shortsClosing",
            PairStatus.LongsClosing => "longsClosing",
            _ => null
        };
    }

    public static MarketPageResponse Of(MarketPairsResult result)
    {
        return new MarketPageResponse([.. result.Page.Items.Select(Of)], result.Page.Total, result.Page.Page, result.Page.PageSize, result.FilterGone, result.UpdatedAt?.ToUnixTimeMilliseconds());
    }

    public static PairChartResponse Of(string symbol, PairChartInternal chart)
    {
        return new PairChartResponse(
            symbol,
            Timeframes.Name(chart.Timeframe),
            chart.Loading,
            [
                .. chart.Candles.Where(candle => candle.HasTrades).Select(candle => candle.ToClosedCandle(chart.Timeframe)).Select(candle => new ChartCandle(
                    candle.OpenTime.ToUnixTimeMilliseconds(),
                    (double)candle.Open,
                    (double)candle.High,
                    (double)candle.Low,
                    (double)candle.Close,
                    (double)candle.Volume,
                    (double?)candle.BuyVolume))
            ],
            [.. chart.Funding.Select(payment => payment.ToFundingPayment()).Select(payment => new ChartPoint(payment.Time.ToUnixTimeMilliseconds(), (double)payment.Rate))],
            chart.HistoryEnd);
    }

    public static PairSpotResponse Of(string symbol, PairSpotInternal spot)
    {
        return new PairSpotResponse(
            symbol,
            spot.Loading,
            spot.SpotSymbol,
            (double?)spot.Basis,
            spot.BasisMinute?.ToUnixTimeMilliseconds(),
            (double?)spot.ContractTurnover,
            (double?)spot.SpotTurnover,
            [.. spot.Periods.Select(period => new SpotPeriodResponse(period.Minutes, (double?)period.ContractNetBuys, (double?)period.ContractChange, (double?)period.SpotNetBuys, (double?)period.SpotChange, period.Leader switch
            {
                SpotLeader.BothBuy => "bothBuy",
                SpotLeader.BothSell => "bothSell",
                SpotLeader.FuturesBuySpotSells => "futuresBuySpotSells",
                SpotLeader.SpotBuysFuturesSells => "spotBuysFuturesSells",
                _ => null
            }))],
            [.. spot.Interest.Select(contract => new CoinInterestResponse(contract.Symbol, contract.Quote, (double?)contract.Coins, (double?)contract.Usd, (double?)contract.Share))],
            spot.Coin,
            (double?)spot.Books.SpotSpread,
            (double?)spot.Books.SpotDepth,
            (double?)spot.Books.SpotReach,
            (double?)spot.Books.ContractSpread,
            (double?)spot.Books.ContractDepth,
            (double?)spot.Books.ContractReach);
    }

    public static PairIndicatorsResponse Of(string symbol, PairIndicatorsInternal indicators)
    {
        return new PairIndicatorsResponse(
            symbol,
            indicators.Loading,
            (double?)indicators.Price,
            [.. indicators.Levels.Select(level => new KeyLevelResponse((double)level.Price, (double)level.Distance, [.. level.Marks.Select(mark => new LevelMarkResponse(mark.Side == LevelSide.High ? "high" : "low", mark.Days))]))],
            [.. indicators.Rsi.Select(rsi => new RsiNowResponse(rsi.Timeframe, (double?)rsi.Value))],
            indicators.Sma50 is { } fifty ? new AverageResponse((double)fifty.Value, (double)fifty.Distance) : null,
            indicators.Sma200 is { } twoHundred ? new AverageResponse((double)twoHundred.Value, (double)twoHundred.Distance) : null,
            indicators.Order switch
            {
                SmaOrder.Rising => "rising",
                SmaOrder.Falling => "falling",
                SmaOrder.Mixed => "mixed",
                _ => null
            },
            indicators.AgainstBtc is { } btc ? new AgainstBtcResponse((double?)btc.Change7d, (double?)btc.Change30d, (double?)btc.Correlation, (double?)btc.Beta) : null,
            (double?)indicators.Volatility,
            (double?)indicators.InterestPlace)
        {
            RsiPlace = indicators.RsiPlace is { } place ? new RsiPlaceResponse((double)place.Share, place.Days, place.Year) { Percent = place.Percent } : null,
            BtcVolatility = (double?)indicators.BtcVolatility,
            YearDays = indicators.YearDays
        };
    }

    public static PairLongShortResponse Of(string symbol, PairLongShortInternal ratio)
    {
        return new PairLongShortResponse(
            symbol,
            ratio.Loading,
            ratio.Last is { } last ? new LongShortPointResponse(last.Time.ToUnixTimeMilliseconds(), (double)last.Long, (double)last.Short) : null,
            [.. ratio.Windows.Select(window => new LongShortWindowResponse(window.Minutes, (double?)window.Change))]);
    }

    public static PairLiquidationsResponse Of(string symbol, PairLiquidationsInternal liquidations)
    {
        return new PairLiquidationsResponse(
            symbol,
            liquidations.Loading,
            [.. liquidations.Windows.Select(window => new LiquidationWindowResponse(window.Minutes, (double)window.Longs, (double)window.Shorts, window.Incomplete))],
            [.. liquidations.Largest.Select(minute => new LiquidationMinuteResponse(minute.Time.ToUnixTimeMilliseconds(), (double)minute.Longs, (double)minute.Shorts, minute.Count, minute.Incomplete))]);
    }

    public static PairChartLiquidationsResponse Of(string symbol, PairChartLiquidationsInternal liquidations)
    {
        return new PairChartLiquidationsResponse(
            symbol,
            Timeframes.Name(liquidations.Timeframe),
            liquidations.Loading,
            [.. liquidations.Candles.Select(candle => new LiquidationCandleResponse(candle.Time.ToUnixTimeMilliseconds(), (double)candle.Longs, (double)candle.Shorts, candle.Incomplete))]);
    }

    public static PairChartLongShortResponse Of(string symbol, PairChartLongShortInternal ratio)
    {
        return new PairChartLongShortResponse(
            symbol,
            Timeframes.Name(ratio.Timeframe),
            ratio.Loading,
            [.. ratio.Points.Select(point => new ChartPoint(point.Time.ToUnixTimeMilliseconds(), (double)point.Long))]);
    }

    public static PairFundingResponse Of(string symbol, PairFundingInternal funding)
    {
        return new PairFundingResponse(
            symbol,
            funding.Loading,
            (double?)funding.Rate,
            funding.NextPayment?.ToUnixTimeMilliseconds(),
            funding.Step?.TotalHours,
            [.. funding.Periods.Select(period => new FundingPeriodResponse(period.Days, (double)period.Sum, period.Count, period.CoveredDays))],
            [.. funding.Recent.Select(payment => new FundingRecentResponse(payment.Time.ToUnixTimeMilliseconds(), (double)payment.Rate, (double)payment.Accumulated7d))]);
    }

    public static PairFundingPaymentsResponse Of(string symbol, PairFundingPaymentsInternal payments)
    {
        return new PairFundingPaymentsResponse(
            symbol,
            payments.Loading,
            payments.Page,
            GetPairFundingPaymentsQuery.PageSize,
            [.. payments.Items.Select(payment => new FundingPaymentResponse(payment.Time.ToUnixTimeMilliseconds(), (double)payment.Rate, (double?)payment.Annual, (double)payment.Accumulated7d, (double?)payment.Price))],
            payments.HasMore);
    }

    public static PairChartFundingRateResponse Of(string symbol, PairChartFundingRateInternal rates)
    {
        return new PairChartFundingRateResponse(
            symbol,
            Timeframes.Name(rates.Timeframe),
            rates.Loading,
            [.. rates.Points.Select(point => new ChartPoint(point.Time.ToUnixTimeMilliseconds(), (double)point.Rate))])
        {
            Payments = [.. rates.Payments.Select(payment => payment.ToUnixTimeMilliseconds())]
        };
    }

    public static PairOpenInterestResponse Of(string symbol, PairOpenInterestInternal interest)
    {
        return new PairOpenInterestResponse(
            symbol,
            Timeframes.Name(interest.Timeframe),
            interest.Loading,
            [.. interest.OpenInterest.Select(candle => new InterestCandle(candle.Time.ToUnixTimeMilliseconds(), (double)candle.Close, (double)candle.Open, (double)candle.High, (double)candle.Low))]);
    }

    public static LiveCandleResponse Of(LiveCandle candle)
    {
        return new LiveCandleResponse(
            candle.OpenTime.ToUnixTimeMilliseconds(),
            (double)candle.Open,
            (double)candle.High,
            (double)candle.Low,
            (double)candle.Close,
            (double)candle.Volume,
            candle.Closed,
            candle.UpdatedAt.ToUnixTimeMilliseconds());
    }

    public static PairOrderBookResponse Of(string symbol, PairOrderBookInternal book)
    {
        OrderBookNow now = book.Book;
        OrderBookTab tab = book.Tab;
        return new PairOrderBookResponse(
            symbol,
            now.Time?.ToUnixTimeMilliseconds(),
            (double?)now.Mid,
            (double?)now.Spread,
            (double?)now.BidReach,
            (double?)now.AskReach,
            [.. tab.Bands.Select(band => new BookBandResponse((double)band.Percent, (double?)band.Bid, (double?)band.Ask, (double?)band.Reach))],
            (double?)now.WallThreshold,
            [.. tab.Steps.Select(step => new BookStepResponse(step.Multiplier, (double)step.Size))],
            tab.Step,
            tab.Tiles is { } tiles
                ? new BookTilesResponse(
                    tiles.BidShare,
                    tiles.AskShare,
                    (double)tiles.BidSum,
                    (double)tiles.AskSum,
                    Of(tiles.NearestAsk),
                    Of(tiles.NearestBid),
                    Of(tiles.Largest),
                    tiles.Open,
                    tiles.PlacedLastHour,
                    tiles.CancelledLastHour)
                : null,
            (double?)tab.Gap,
            [.. tab.Walls.Select(row => Of(row)!)]);
    }

    public static PairBookWallsResponse Of(string symbol, PairBookWallsInternal walls)
    {
        return new PairBookWallsResponse(symbol, walls.Page, GetPairBookWallsQuery.PageSize, walls.HasMore, [.. walls.Items.Select(row => Of(row)!)], walls.LastDay, walls.LastDayMore);
    }

    public static PairChartOrderBookResponse Of(string symbol, PairChartOrderBookInternal book)
    {
        return new PairChartOrderBookResponse(
            symbol,
            Timeframes.Name(book.Timeframe),
            [
                .. book.Candles.Select(candle => new BookCandleResponse(
                    candle.Time.ToUnixTimeMilliseconds(),
                    candle.Samples,
                    (double?)candle.Spread,
                    (double?)candle.BuySlippage,
                    (double?)candle.SellSlippage,
                    (double?)candle.BidReach,
                    (double?)candle.AskReach,
                    [.. candle.Bands.Select(band => new BookDepthResponse((double)band.Percent, (double?)band.Bid, (double?)band.Ask))]))
            ]);
    }

    public static PairChartWallsResponse Of(string symbol, PairChartWallsInternal walls)
    {
        return new PairChartWallsResponse(
            symbol,
            Timeframes.Name(walls.Timeframe),
            (double?)walls.WallThreshold,
            [.. walls.Walls.Select(wall => new ChartWallResponse(wall.From.ToUnixTimeMilliseconds(), wall.Until?.ToUnixTimeMilliseconds(), Of(wall.Row)!))]);
    }

    public static PairChartBookMapResponse Of(string symbol, PairChartBookMapInternal map)
    {
        return new PairChartBookMapResponse(
            symbol,
            Timeframes.Name(map.Timeframe),
            (double)map.Map.Step,
            (int)map.Kept.TotalDays,
            [.. map.Map.Columns.Select(column => new MapColumnResponse(column.Time.ToUnixTimeMilliseconds(), column.BidFrom, column.Bids, column.AskFrom, column.Asks))]);
    }

    public static BookWallResponse? Of(BookWallRow? row)
    {
        if (row is null)
        {
            return null;
        }

        BookWall wall = row.Wall;
        return new BookWallResponse(
            wall.Side == BookSide.Bid ? "bid" : "ask",
            (double)wall.Price,
            wall.StartedAt.ToUnixTimeMilliseconds(),
            wall.EndedAt?.ToUnixTimeMilliseconds(),
            row.Status switch
            {
                WallStatus.Standing => "standing",
                WallStatus.Filled => "filled",
                WallStatus.Cancelled => "cancelled",
                WallStatus.OutOfView => "outOfView",
                WallStatus.Lost => "lost",
                _ => throw new ArgumentOutOfRangeException(nameof(row), row.Status, "A wall has one of five statuses.")
            },
            (double)wall.Placed,
            (double)wall.Remaining,
            (double)wall.Filled,
            (double)wall.Cancelled,
            wall.Fills,
            (double)row.Size,
            (double)row.PlacedUsd,
            (double)row.RemainingUsd,
            (double)row.FilledUsd,
            (double)row.CancelledUsd,
            (double?)row.Distance,
            row.Seconds);
    }
}
