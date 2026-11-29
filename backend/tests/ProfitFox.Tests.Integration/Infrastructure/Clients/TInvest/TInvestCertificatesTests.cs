using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

using ProfitFox.Application.Exceptions;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Tests.Integration.Exchange;
using ProfitFox.Tests.Shared.Logging;

namespace ProfitFox.Tests.Integration.Infrastructure.Clients.TInvest;

/// <summary>
///     Change add-tinvest-accounts, task 3.2 (design.md, decision 5): the channel to T-Invest trusts a chain that ends at the
///     root of the file — here a root of the test, the server sending its intermediate as T-Invest sends «Russian Trusted Sub
///     CA» — or one the system store trusts, and nothing else: a self-signed certificate, a chain to a root of no file, or a
///     wrong name gives «the exchange is unavailable» with the reason in the journal.
/// </summary>
[NonParallelizable]
public sealed class TInvestCertificatesTests
{
    private static readonly TestCertificates Certificates = TestCertificates.Instance;

    [Test]
    public async Task A_chain_to_the_root_of_the_file_is_taken()
    {
        await using FakeTInvest broker = await FakeTInvest.Start();

        IReadOnlyList<BrokerAccountInfo> accounts = await Client(broker, new TInvestCertificates([Certificates.Root])).AccountsAsync("t.token-value", CancellationToken.None);

        Assert.That(accounts.Single().Id, Is.EqualTo("2000123456"));
    }

    [Test]
    public async Task A_self_signed_certificate_is_not_taken_and_the_reason_is_in_the_journal()
    {
        await using FakeTInvest broker = await FakeTInvest.Start(Certificates.SelfSigned);
        var log = new ListLogger();

        Assert.That(
            () => Client(broker, new TInvestCertificates([Certificates.Root]), log).AccountsAsync("t.token-value", CancellationToken.None),
            Throws.InstanceOf<ExchangeUnavailableException>());

        Assert.That(broker.Calls, Is.Empty, "no call went over the channel");
        Assert.That(log.Entries.Single().Message, Does.Contain("T-Invest is unavailable for GetAccounts"));
    }

    [Test]
    public async Task Without_the_root_of_the_file_the_chain_of_the_test_is_not_taken()
    {
        await using FakeTInvest broker = await FakeTInvest.Start();

        Assert.That(
            () => Client(broker, TInvestCertificates.FromFile(Path.Combine(TestContext.CurrentContext.WorkDirectory, "no-such-root.cer"))).AccountsAsync("t.token-value", CancellationToken.None),
            Throws.InstanceOf<ExchangeUnavailableException>());
        Assert.That(broker.Calls, Is.Empty);
    }

    [Test]
    public void The_root_is_read_from_its_file()
    {
        string file = Path.Combine(TestContext.CurrentContext.WorkDirectory, $"root-{Guid.NewGuid():N}.cer");
        File.WriteAllBytes(file, Certificates.Root.Export(X509ContentType.Cert));
        try
        {
            Assert.That(TInvestCertificates.FromFile(file).Roots.Single().Thumbprint, Is.EqualTo(Certificates.Root.Thumbprint));
        }
        finally
        {
            File.Delete(file);
        }

        Assert.That(TInvestCertificates.RootFile, Does.EndWith(Path.Combine("Clients", "TInvest", "Certificates", "russian_trusted_root_ca.cer")));
    }

    // A chain the system store trusts is taken as the system validated it; a wrong name is never taken, whatever the root.
    [Test]
    public void The_system_trust_is_taken_and_a_wrong_name_never_is()
    {
        var certificates = new TInvestCertificates([Certificates.Root]);
        using var chain = new X509Chain();
        chain.ChainPolicy.ExtraStore.Add(Certificates.Intermediate);

        Assert.That(certificates.Accepts(Certificates.Server, chain, SslPolicyErrors.None), Is.True);
        Assert.That(new TInvestCertificates([]).Accepts(Certificates.Server, chain, SslPolicyErrors.None), Is.True);
        Assert.That(certificates.Accepts(Certificates.Server, chain, SslPolicyErrors.RemoteCertificateChainErrors), Is.True);
        Assert.That(certificates.Accepts(Certificates.Server, chain, SslPolicyErrors.RemoteCertificateNameMismatch), Is.False);
        Assert.That(certificates.Accepts(Certificates.Server, chain, SslPolicyErrors.RemoteCertificateNameMismatch | SslPolicyErrors.RemoteCertificateChainErrors), Is.False);
        Assert.That(certificates.Accepts(null, chain, SslPolicyErrors.RemoteCertificateNotAvailable), Is.False);
        Assert.That(certificates.Accepts(Certificates.SelfSigned, null, SslPolicyErrors.RemoteCertificateChainErrors), Is.False);
    }

    private static TInvestAccountClient Client(FakeTInvest broker, TInvestCertificates certificates, ListLogger? log = null)
    {
        var settings = new TInvestSettings { Endpoint = broker.Endpoint };
        return new TInvestAccountClient(TInvestChannel.Open(settings, certificates), settings, log is null ? null : new ListLogger<TInvestAccountClient>(log));
    }
}
