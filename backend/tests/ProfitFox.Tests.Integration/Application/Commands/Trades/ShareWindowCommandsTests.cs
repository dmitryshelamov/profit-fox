using ProfitFox.Application.Commands.Trades.ChangeTradePlan;
using ProfitFox.Application.Commands.Trades.DropTradeHandStop;
using ProfitFox.Application.Commands.Trades.MoveTradeEnd;
using ProfitFox.Application.Commands.Trades.SetTradeHandStop;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;
using ProfitFox.Domain.ValueObjects.Trades.Enums;
using ProfitFox.Tests.Integration.Infrastructure.Persistence.Postgres.Dapper.Repositories.Trades;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change take-moex-idea-trades, task 8.9 (design.md, decision 20): the end, the stop by hand, the return to the risk and
///     the plan of a trade on a share do not change; the limit of the loss of T-Invest moves no stop of an open trade.
/// </summary>
[NonParallelizable]
public sealed class ShareWindowCommandsTests
{
    private Trade _share = null!;

    [SetUp]
    public async Task Open()
    {
        await BenchDatabase.Reset();
        ExchangeAccount account = await TradeStore.Account("Акции");
        _share = (await TradeStore.Open(TradeGenerator.Share(account.Id, created: DateTimeOffset.UtcNow)))!;
        await BenchServices.Get<ITradeRepository>().ChangeAsync(_share.Id, null, book =>
        {
            book.Fills.Add(new TradeFill("ti:o1:t1", _share.Id, TradeSide.Long, 306.70m, 30m, 4.60m, FillKind.Entry, null, DateTimeOffset.UtcNow));
            book.Trade.Apply(book.Fills);
            return true;
        }, null, CancellationToken.None);
    }

    // Spec idea-trades «Сервер не меняет срок сделки по акции».
    [Test]
    public async Task The_end_the_hand_stop_the_return_to_the_risk_and_the_plan_of_a_share_are_refused()
    {
        TradeConflictException? end = Assert.ThrowsAsync<TradeConflictException>(() => BenchServices.Sender.Send(new MoveTradeEndCommand(_share.Id, DateTimeOffset.UtcNow.AddHours(5))));
        TradeConflictException? stop = Assert.ThrowsAsync<TradeConflictException>(() => BenchServices.Sender.Send(new SetTradeHandStopCommand(_share.Id, 299.00m)));
        TradeConflictException? risk = Assert.ThrowsAsync<TradeConflictException>(() => BenchServices.Sender.Send(new DropTradeHandStopCommand(_share.Id)));
        TradeConflictException? plan = Assert.ThrowsAsync<TradeConflictException>(() => BenchServices.Sender.Send(new ChangeTradePlanCommand(_share.Id, [new ProfitLevel(2m, 50m)], null, null)));

        Trade read = (await BenchServices.Get<ITradeRepository>().FindAsync(_share.Id, CancellationToken.None))!;
        Assert.Multiple(() =>
        {
            Assert.That(end!.Message, Is.EqualTo("У сделки по акции срок не меняется: он идёт в торговом времени."));
            Assert.That(stop!.Message, Is.EqualTo("У сделки по акции стоп руками не ставится: стоп-заявка стоит у брокера."));
            Assert.That(risk!.Message, Is.EqualTo("У сделки по акции стопа руками нет: её стоп у брокера не меняется."));
            Assert.That(plan!.Message, Is.EqualTo("У сделки по акции плана фиксации прибыли нет."));
            Assert.That((read.Until, read.Stop, read.StopSource, read.Plan.Empty), Is.EqualTo((_share.Until, 298.00m, StopSource.Idea, true)));
        });
    }

    // Spec trade-risk «Предупреждение на вкладке „Т-Инвест“», «Предел Т-Инвест сузили»: the preview of T-Invest lists nothing;
    // the preview of Bybit does not list a share.
    [Test]
    public async Task The_preview_of_a_new_limit_of_T_Invest_lists_no_trade_and_that_of_Bybit_no_share()
    {
        await BenchServices.Get<ITradeSettingsRepository>().SaveAsync(MarketExchange.TInvest, new TradeSettings { MaxLossPercent = 3m }, CancellationToken.None);
        await BenchServices.Get<ITradeSettingsRepository>().SaveAsync(MarketExchange.Bybit, new TradeSettings { MaxLossPercent = 3m, Leverage = 3 }, CancellationToken.None);

        IReadOnlyList<LossLimitPreviewRow> shares = await BenchServices.Sender.Send(new PreviewLossLimitQuery(2m, MarketExchange.TInvest));
        IReadOnlyList<LossLimitPreviewRow> bybit = await BenchServices.Sender.Send(new PreviewLossLimitQuery(2m));

        Assert.That((shares.Count, bybit.Count), Is.EqualTo((0, 0)));
    }
}
