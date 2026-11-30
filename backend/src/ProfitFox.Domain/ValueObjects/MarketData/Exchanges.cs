using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.ValueObjects.MarketData;

/// <summary>
///     The names of the exchanges as the API and the database write them (change add-moex-shares): <c>bybit</c> and
///     <c>tinvest</c>.
/// </summary>
public static class Exchanges
{
    private static readonly (Exchange Exchange, string Name)[] Names = [(Exchange.Bybit, "bybit"), (Exchange.TInvest, "tinvest")];

    /// <summary>
    ///     The names as a refusal lists them: «bybit, tinvest».
    /// </summary>
    public static string Listed { get; } = string.Join(", ", Names.Select(known => known.Name));

    public static bool TryParse(string? name, out Exchange exchange)
    {
        foreach ((Exchange known, string text) in Names)
        {
            if (text == name)
            {
                exchange = known;
                return true;
            }
        }

        exchange = default;
        return false;
    }

    public static string Name(Exchange exchange)
    {
        foreach ((Exchange known, string text) in Names)
        {
            if (known == exchange)
            {
                return text;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(exchange), exchange, "not an exchange of the bench");
    }
}
