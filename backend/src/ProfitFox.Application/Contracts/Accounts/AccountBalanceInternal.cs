namespace ProfitFox.Application.Contracts.Accounts;

/// <summary>
///     What «Показать» reads at the exchange (spec exchange-accounts «Баланс по запросу», «Режим маржи аккаунта»): the free
///     money of the unified account in USDT and its margin mode now, as Bybit names it. For an account of T-Invest (change
///     add-tinvest-accounts, spec «Баланс счёта Т-Инвест») the free roubles, the margin trading now as it is kept, the tariff
///     of the owner and whether the token may still trade with the account. <paramref name="NotRead" /> is why the free money
///     was not read at the exchange — the token no longer sees the account at the broker —, null when it was read;
///     <paramref name="Free" /> is then nought and no balance (third round of the review, finding 4).
/// </summary>
public sealed record AccountBalanceInternal(decimal Free, string? MarginMode, string Currency = AccountBalanceInternal.Usdt, string? Tariff = null, bool Tradable = true, string? NotRead = null)
{
    /// <summary>
    ///     Whether <see cref="Free" /> was read at the exchange.
    /// </summary>
    public bool Read => NotRead is null;

    public const string Usdt = "USDT";

    public const string Rub = "RUB";
}
