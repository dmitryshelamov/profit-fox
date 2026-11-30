namespace ProfitFox.Presentation.Contracts.Accounts;

/// <summary>
///     An account as the API gives it (change add-exchange-accounts, design.md, decisions 8 and 11; change add-tinvest-accounts,
///     design.md, decision 3): its id, name, exchange — <c>bybit</c> or <c>tinvest</c> — and when it was added. An account of
///     Bybit has the UID of Bybit, the API key in full and the margin mode last read, as Bybit names it, null when none. An
///     account of T-Invest has the number and the name of its account at the broker, the margin trading last read —
///     <c>MARGIN_ENABLED</c>, <c>MARGIN_DISABLED</c>, null when not known — and the tariff, and neither a UID nor a key. There
///     is no field of the secret or of the token.
/// </summary>
public sealed record AccountResponse(
    Guid Id,
    string Name,
    string Exchange,
    long? Uid,
    string? ApiKey,
    string? BrokerAccount,
    string? BrokerAccountName,
    string? MarginMode,
    string? Tariff,
    DateTimeOffset CreatedAt);

/// <summary>
///     What an account of Bybit is added with: its name, the API key and its secret.
/// </summary>
public sealed record AddAccountRequest(string? Name, string? ApiKey, string? Secret);

/// <summary>
///     The token of T-Invest whose accounts are asked for (change add-tinvest-accounts, design.md, decision 3): in the body,
///     not in the address, so no journal of access has it.
/// </summary>
public sealed record TInvestBrokersRequest(string? Token);

/// <summary>
///     An account a token of T-Invest sees: its number and name at the broker, its kind — <c>broker</c>, <c>iis</c>,
///     <c>investBox</c>, <c>other</c> —, its status — <c>new</c>, <c>open</c>, <c>closed</c>, <c>unknown</c> —, what the token
///     may do with it — <c>full</c>, <c>readOnly</c>, <c>none</c> —, and whether it can be an account of the bench, with the
///     reason when not.
/// </summary>
public sealed record TInvestBrokerAccountResponse(string Id, string Name, string Kind, string Status, string Access, bool Suitable, string? Reason);

/// <summary>
///     What an account of T-Invest is added with: its name, the token and the number of the account at the broker.
/// </summary>
public sealed record AddTInvestAccountRequest(string? Name, string? Token, string? BrokerAccount);

/// <summary>
///     The new name of an account.
/// </summary>
public sealed record RenameAccountRequest(string? Name);

/// <summary>
///     The money of the account free for a new position, read at its exchange now (design.md, decisions 7 and 11): for Bybit
///     USDT of the unified account and its margin mode; for T-Invest (change add-tinvest-accounts) roubles, the margin trading,
///     the tariff and whether the token may still trade. <paramref name="Read" /> tells whether <paramref name="Free" /> was
///     read at the exchange: when it was not — the token of T-Invest no longer sees the account at the broker —,
///     <paramref name="Free" /> is nought that is no balance, and <paramref name="NotRead" /> is why (third round of the
///     review, finding 4). For Bybit the balance is always read.
/// </summary>
public sealed record AccountBalanceResponse(decimal Free, string? MarginMode, string Currency = "USDT", string? Tariff = null, bool Tradable = true, bool Read = true, string? NotRead = null);
