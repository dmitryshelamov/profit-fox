using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Trades.OpenTrade;
using ProfitFox.Application.Contracts.Trades;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Application.Queries.Trades;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.Trades;

using AccountExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Application.Commands.Trades;

/// <summary>
///     Change add-tinvest-accounts, task 5.1 (design.md, decision 4): spec exchange-accounts «Аккаунт торгует на своей бирже» —
///     the count and the entry of an idea of Bybit refuse an account of T-Invest before any call with a key, and the account an
///     entry takes when none is asked is the first one of Bybit; the state of the risk module counts the accounts of Bybit.
/// </summary>
[NonParallelizable]
public sealed class OwnExchangeTests
{
    private TradeBench _bench = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TradeBench.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    // Spec «Идея Bybit и аккаунт Т-Инвест».
    [Test]
    public async Task An_account_of_T_Invest_is_refused_for_an_idea_of_Bybit_and_no_trade_is_written()
    {
        ExchangeAccount stocks = await Stocks(DateTimeOffset.UtcNow);
        Idea idea = await _bench.Idea();
        var refusal = new EntryCheck("key", false, "Аккаунт «Акции» — Т-Инвест, а SOLUSDT торгуется на Bybit");

        EntryPreviewInternal preview = await _bench.Sender.Send(new PreviewEntryQuery(idea.Id, stocks.Id, null));
        TradeEntryRefusedException refused = Assert.ThrowsAsync<TradeEntryRefusedException>(() => _bench.Sender.Send(new OpenTradeCommand(idea.Id, stocks.Id, null)))!;

        Assert.That(preview.Calculation.Checks.Single(check => check.Code == "key"), Is.EqualTo(refusal));
        Assert.That(refused.Failed, Does.Contain(refusal));
        Assert.That(await _bench.Services.GetRequiredService<ITradeRepository>().HoldingAsync(CancellationToken.None), Is.Empty);
        Assert.That(_bench.Bybit.CallsNow().Where(call => call.ApiKey.Length > 0), Is.Empty, "no call of an exchange with a key");
    }

    [Test]
    public async Task Without_an_account_asked_the_entry_takes_the_first_account_of_Bybit()
    {
        await Stocks(_bench.Main.CreatedAt.AddHours(-1));
        Idea idea = await _bench.Idea();

        EntryPreviewInternal preview = await _bench.Sender.Send(new PreviewEntryQuery(idea.Id, null, null));

        Assert.That((preview.AccountId, preview.AccountName), Is.EqualTo(((Guid?)_bench.Main.Id, "Основной")));
        Assert.That(preview.Calculation.Passed, Is.True, string.Join("; ", preview.Calculation.Checks.Where(check => !check.Passed).Select(check => check.Text)));
    }

    // Task 6.3: «Войти» needs an account of Bybit, so the state of the risk module counts them apart.
    [Test]
    public async Task The_state_of_the_risk_module_counts_the_accounts_of_Bybit_apart()
    {
        await Stocks(DateTimeOffset.UtcNow);

        RiskStateInternal state = await _bench.Sender.Send(new GetRiskStateQuery());

        Assert.That((state.Accounts, state.BybitAccounts), Is.EqualTo((2, 1)));
    }

    private async Task<ExchangeAccount> Stocks(DateTimeOffset added)
    {
        var stocks = new ExchangeAccount(
            Guid.NewGuid(), "Акции", null, null, added.AddTicks(-(added.Ticks % TimeSpan.TicksPerMicrosecond)), ExchangeAccount.MarginEnabled,
            Exchange: AccountExchange.TInvest, BrokerAccount: "2000123456", BrokerAccountName: "Брокерский счёт");
        await _bench.Services.GetRequiredService<IExchangeAccountRepository>().AddAsync(stocks, _bench.Services.GetRequiredService<ISecretProtector>().Protect(stocks.Id, "t.token-value"), CancellationToken.None);
        return stocks;
    }
}
