using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.ValueObjects.Accounts;

namespace ProfitFox.Tests.Integration.Exchange;

/// <summary>
///     The reader of T-Invest of a test host that has no <see cref="FakeTInvest" /> (change add-tinvest-accounts, design.md,
///     decision 7): every call is counted and answered as a broker that does not answer, so no test reaches the real T-Invest.
/// </summary>
public sealed class UnreachableTInvest : ITInvestAccountReader
{
    private int _calls;

    public int Calls => _calls;

    public Task<IReadOnlyList<BrokerAccountInfo>> AccountsAsync(string token, CancellationToken cancellationToken)
    {
        throw Refusal();
    }

    public Task<MarginTrading> MarginAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        throw Refusal();
    }

    public Task<TInvestFree> FreeAsync(string token, string brokerAccount, CancellationToken cancellationToken)
    {
        throw Refusal();
    }

    public Task<string?> TariffAsync(string token, CancellationToken cancellationToken)
    {
        throw Refusal();
    }

    private ExchangeUnavailableException Refusal()
    {
        Interlocked.Increment(ref _calls);
        return new ExchangeUnavailableException("T-Invest is not reached by the tests") { Exchange = ProfitFox.Domain.ValueObjects.MarketData.Enums.Exchange.TInvest };
    }
}
