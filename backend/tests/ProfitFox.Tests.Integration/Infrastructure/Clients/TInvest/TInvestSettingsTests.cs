using ProfitFox.Infrastructure.Clients.TInvest;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change add-tinvest-accounts, task 3.2 (design.md, decision 5): spec exchange-accounts «Токен уходит только брокеру» —
///     the token goes only to the official address of Invest API over https, and in development also to an https address of
///     this machine; every refusal names the setting.
/// </summary>
public sealed class TInvestSettingsTests
{
    [TestCase("https://invest-public-api.tbank.ru")]
    [TestCase("https://invest-public-api.tbank.ru/")]
    [TestCase("https://invest-public-api.tbank.ru:443")]
    [TestCase("https://INVEST-PUBLIC-API.TBANK.RU")]
    public void The_official_address_is_taken_everywhere(string endpoint)
    {
        Assert.That(Settings(endpoint).Problem(development: false), Is.Null);
        Assert.That(Settings(endpoint).Problem(development: true), Is.Null);
    }

    [Test]
    public void The_defaults_are_the_official_address_the_name_of_the_bench_and_ten_seconds()
    {
        var settings = new TInvestSettings();

        Assert.That((settings.Endpoint, settings.AppName, settings.CallTimeout), Is.EqualTo(("https://invest-public-api.tbank.ru", "profit-fox", TimeSpan.FromSeconds(10))));
        Assert.That(settings.Problem(development: false), Is.Null);
    }

    // Spec «Чужой адрес в настройках».
    [TestCase("https://example.org")]
    [TestCase("https://invest-public-api.tbank.ru.example.org")]
    [TestCase("https://sandbox-invest-public-api.tbank.ru")]
    [TestCase("https://invest-public-api.tbank.ru:8443")]
    [TestCase("https://invest-public-api.tinkoff.ru")]
    public void Another_address_is_refused_in_production_and_in_development(string endpoint)
    {
        Assert.That(Settings(endpoint).Problem(development: false), Does.StartWith("The setting TInvest:Endpoint"));
        Assert.That(Settings(endpoint).Problem(development: true), Does.StartWith("The setting TInvest:Endpoint"));
    }

    // Spec «Заглушка на стенде разработки»; the address of this machine in production is refused.
    [TestCase("https://localhost:5999")]
    [TestCase("https://127.0.0.1:5999")]
    [TestCase("https://[::1]:5999")]
    public void An_https_address_of_this_machine_is_taken_only_in_development(string endpoint)
    {
        Assert.That(Settings(endpoint).Problem(development: true), Is.Null);
        Assert.That(Settings(endpoint).Problem(development: false), Does.StartWith("The setting TInvest:Endpoint"));
    }

    [TestCase("http://invest-public-api.tbank.ru")]
    [TestCase("http://localhost:5999")]
    [TestCase("invest-public-api.tbank.ru")]
    [TestCase("")]
    [TestCase("https://invest-public-api.tbank.ru/v1")]
    [TestCase("https://user:password@invest-public-api.tbank.ru")]
    [TestCase("https://localhost.example.org:5999")]
    [TestCase("https://192.168.8.213:5999")]
    public void Plain_http_a_path_a_user_and_an_address_of_another_machine_are_refused_even_in_development(string endpoint)
    {
        Assert.That(Settings(endpoint).Problem(development: true), Does.StartWith("The setting TInvest:Endpoint"));
    }

    [Test]
    public void A_call_without_a_deadline_and_an_empty_name_of_the_application_are_refused()
    {
        Assert.That(new TInvestSettings { CallTimeout = TimeSpan.Zero }.Problem(false), Does.StartWith("The setting TInvest:CallTimeout"));
        Assert.That(new TInvestSettings { AppName = " " }.Problem(false), Does.StartWith("The setting TInvest:AppName"));
    }

    private static TInvestSettings Settings(string endpoint)
    {
        return new TInvestSettings { Endpoint = endpoint };
    }
}
