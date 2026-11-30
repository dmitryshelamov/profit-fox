using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.Entities.Trades.Enums;
using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Worker.BackgroundServices.Trades;

/// <summary>
///     Change add-tinvest-accounts, third round of the review, finding 3 (design.md, decision 5): a root file of T-Invest that
///     is there and does not read does not stop the trading Worker — it starts, takes the lease and leads the open trade of
///     Bybit to its stop —, and the journal has one error that names the file.
/// </summary>
[NonParallelizable]
public sealed class UnreadableTInvestRootTests
{
    private TraderBench _bench = null!;
    private string _folder = null!;

    [SetUp]
    public async Task Start()
    {
        _bench = await TraderBench.Start();
        _folder = Path.Combine(Path.GetTempPath(), $"tinvest-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public async Task Stop()
    {
        await _bench.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Test]
    public async Task A_trading_Worker_with_an_unreadable_root_file_of_T_Invest_leads_the_open_trade_of_Bybit()
    {
        WorkerHost first = await _bench.Worker("trader-1");
        Trade trade = await _bench.Opened();
        await _bench.Stop(first);
        string file = Path.Combine(_folder, "russian_trusted_root_ca.cer");
        await File.WriteAllTextAsync(file, "not a certificate");

        _bench.Bybit.Price("SOLUSDT", 231.00m);
        await _bench.Worker("trader-2", overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file))));

        Trade closed = await _bench.Until(trade.Id, TradeState.Closed);
        Assert.That(closed.CloseReason, Is.EqualTo(TradeCloseReason.Stop));
        (LogLevel Level, string Message) told = _bench.Log.Entries.Single(entry => entry.Message.Contains(file, StringComparison.Ordinal));
        Assert.That(told.Level, Is.EqualTo(LogLevel.Error));
        Assert.That(told.Message, Does.StartWith($"The root certificate of T-Invest {file} does not read"));
    }
}
