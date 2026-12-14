using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Domain.Entities.Accounts;

namespace ProfitFox.Application.Commands.Accounts.Base;

/// <summary>
///     The margin trading of an account of T-Invest as the account keeps it (change add-tinvest-accounts, design.md, decision
///     1): <see cref="ExchangeAccount.MarginEnabled" />, <see cref="ExchangeAccount.MarginDisabled" />, or null — «—» —
///     when the answer of T-Invest does not tell it.
/// </summary>
internal static class TInvestMargin
{
    public static string? Kept(MarginTrading margin)
    {
        return margin switch
        {
            MarginTrading.Enabled => ExchangeAccount.MarginEnabled,
            MarginTrading.Disabled => ExchangeAccount.MarginDisabled,
            _ => null
        };
    }
}
