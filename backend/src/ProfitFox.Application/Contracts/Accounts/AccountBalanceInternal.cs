namespace ProfitFox.Application.Contracts.Accounts;

/// <summary>
///     What «Показать» reads at the exchange (spec exchange-accounts «Баланс по запросу», «Режим маржи аккаунта»): the free
///     money of the unified account in USDT and its margin mode now, as Bybit names it. For an account of T-Invest (change
///     add-tinvest-accounts, spec «Баланс счёта Т-Инвест») the free roubles, the margin trading now as it is kept, the tariff
///     of the owner and whether the token may still trade with the account.
/// </summary>
public sealed record AccountBalanceInternal(decimal Free, string? MarginMode, string Currency = AccountBalanceInternal.Usdt, string? Tariff = null, bool Tradable = true)
{
    public const string Usdt = "USDT";

    public const string Rub = "RUB";
}
