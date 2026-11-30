namespace ProfitFox.Domain.ValueObjects.Accounts.Enums;

/// <summary>
///     The kind of an account of T-Invest (change add-tinvest-accounts, design.md, decision 2): a broker account, an
///     individual investment account, an invest box, or another kind — a deposit, a debit or a saving account and the like.
/// </summary>
public enum BrokerAccountKind
{
    Broker,
    Iis,
    InvestBox,
    Other
}
