using ProfitFox.Domain.ValueObjects.MarketData.Enums;

namespace ProfitFox.Domain.Entities.Accounts;

/// <summary>
///     An account of an exchange the bench trades by (change add-exchange-accounts, spec exchange-accounts «Список
///     аккаунтов»): its name, one of its kind without regard to case among the accounts of every exchange, and when it was
///     added. An account of Bybit has the UID Bybit named when the key was checked and the API key in full; the secret of the
///     key is not part of it: only the store keeps it, encrypted. The margin mode is the one Bybit named when it was last read —
///     at the addition or at «Показать» — as Bybit names it, null when none was read (design.md, decision 11). How the trading
///     Worker reads it (change take-idea-trades, design.md, decision 3): by the stream or by polling — null while it has no
///     trades —, since when, and from which moment it reads the fills by REST.
/// </summary>
/// <remarks>
///     An account of T-Invest (change add-tinvest-accounts, design.md, decision 1) has no UID and no API key: it has the
///     number and the name of the account at the broker and the tariff of the owner as T-Invest last named it. Its token is
///     kept as the secret of Bybit is, and its margin trading is kept in <see cref="MarginMode" /> as
///     <see cref="MarginEnabled" /> or <see cref="MarginDisabled" />, null when it is not known. The exchange of an account
///     never changes.
/// </remarks>
public sealed record ExchangeAccount(
    Guid Id,
    string Name,
    long? Uid,
    string? ApiKey,
    DateTimeOffset CreatedAt,
    string? MarginMode = null,
    string? Feed = null,
    DateTimeOffset? FeedChangedAt = null,
    DateTimeOffset? FillsCursorAt = null,
    Exchange Exchange = Exchange.Bybit,
    string? BrokerAccount = null,
    string? BrokerAccountName = null,
    string? Tariff = null)
{
    /// <summary>
    ///     The margin trading of an account of T-Invest is on: T-Invest gives the margin attributes of the account.
    /// </summary>
    public const string MarginEnabled = "MARGIN_ENABLED";

    /// <summary>
    ///     The margin trading of an account of T-Invest is off: T-Invest refuses the margin attributes as not available.
    /// </summary>
    public const string MarginDisabled = "MARGIN_DISABLED";

    /// <summary>
    ///     The API key of an account of Bybit, for a call of Bybit.
    /// </summary>
    /// <exception cref="InvalidOperationException">The account is not of Bybit: it has no API key.</exception>
    public string BybitKey => Exchange == Exchange.Bybit && ApiKey is { } key
        ? key
        : throw new InvalidOperationException($"The account {Id} is not an account of Bybit: it has no API key.");
}
