using MediatR;

using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Queries.Trades;

/// <summary>
///     The rate of the fee the broker names now (change take-moex-idea-trades, design.md, decision 18; spec trade-risk
///     «Подсказка ставки комиссии»): asked by the account of the set of T-Invest — or the first account of T-Invest — for a buy
///     of at least 100 000 ₽ of a liquid share, nothing placed. The rate saved does not change.
/// </summary>
public sealed record ProbeFeeQuery : IRequest<FeeProbeInternal>;

/// <summary>
///     The answer of the probe: the rate of the broker in percent per side, the rate saved, whether they differ by more than
///     0.01 percentage point, and why there is no rate.
/// </summary>
public sealed record FeeProbeInternal(decimal? Percent, decimal? Saved, bool Differs, string? Problem);

internal sealed class ProbeFeeQueryHandler(
    ITradeSettingsRepository settings,
    IExchangeAccountRepository accounts,
    IInstrumentCatalog catalog,
    IShareBroker broker,
    ISecretProtector protector) : IRequestHandler<ProbeFeeQuery, FeeProbeInternal>
{
    /// <summary>
    ///     The liquid share the probe buys when the catalog has it; otherwise the first share.
    /// </summary>
    public const string Liquid = "SBER";

    /// <summary>
    ///     How far the rate of the broker may be from the one saved, in percentage points, before it is marked.
    /// </summary>
    public const decimal Tolerance = 0.01m;

    public async Task<FeeProbeInternal> Handle(ProbeFeeQuery request, CancellationToken cancellationToken)
    {
        TradeSettings risk = await settings.GetAsync(Exchange.TInvest, cancellationToken);
        decimal? saved = risk.FeePercent;
        IReadOnlyList<ExchangeAccount> all = await accounts.AllAsync(cancellationToken);
        ExchangeAccount? account = all.FirstOrDefault(found => found.Id == risk.DefaultAccountId && found.Exchange == Exchange.TInvest) ?? all.FirstOrDefault(found => found.Exchange == Exchange.TInvest);
        if (account is not { BrokerAccount: { } number } || await accounts.SecretAsync(account.Id, cancellationToken) is not { } secret)
        {
            return new FeeProbeInternal(null, saved, false, "Нет аккаунта Т-Инвест: добавьте его в «Аккаунтах»");
        }

        IReadOnlyList<Instrument> shares = await catalog.Shares(cancellationToken);
        if ((shares.FirstOrDefault(share => share.Symbol == Liquid) ?? shares.FirstOrDefault(share => share.Share is not null))?.Share is not { } terms)
        {
            return new FeeProbeInternal(null, saved, false, "Акций в каталоге нет: подсказку не у чего спросить");
        }

        try
        {
            var credentials = ExchangeCredentials.TInvest(protector.Reveal(account.Id, secret), number);
            if (await broker.LastPriceAsync(credentials, terms.Uid, cancellationToken) is not { } price || price <= 0)
            {
                return new FeeProbeInternal(null, saved, false, "Брокер не назвал цену акции");
            }

            if (await broker.FeeRateAsync(credentials, terms.Uid, price, terms.Lot, cancellationToken) is not { } rate)
            {
                return new FeeProbeInternal(null, saved, false, "Брокер не назвал комиссию");
            }

            decimal percent = decimal.Round(rate * 100m, 4);
            return new FeeProbeInternal(percent, saved, saved is { } current && Math.Abs(current - percent) > Tolerance, null);
        }
        catch (ExchangeKeyRejectedException)
        {
            return new FeeProbeInternal(null, saved, false, "Т-Инвест не принимает токен аккаунта");
        }
        catch (SecretUnreadableException)
        {
            return new FeeProbeInternal(null, saved, false, "Токен аккаунта не читается");
        }
        catch (ExchangeException exception)
        {
            return new FeeProbeInternal(null, saved, false, $"Брокер не ответил на подсказку: {exception.Message}");
        }
    }
}
