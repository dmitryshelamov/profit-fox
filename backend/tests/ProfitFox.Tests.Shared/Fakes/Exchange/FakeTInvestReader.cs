using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;

namespace ProfitFox.Tests.Shared.Fakes.Exchange;

/// <summary>
///     T-Invest in memory for the tests of the accounts (change add-tinvest-accounts, design.md, decision 7): the accounts each
///     token sees, or the refusal it throws, the margin trading, the free roubles and the tariff, and every call it got. A token
///     it was not told of sees the open broker account <see cref="DefaultAccount" /> with the full access; the margin trading
///     is on, the roubles are nought and the tariff is <c>investor</c> unless told otherwise.
/// </summary>
public sealed class FakeTInvestReader : ITInvestAccountReader
{
    public const string DefaultAccount = "2000123456";

    private readonly Dictionary<string, Func<IReadOnlyList<BrokerAccountInfo>>> _accounts = new(StringComparer.Ordinal);
    private Func<MarginTrading> _margin = () => MarginTrading.Enabled;
    private Func<TInvestFree> _free = () => new TInvestFree(0m);
    private Func<string?> _tariff = () => "investor";

    /// <summary>
    ///     The calls, as the method, the token and the account at the broker, when the call has one.
    /// </summary>
    public List<(string Call, string Token, string? Account)> Calls { get; } = [];

    /// <summary>
    ///     An open broker account with the full access.
    /// </summary>
    public static BrokerAccountInfo Broker(string id = DefaultAccount, string name = "Брокерский счёт", BrokerAccess access = BrokerAccess.Full)
    {
        return new BrokerAccountInfo(id, name, BrokerAccountKind.Broker, BrokerAccountStatus.Open, access);
    }

    public FakeTInvestReader Accounts(string token, params BrokerAccountInfo[] accounts)
    {
        _accounts[token] = () => accounts;
        return this;
    }

    public FakeTInvestReader Accounts(string token, Exception refusal)
    {
        _accounts[token] = () => throw refusal;
        return this;
    }

    public FakeTInvestReader Margin(MarginTrading margin)
    {
        _margin = () => margin;
        return this;
    }

    public FakeTInvestReader Margin(Exception refusal)
    {
        _margin = () => throw refusal;
        return this;
    }

    public FakeTInvestReader Free(TInvestFree free)
    {
        _free = () => free;
        return this;
    }

    public FakeTInvestReader Free(Exception refusal)
    {
        _free = () => throw refusal;
        return this;
    }

    public FakeTInvestReader Tariff(string? tariff)
    {
        _tariff = () => tariff;
        return this;
    }

    public FakeTInvestReader Tariff(Exception refusal)
    {
        _tariff = () => throw refusal;
        return this;
    }

    public Task<IReadOnlyList<BrokerAccountInfo>> AccountsAsync(string token, CancellationToken cancellationToken)
    {
        Calls.Add(("accounts", token, null));
        return Task.FromResult(_accounts.TryGetValue(token, out Func<IReadOnlyList<BrokerAccountInfo>>? accounts) ? accounts() : [Broker()]);
    }

    public Task<MarginTrading> MarginAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        Calls.Add(("margin", token, brokerAccount));
        return Task.FromResult(_margin());
    }

    public Task<TInvestFree> FreeAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        Calls.Add(("free", token, brokerAccount));
        return Task.FromResult(_free());
    }

    public Task<string?> TariffAsync(string token, CancellationToken cancellationToken)
    {
        Calls.Add(("tariff", token, null));
        return Task.FromResult(_tariff());
    }
}
