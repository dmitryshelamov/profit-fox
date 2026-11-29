using Grpc.Core;
using Grpc.Net.Client;

using Tinkoff.InvestApi.V1;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     Change add-tinvest-accounts, task 3.3: the fake T-Invest answers the generated clients of the package over TLS with
///     the answers and the refusals it is given, and records the headers of each call.
/// </summary>
[NonParallelizable]
public sealed class FakeTInvestTests
{
    private FakeTInvest _broker = null!;
    private GrpcChannel _channel = null!;

    [SetUp]
    public async Task Start()
    {
        _broker = await FakeTInvest.Start();
        TestCertificates certificates = TestCertificates.Instance;
        var handler = new SocketsHttpHandler();
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
        {
            using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
            chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(certificates.Root);
            chain.ChainPolicy.ExtraStore.Add(certificates.Intermediate);
            chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
            return chain.Build((System.Security.Cryptography.X509Certificates.X509Certificate2)certificate!);
        };
        _channel = GrpcChannel.ForAddress(_broker.Endpoint, new GrpcChannelOptions { HttpHandler = handler });
    }

    [TearDown]
    public async Task Stop()
    {
        _channel.Dispose();
        await _broker.DisposeAsync();
    }

    [Test]
    public async Task The_generated_clients_get_the_given_answers_and_the_headers_are_recorded()
    {
        _broker.Accounts(FakeTInvest.Broker("2000123456", "Брокерский счёт"), FakeTInvest.Broker("2000654321", "ИИС", AccountType.TinkoffIis))
            .Answer("GetInfo", new GetInfoResponse { Tariff = "trader" })
            .Positions(151000.50m, 1000m);
        var users = new UsersService.UsersServiceClient(_channel);
        var operations = new OperationsService.OperationsServiceClient(_channel);
        var headers = new Metadata { { "authorization", "Bearer t.token-value" } };

        GetAccountsResponse accounts = await users.GetAccountsAsync(new GetAccountsRequest(), headers);
        GetInfoResponse info = await users.GetInfoAsync(new GetInfoRequest(), headers);
        await users.GetMarginAttributesAsync(new GetMarginAttributesRequest { AccountId = "2000123456" }, headers);
        PositionsResponse positions = await operations.GetPositionsAsync(new PositionsRequest { AccountId = "2000123456" }, headers);

        Assert.That(accounts.Accounts.Select(account => (account.Id, account.Type)), Is.EqualTo(new[] { ("2000123456", AccountType.Tinkoff), ("2000654321", AccountType.TinkoffIis) }));
        Assert.That(info.Tariff, Is.EqualTo("trader"));
        Assert.That((positions.Money.Single().Units, positions.Money.Single().Nano, positions.Blocked.Single().Units), Is.EqualTo((151000L, 500_000_000, 1000L)));
        Assert.That(_broker.Calls.Select(call => call.Method), Is.EqualTo(new[] { "GetAccounts", "GetInfo", "GetMarginAttributes", "GetPositions" }));
        Assert.That(_broker.Calls.Select(call => call.Headers["authorization"]).Distinct(), Is.EqualTo(new[] { "Bearer t.token-value" }));
        Assert.That(((PositionsRequest)_broker.CallsOf("GetPositions").Single().Request).AccountId, Is.EqualTo("2000123456"));
    }

    [Test]
    public void A_refusal_comes_with_its_status_the_number_and_the_text_in_the_trailers()
    {
        _broker.Refuse("GetMarginAttributes", StatusCode.InvalidArgument, "30051");
        var users = new UsersService.UsersServiceClient(_channel);

        RpcException refused = Assert.ThrowsAsync<RpcException>(async () => await users.GetMarginAttributesAsync(new GetMarginAttributesRequest { AccountId = "2000123456" }))!;

        Assert.That((refused.StatusCode, refused.Status.Detail, refused.Trailers.GetValue("message")), Is.EqualTo((StatusCode.InvalidArgument, "30051", FakeTInvest.BrokerText)));
    }

    // Second round of the review, finding 4: as the real broker, the fake one answers nothing for an account the token does
    // not see.
    [Test]
    public void An_account_the_token_does_not_see_is_refused()
    {
        _broker.Accounts(FakeTInvest.Broker("2000123456", "Брокерский счёт"));
        var users = new UsersService.UsersServiceClient(_channel);
        var operations = new OperationsService.OperationsServiceClient(_channel);

        RpcException positions = Assert.ThrowsAsync<RpcException>(async () => await operations.GetPositionsAsync(new PositionsRequest { AccountId = "2000999999" }))!;
        RpcException margin = Assert.ThrowsAsync<RpcException>(async () => await users.GetMarginAttributesAsync(new GetMarginAttributesRequest { AccountId = "2000999999" }))!;

        Assert.That((positions.StatusCode, positions.Status.Detail), Is.EqualTo((StatusCode.NotFound, FakeTInvest.UnknownAccount)));
        Assert.That((margin.StatusCode, margin.Status.Detail), Is.EqualTo((StatusCode.NotFound, FakeTInvest.UnknownAccount)));
    }
}
