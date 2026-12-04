using System.Globalization;

using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.Services.Trades;

/// <summary>
///     Numbers as the reasons of the risk module write them: whole sums with a space between thousands (<c>1 000</c>), others
///     with two digits after the point (<c>20.14</c>), and minutes in words.
/// </summary>
public static class TradeTexts
{
    private static readonly NumberFormatInfo Format = new NumberFormatInfo { NumberGroupSeparator = " ", NumberDecimalSeparator = "." };

    /// <summary>
    ///     The sign of a currency of a trade in the texts of the bench: <c>USDT</c>, or <c>₽</c> for the roubles of a share
    ///     (change take-moex-idea-trades).
    /// </summary>
    public static string Currency(string currency)
    {
        return currency == "RUB" ? "₽" : currency;
    }

    /// <summary>
    ///     The name of an exchange in the reasons of the trades: Bybit, or Т-Инвест for the broker of the shares.
    /// </summary>
    public static string Venue(Exchange exchange)
    {
        return exchange == Exchange.TInvest ? "Т-Инвест" : "Bybit";
    }

    /// <summary>
    ///     «лот», «лота» or «лотов» for <paramref name="count" />.
    /// </summary>
    public static string Lots(long count)
    {
        long last = count % 10, tens = count % 100;
        return last == 1 && tens != 11 ? "лот" : last is >= 2 and <= 4 && tens is < 12 or > 14 ? "лота" : "лотов";
    }

    public static string Money(decimal value)
    {
        return value == decimal.Truncate(value) ? value.ToString("#,0", Format) : value.ToString("#,0.00", Format);
    }

    /// <summary>
    ///     A price as Bybit writes it, without the noughts at the end.
    /// </summary>
    public static string Price(decimal value)
    {
        return value.ToString("0.############", CultureInfo.InvariantCulture);
    }

    /// <summary>
    ///     «меньше минуты», «меньше 5 минут», «меньше 21 минуты».
    /// </summary>
    public static string LessThanMinutes(int minutes)
    {
        if (minutes == 1)
        {
            return "меньше минуты";
        }

        return minutes % 10 == 1 && minutes % 100 != 11 ? $"меньше {minutes} минуты" : $"меньше {minutes} минут";
    }

    /// <summary>
    ///     A span of time in short words: «2 ч 12 мин», «12 мин», «40 с» (change add-to-trade).
    /// </summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.FromMinutes(1))
        {
            return $"{Math.Max(0, (int)span.TotalSeconds)} с";
        }

        int hours = (int)span.TotalHours, minutes = span.Minutes;
        return hours > 0 ? minutes > 0 ? $"{hours} ч {minutes} мин" : $"{hours} ч" : $"{minutes} мин";
    }
}
