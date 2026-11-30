using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Presentation.Contracts.Accounts;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Integration.MarketData;
using ProfitFox.Tests.Integration.Worker;
using ProfitFox.Tests.Shared.Fakes.Exchange;
using ProfitFox.Tests.Shared.Logging;

namespace ProfitFox.Tests.Integration.Presentation;

/// <summary>
///     Change add-tinvest-accounts, second round of the review, finding 1 (design.md, decision 5): the root file of T-Invest
///     at the start of the API and of the Worker — read and trusted when it reads, one warning when it is absent; there and
///     unreadable, the API does not start and names the file, while the Worker (third round, finding 3) starts with one error
///     that names the file and answers every call of T-Invest as unavailable: a problem of T-Invest never stops the trading
///     of Bybit —, and an account of Bybit that shows its balance whatever the reader of T-Invest does: the reader is built
///     only for an account of T-Invest.
/// </summary>
[NonParallelizable]
public sealed class TInvestRootFileTests
{
    private const string Absent = "T-Invest is reachable only if the system store trusts the chain of its certificate";
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
    private MarketDataServer _market = null!;
    private string _folder = null!;

    [SetUp]
    public async Task Start()
    {
        await BenchDatabase.Reset();
        _market = await MarketDataServer.Start();
        _folder = Path.Combine(Path.GetTempPath(), $"tinvest-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_folder);
    }

    [TearDown]
    public async Task Stop()
    {
        await _market.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    // The reader of T-Invest whose singleton cannot be built — as an unreadable root made it — breaks no account of Bybit.
    [Test]
    public async Task An_account_of_Bybit_shows_its_balance_while_the_reader_of_T_Invest_cannot_be_built()
    {
        FakeKeyInspector bybit = new FakeKeyInspector().Free("key-main", 1250.40m);
        int built = 0;
        await using var api = new BenchTestApplication(_market, exchange: bybit, overrides: services => services.AddSingleton<ITInvestAccountReader>(_ =>
        {
            Interlocked.Increment(ref built);
            throw new CryptographicException("The root of the test does not read.");
        }));

        HttpResponseMessage added = await api.Http.PostAsJsonAsync("/api/accounts", new AddAccountRequest("Основной", "key-main", "s3cr3t-value"), Json);
        AccountResponse account = (await added.Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        HttpResponseMessage first = await api.Http.GetAsync($"/api/accounts/{account.Id}/balance");
        HttpResponseMessage second = await api.Http.GetAsync($"/api/accounts/{account.Id}/balance");

        Assert.That(first.StatusCode, Is.EqualTo(HttpStatusCode.OK), await first.Content.ReadAsStringAsync());
        Assert.That(second.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await first.Content.ReadFromJsonAsync<AccountBalanceResponse>(Json))!.Free, Is.EqualTo(1250.40m));
        Assert.That(built, Is.Zero, "the reader of T-Invest is not built for an account of Bybit");
    }

    [TestCase(new byte[0], TestName = "An empty root file stops the start of the API and the message names it")]
    [TestCase(new byte[] { 0x6e, 0x6f, 0x74, 0x20, 0x61, 0x20, 0x63, 0x65, 0x72, 0x74 }, TestName = "A root file of another format stops the start of the API and the message names it")]
    public async Task An_unreadable_root_file_stops_the_start_of_the_API(byte[] content)
    {
        string file = Root(content);
        await using var api = new BenchTestApplication(_market, overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file))));

        Exception? refused = Assert.Catch(() => _ = api.Http);

