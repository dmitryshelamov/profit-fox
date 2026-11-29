using Dapper;

using Microsoft.Extensions.DependencyInjection;

using Npgsql;

using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Repositories;

using AccountExchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-tinvest-accounts, task 5.2 (design.md, decision 4): the trading Worker opens no stream of Bybit and polls
///     Bybit for no account of T-Invest — not even for a row of a trade written past the API — and writes a warning once.
/// </summary>
[NonParallelizable]
public sealed class ForeignAccountTests
{
    private TraderBench _bench = null!;

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
    }

    [Test]
    public async Task A_trade_of_an_account_of_T_Invest_calls_no_Bybit_and_is_told_in_the_journal()
    {
        _bench = await TraderBench.Start();
        await _bench.Pretend();
        Trade trade = await _bench.Enter(await _bench.Idea());
        var stocks = new ExchangeAccount(
            Guid.NewGuid(), "Акции", null, null, _bench.Account.CreatedAt, Exchange: AccountExchange.TInvest, BrokerAccount: "2000123456", BrokerAccountName: "Брокерский счёт");
        await _bench.Api.Services.GetRequiredService<IExchangeAccountRepository>().AddAsync(stocks, _bench.Api.Services.GetRequiredService<ISecretProtector>().Protect(stocks.Id, "t.token-value"), CancellationToken.None);
        await using (NpgsqlConnection connection = await BenchDatabase.DataSource.OpenConnectionAsync())
        {
            // A row written past the API: the trade is moved to the account of T-Invest.
            await connection.ExecuteAsync("UPDATE trades SET account_id = @Account, account_name = 'Акции' WHERE id = @Trade", new { Account = stocks.Id, Trade = trade.Id });
        }

        int before = _bench.Bybit.CallsNow().Count(call => call.ApiKey.Length > 0);
        await _bench.Forget();
        await _bench.Worker(trading: WorkerHost.Trading(poll: "00:00:00.2", control: "00:00:00.5"));

        await Poll.Until("the warning is written", () => Task.FromResult(_bench.Log.Entries.Any(entry => entry.Message.Contains("Account Акции is of TInvest, not of Bybit"))));
        await Task.Delay(TimeSpan.FromSeconds(1.5));

        Assert.That(_bench.Bybit.CallsNow().Count(call => call.ApiKey.Length > 0), Is.EqualTo(before), "no call of Bybit with a key: no stream, no poll, no order");
        Assert.That(_bench.Log.Entries.Count(entry => entry.Message.Contains("is of TInvest, not of Bybit")), Is.EqualTo(1), "the warning is written once");
        Assert.That(await _bench.Api.Services.GetRequiredService<IExchangeAccountRepository>().FindAsync(stocks.Id, CancellationToken.None), Has.Property(nameof(ExchangeAccount.Feed)).Null);
    }
}
