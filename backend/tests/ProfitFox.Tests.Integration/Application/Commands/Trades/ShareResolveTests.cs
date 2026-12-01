using MediatR;

using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.ResolveTrade;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Infrastructure;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Generators.Domain.Entities.Trades;

using MarketExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change take-moex-idea-trades, task 8.8 (spec idea-trades «Ошибка сделки по акции»): a trade on a share in «Ошибка» is
///     resolved once its shares are not on the account at the broker, or without the check after the owner confirms it when
///     the broker does not take the token.
/// </summary>
[NonParallelizable]
public sealed class ShareResolveTests
{
    private ServiceProvider _services = null!;
    private MemoryBroker _broker = null!;
    private Trade _trade = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _broker = new MemoryBroker();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(BenchDatabase.Settings(BenchDatabase.ConnectionString));
        services.AddSingleton<IShareBroker>(_broker);
        _services = services.BuildServiceProvider();
        var account = new ExchangeAccount(Guid.NewGuid(), "Акции", null, null, DateTimeOffset.UtcNow, Exchange: MarketExchange.TInvest, BrokerAccount: "2000123456");
        await _services.GetRequiredService<IExchangeAccountRepository>().AddAsync(account, _services.GetRequiredService<ISecretProtector>().Protect(account.Id, "t.test-token"), CancellationToken.None);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _trade = TradeGenerator.Share(account.Id, created: now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond)));
        ITradeRepository trades = _services.GetRequiredService<ITradeRepository>();
        Assert.That(await trades.OpenAsync(_trade, TradeGenerator.Order(_trade, 1, TradeOrderPurpose.Entry), 10, 1000000m, CancellationToken.None), Is.Null);
        await trades.ChangeAsync(_trade.Id, null, book =>
        {
            book.Trade.Fail("позиция на бирже больше сделки");
            return true;
        }, null, CancellationToken.None);
    }

    [TearDown]
    public async Task Stop()
    {
        await _services.DisposeAsync();
    }

    // Spec «Акции ещё на счёте».
    [Test]
    public async Task A_trade_whose_shares_are_still_on_the_account_is_not_resolved()
    {
        _broker.Holdings[("2000123456", _trade.InstrumentUid!)] = 30m;

        TradeConflictException? refused = Assert.ThrowsAsync<TradeConflictException>(() => Send(new ResolveTradeCommand(_trade.Id)));

        Assert.That(refused!.Message, Is.EqualTo("Сначала закройте позицию у брокера."));
        _broker.Holdings.Clear();
        Trade resolved = await Send(new ResolveTradeCommand(_trade.Id));
        Assert.That((resolved.State, resolved.CloseReason), Is.EqualTo((TradeState.Closed, (TradeCloseReason?)TradeCloseReason.Exchange)));
    }

    // Spec «Токен отозван».
    [Test]
    public async Task A_token_the_broker_does_not_take_is_resolved_without_the_check_after_the_question()
    {
        _broker.Fault = call => call == nameof(MemoryBroker.PositionsAsync) ? new ExchangeKeyRejectedException("revoked") : null;

        Assert.ThrowsAsync<TradeUncheckedException>(() => Send(new ResolveTradeCommand(_trade.Id)));
        Trade resolved = await Send(new ResolveTradeCommand(_trade.Id, Unchecked: true));

        Assert.That((resolved.State, resolved.Reason), Is.EqualTo((TradeState.Closed, "разобрана без проверки на бирже: Т-Инвест не принимает токен аккаунта")));
    }

    private Task<T> Send<T>(IRequest<T> request)
    {
        return _services.GetRequiredService<ISender>().Send(request);
    }
}
