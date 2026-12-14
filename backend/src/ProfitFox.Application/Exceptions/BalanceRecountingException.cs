namespace ProfitFox.Application.Exceptions;

/// <summary>
///     The broker T-Invest counts the limits of the account anew (change add-tinvest-accounts, spec exchange-accounts «Идёт
///     пересчёт лимитов»): there is no number of the free roubles yet, and the request is to be repeated; the API answers 503.
/// </summary>
public sealed class BalanceRecountingException()
    : Exception("Т-Инвест пересчитывает лимиты счёта: повторите запрос через минуту.");