        Assert.That(refused!.ToString(), Does.Contain($"The root certificate of T-Invest {file} does not read"));
    }

    // Third round of the review, finding 3: the Worker does not call T-Invest in this change, and leads the open trades of
    // Bybit; a root file that does not read must not stop it.
    [TestCase(new byte[0], TestName = "An empty root file does not stop the Worker: one error names it and T-Invest is unavailable")]
    [TestCase(new byte[] { 0x6e, 0x6f, 0x74 }, TestName = "A root file of another format does not stop the Worker: one error names it and T-Invest is unavailable")]
    public async Task An_unreadable_root_file_does_not_stop_the_Worker(byte[] content)
    {
        string file = Root(content);
        var log = new ListLogger();

        await using WorkerHost worker = await WorkerHost.Start(_market, "w-root", runs: false, log: log, overrides: services =>
        {
            services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file)));
            // The reader of the application in place of the one of the test hosts that reaches nothing.
            services.AddSingleton(TInvestRegistrar.Reader);
        });

        ITInvestAccountReader reader = worker.Services.GetRequiredService<Lazy<ITInvestAccountReader>>().Value;
        ExchangeUnavailableException accounts = Assert.ThrowsAsync<ExchangeUnavailableException>(() => reader.AccountsAsync("t.token-value", CancellationToken.None))!;
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => reader.MarginAsync("t.token-value", "2000123456", CancellationToken.None));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => reader.FreeAsync("t.token-value", "2000123456", CancellationToken.None));
        Assert.ThrowsAsync<ExchangeUnavailableException>(() => reader.TariffAsync("t.token-value", CancellationToken.None));

        Assert.That(accounts.Exchange, Is.EqualTo(ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest));
        Assert.That(accounts.Message, Does.Contain(file).And.Not.Contain("t.token-value"));
        (LogLevel Level, string Message)[] told = [.. log.Entries.Where(entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("T-Invest", StringComparison.Ordinal))];
        Assert.That(told, Has.Length.EqualTo(1), "one record about T-Invest, also after its calls");
        Assert.That(told[0].Level, Is.EqualTo(LogLevel.Error));
        Assert.That(told[0].Message, Does.StartWith($"The root certificate of T-Invest {file} does not read").And.Contain("The Worker goes on without T-Invest"));
    }

    // Fourth round, item 3: a root file that read when the API started and does not read before the first call of T-Invest —
    // the reader not built yet — is T-Invest unavailable with the file named, not a 500; one error in the journal, also after
    // more calls, and Bybit goes on.
    [Test]
    public async Task A_root_file_that_stops_reading_after_the_start_of_the_API_leaves_T_Invest_unavailable_with_the_file_named()
    {
        string file = Root(TestCertificates.Instance.Root.Export(X509ContentType.Cert));
        var log = new ListLogger();
        FakeKeyInspector bybit = new FakeKeyInspector().Free("key-main", 1250.40m);
        await using var api = new BenchTestApplication(
            _market,
            exchange: bybit,
            // No call may leave this machine: the address is one nobody listens to.
            settings: new Dictionary<string, string?> { ["TInvest:Endpoint"] = "https://127.0.0.1:1" },
            log: log,
            overrides: services =>
            {
                services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file)));
                services.Replace(ServiceDescriptor.Singleton(new TInvestEndpointPolicy(Development: true)));
                // The reader of the application in place of the one of the test hosts that reaches nothing.
                services.AddSingleton(TInvestRegistrar.Reader);
            });
        Assert.That((await api.Http.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK), "the API started with a file that reads");
        await File.WriteAllBytesAsync(file, [0x6e, 0x6f, 0x74]);

        HttpResponseMessage first = await api.Http.PostAsJsonAsync("/api/accounts/tinvest/brokers", new TInvestBrokersRequest("t.token-value"), Json);
        HttpResponseMessage second = await api.Http.PostAsJsonAsync("/api/accounts/tinvest/brokers", new TInvestBrokersRequest("t.token-value"), Json);
        HttpResponseMessage added = await api.Http.PostAsJsonAsync("/api/accounts", new AddAccountRequest("Основной", "key-main", "s3cr3t-value"), Json);
        AccountResponse account = (await added.Content.ReadFromJsonAsync<AccountResponse>(Json))!;
        HttpResponseMessage balance = await api.Http.GetAsync($"/api/accounts/{account.Id}/balance");

        foreach (HttpResponseMessage answer in new[] { first, second })
        {
            string body = await answer.Content.ReadAsStringAsync();
            Assert.That(answer.StatusCode, Is.EqualTo(HttpStatusCode.ServiceUnavailable), body);
            Assert.That(JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString(), Is.EqualTo($"Т-Инвест недоступен: файл корневого сертификата {file} не читается. Положите туда корень «Russian Trusted Root CA» в формате .cer или уберите файл и перезапустите стенд."));
            Assert.That(body, Does.Not.Contain("t.token-value"));
        }

        Assert.That(balance.StatusCode, Is.EqualTo(HttpStatusCode.OK), await balance.Content.ReadAsStringAsync());
        Assert.That((await balance.Content.ReadFromJsonAsync<AccountBalanceResponse>(Json))!.Free, Is.EqualTo(1250.40m));
        (LogLevel Level, string Message)[] told = [.. log.Entries.Where(entry => entry.Level >= LogLevel.Warning && entry.Message.Contains("T-Invest", StringComparison.Ordinal))];
        Assert.That(told, Has.Length.EqualTo(1), "one record about T-Invest, also after the second call");
        Assert.That(told[0].Level, Is.EqualTo(LogLevel.Error));
        Assert.That(told[0].Message, Does.StartWith($"The root certificate of T-Invest {file} does not read").And.Not.Contain("t.token-value"));
        Assert.That(log.Entries.Select(entry => entry.Message), Has.None.Contains("t.token-value"));
    }

    [Test]
    public async Task Without_the_root_file_the_API_and_the_Worker_start_with_one_warning_each()
    {
        string file = Path.Combine(_folder, "russian_trusted_root_ca.cer");
        var apiLog = new ListLogger();
        var workerLog = new ListLogger();
        await using var api = new BenchTestApplication(_market, log: apiLog, overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file))));

        Assert.That((await api.Http.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        await using (await WorkerHost.Start(_market, "w-root", runs: false, log: workerLog, overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file)))))
        {
        }

        foreach (ListLogger log in new[] { apiLog, workerLog })
        {
            (LogLevel Level, string Message) warning = log.Entries.Single(entry => entry.Message.Contains(Absent, StringComparison.Ordinal));
            Assert.That(warning.Level, Is.EqualTo(LogLevel.Warning));
            Assert.That(warning.Message, Does.Contain(file));
        }
    }

    [Test]
    public async Task A_readable_root_file_is_trusted_by_the_channel_and_gives_no_warning()
    {
        X509Certificate2 root = TestCertificates.Instance.Root;
        string file = Root(root.Export(X509ContentType.Cert));
        var log = new ListLogger();
        await using var api = new BenchTestApplication(_market, log: log, overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file))));

        Assert.That((await api.Http.GetAsync("/health")).StatusCode, Is.EqualTo(HttpStatusCode.OK));

        Assert.That(api.Services.GetRequiredService<TInvestCertificates>().Roots.Single().Thumbprint, Is.EqualTo(root.Thumbprint));
        Assert.That(log.Entries.Select(entry => entry.Message), Has.None.Contains(Absent));
        await using (await WorkerHost.Start(_market, "w-root", runs: false, overrides: services => services.Replace(ServiceDescriptor.Singleton(new TInvestRootFile(file)))))
        {
        }
    }

    private string Root(byte[] content)
    {
        string file = Path.Combine(_folder, "russian_trusted_root_ca.cer");
        File.WriteAllBytes(file, content);
        return file;
    }
}
