using System.Net;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Infrastructure;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Integration.MarketData;

namespace ProfitFox.Tests.Integration.Presentation;

/// <summary>
///     Change add-tinvest-accounts, task 3.2 (design.md, decision 5): spec exchange-accounts «Токен уходит только брокеру» —
///     the API does not start with another address of T-Invest, and the message names <c>TInvest:Endpoint</c>; the address of
///     this machine is taken in development only, and the API then goes to the stub there; without a host the reader is not
///     built with another address.
/// </summary>
[NonParallelizable]
public sealed class TInvestEndpointTests
{
    private MarketDataServer _market = null!;

    [SetUp]
    public async Task Start()
    {
        _market = await MarketDataServer.Start();
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
    }

    // Spec «Чужой адрес в настройках».
    [TestCase("Production", "https://example.org")]
    [TestCase("Testing", "https://example.org")]
    [TestCase("Development", "https://example.org")]
    [TestCase("Production", "https://localhost:5999")]
    [TestCase("Development", "http://localhost:5999")]
    public async Task With_another_address_the_API_does_not_start_and_names_the_setting(string environment, string endpoint)
    {
        await using var api = new BenchTestApplication(_market, settings: new Dictionary<string, string?> { ["TInvest:Endpoint"] = endpoint }, environment: environment);

        Exception? refused = Assert.Catch(() => _ = api.Http);

        Assert.That(refused!.ToString(), Does.Contain("TInvest:Endpoint"));
    }

    [Test]
    public async Task With_the_official_address_the_API_starts()
    {
        await using var api = new BenchTestApplication(_market, environment: Environments.Production);

        Assert.That((await api.Http.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
    }

    // Spec «Заглушка на стенде разработки».
    [Test]
    public async Task In_development_the_API_starts_with_the_stub_on_this_machine_and_goes_to_it()
    {
        await using FakeTInvest broker = await FakeTInvest.Start();
        await using var api = new BenchTestApplication(_market, tinvest: broker, environment: Environments.Development);

        Assert.That((await api.Http.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await api.Services.GetRequiredService<ITInvestAccountReader>().AccountsAsync("t.token-value", CancellationToken.None);

        Assert.That(broker.Endpoint, Does.StartWith("https://localhost:"));
        Assert.That(broker.Calls.Single().Method, Is.EqualTo("GetAccounts"));
    }

    [Test]
    public async Task Without_a_host_the_reader_is_not_built_with_another_address()
    {
        IConfiguration settings = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Bench"] = BenchDatabase.ConnectionString,
                ["MarketData:GrpcUrl"] = "http://localhost:1",
                ["MarketData:RestUrl"] = "http://localhost:2/",
                ["TInvest:Endpoint"] = "https://localhost:5999"
            })
            .Build();
        await using ServiceProvider services = new ServiceCollection().AddLogging().AddInfrastructure(settings).BuildServiceProvider();

        OptionsValidationException refused = Assert.Throws<OptionsValidationException>(() => services.GetRequiredService<ITInvestAccountReader>())!;

        Assert.That(refused.Message, Does.Contain("TInvest:Endpoint"));
    }
}
