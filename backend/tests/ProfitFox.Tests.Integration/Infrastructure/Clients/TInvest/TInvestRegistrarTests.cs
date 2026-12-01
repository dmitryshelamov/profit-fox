using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change take-moex-idea-trades, tasks 5 and 6: the three ports of the broker of the shares are registered once for the
///     process next to the reader of the accounts, with the budgets of <c>Trading:TInvest:Limits</c> and the cache of the
///     status of <c>Trading:TInvest</c> of the host.
/// </summary>
public sealed class TInvestRegistrarTests
{
    private static ServiceProvider Provider(Dictionary<string, string?> settings)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(configuration.GetSection("Trading:TInvest").Get<TInvestTrading>() ?? new TInvestTrading());
        TInvestRegistrar.Configure(configuration, services);
        return services.BuildServiceProvider();
    }

    [Test]
    public void The_broker_and_its_two_streams_are_one_each_for_the_process_and_the_reader_of_the_accounts_is_still_there()
    {
        using ServiceProvider provider = Provider([]);
        IShareBroker broker = provider.GetRequiredService<IShareBroker>();
        IShareBrokerStream accounts = provider.GetRequiredService<IShareBrokerStream>();
        ISharePriceStream prices = provider.GetRequiredService<ISharePriceStream>();
        TInvestRequestGate gate = provider.GetRequiredService<TInvestRequestGate>();

        Assert.That(broker, Is.InstanceOf<TInvestShareBroker>().And.SameAs(provider.GetRequiredService<IShareBroker>()));
        Assert.That(accounts, Is.InstanceOf<TInvestAccountStream>().And.SameAs(provider.GetRequiredService<IShareBrokerStream>()));
        Assert.That(prices, Is.InstanceOf<TInvestPriceStream>().And.SameAs(provider.GetRequiredService<ISharePriceStream>()));
        Assert.That(gate, Is.SameAs(provider.GetRequiredService<TInvestRequestGate>()));
        Assert.That(provider.GetRequiredService<ITInvestAccountReader>(), Is.InstanceOf<TInvestAccountClient>());
    }

    [Test]
    public void The_budgets_are_those_of_the_section_and_the_defaults_when_it_is_absent()
    {
        using ServiceProvider configured = Provider(new Dictionary<string, string?> { ["Trading:TInvest:Limits:Orders"] = "7", ["Trading:TInvest:Limits:MarketData"] = "11" });
        using ServiceProvider absent = Provider([]);

        TInvestLimits limits = configured.GetRequiredService<TInvestLimits>();
        Assert.That((limits.Users, limits.MarketData, limits.Operations, limits.Orders), Is.EqualTo((25, 11, 50, 7)));
        Assert.That(absent.GetRequiredService<TInvestLimits>().Orders, Is.EqualTo(25));
    }
}
