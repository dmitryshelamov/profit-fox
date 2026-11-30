using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The currency of an exchange as the API and the database write it (change add-moex-shares): <c>USDT</c> for Bybit,
///     <c>RUB</c> for T-Invest.
/// </summary>
public static class Currencies
{
    public const string Usdt = "USDT";

    public const string Rub = "RUB";

    public static string Of(Exchange exchange)
    {
        return exchange == Exchange.TInvest ? Rub : Usdt;
    }
}
