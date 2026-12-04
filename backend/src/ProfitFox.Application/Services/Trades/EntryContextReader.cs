using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Ports.Security;
using ProfitFox.Domain.Entities.Accounts;
using ProfitFox.Domain.Entities.Ideas;
using ProfitFox.Domain.Entities.Trades;
using ProfitFox.Domain.ValueObjects.Graph.Enums;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts;
using ProfitFox.Domain.ValueObjects.Accounts.Enums;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Services.Trades;

/// <summary>
///     Reads everything an entry is counted from, anew for each count (change take-idea-trades, design.md, decision 7): the
///     idea and the settings from the base; the account asked for or that of the settings, or the first one; the amount asked
///     for, or the default one, or the limit of a trade; from Bybit the last price and the rules of the pair, and with the key
///     of the account its permissions, its margin mode, the positions of the pair and its free USDT
///     (<see cref="IExchangeKeyInspector.FreeAsync" />); and the counters of the base. A key Bybit does not take, or one that
///     may withdraw, leaves the rest of the account unread, and the checks name it. Only an account of Bybit enters an idea
///     (change add-tinvest-accounts, design.md, decision 4): the first account is the first of Bybit, and an account of another
///     exchange is refused unread.
/// </summary>
public sealed class EntryContextReader(
    IIdeaRepository ideas,
    ITradeSettingsRepository settings,
    IExchangeAccountRepository accounts,
    ITradeRepository trades,
    ITradeHaltRepository halt,
    ITraderLeaseRepository trader,
    IExchangeMarket market,
    IExchangeTrading trading,
    IExchangeKeyInspector keys,
    ISecretProtector protector,
    IShareBroker broker,
    ITInvestAccountReader tinvest,
    IInstrumentCatalog catalog,
    ITradingCalendarProvider calendars,
    TInvestTrading switches,
    ShareReads reads,
    TimeProvider time)
{
    /// <summary>
    ///     Reads what the entry into an idea counts by. An idea of a share is read at T-Invest (change take-moex-idea-trades,
    ///     design.md, decision 4): the dialog keeps the reads of the account 5 seconds, the entry — <paramref name="fresh" />
    ///     — reads all anew.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no idea or no account of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">The exchange did not answer.</exception>
    /// <exception cref="ExchangeException">The exchange refused a read for another reason.</exception>
    public async Task<EntryContext> ReadAsync(Guid ideaId, Guid? accountId, decimal? amount, CancellationToken cancellationToken, bool fresh = false)
    {
        Idea idea = await ideas.FindAsync(ideaId, cancellationToken) ?? throw new KeyNotFoundException($"There is no idea {ideaId}.");
        if (idea.Exchange == Exchange.TInvest)
        {
            return await ReadShareAsync(idea, accountId, amount, fresh, cancellationToken);
        }

        decimal price = await market.PriceAsync(idea.Symbol, cancellationToken) ?? 0m;
        PairRules? rules = await market.RulesAsync(idea.Symbol, cancellationToken);
        return await ReadBybitAsync(EntryIntent.Of(idea), price, rules, accountId, amount, cancellationToken);
    }

    /// <summary>
    ///     Reads what the entry by hand without an idea counts by (change add-manual-trades, design.md, decision 3; spec
    ///     manual-trades «Расчёт ручного входа»): the same as the entry into an idea of Bybit, with the pair, the side and the
    ///     levels typed. Only a perpetual pair Bybit knows is entered.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Bybit does not know the pair, or there is no account of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<EntryContext> ReadManualAsync(EntryIntent intent, Guid? accountId, decimal? amount, CancellationToken cancellationToken)
    {
        PairRules rules = await market.RulesAsync(intent.Symbol, cancellationToken) ?? throw new KeyNotFoundException($"There is no perpetual pair {intent.Symbol} on Bybit.");
        decimal price = await market.PriceAsync(intent.Symbol, cancellationToken) ?? 0m;
        return await ReadBybitAsync(intent, price, rules, accountId, amount, cancellationToken);
    }

    /// <summary>
    ///     Reads what an add to the position of a trade counts by (change add-to-trade, design.md, decision 2): the trade with its
    ///     orders, the settings of its exchange, the last price and the rules of its pair, the account of the trade read at Bybit
    ///     with its key — its margin mode, the positions of the pair and its free USDT —, and the counters of the base. A trade
    ///     on a share is read without the broker: its add is refused by the checks.
    /// </summary>
    /// <exception cref="KeyNotFoundException">There is no trade of the id.</exception>
    /// <exception cref="ExchangeUnavailableException">Bybit did not answer.</exception>
    /// <exception cref="ExchangeException">Bybit refused a read for another reason.</exception>
    public async Task<AddContext> ReadAddAsync(Guid tradeId, decimal amount, CancellationToken cancellationToken)
    {
        TradeBook book = await trades.BookAsync(tradeId, cancellationToken) ?? throw new KeyNotFoundException($"There is no trade {tradeId}.");
        Trade trade = book.Trade;
        TradeSettings risk = await settings.GetAsync(trade.Exchange, cancellationToken);
        decimal price = 0m;
        PairRules? rules = null;
        EntryAccount? state = null;
        ExchangeAccount? account = trade.AccountId is { } id ? await accounts.FindAsync(id, cancellationToken) : null;
        if (!trade.OnShare)
        {
            price = await market.PriceAsync(trade.Symbol, cancellationToken) ?? 0m;
            rules = await market.RulesAsync(trade.Symbol, cancellationToken);
            state = account is null ? null : (await Read(account, trade.Symbol, cancellationToken)).Item1;
        }

        (int open, decimal openAmount, bool taken) = await trades.CountersAsync(trade.Exchange, trade.AccountId, trade.Symbol, cancellationToken);
        TradeHalt ban = await halt.GetAsync(trade.Exchange, cancellationToken);
        bool alive = (await trader.StateAsync(cancellationToken))?.Alive ?? false;
        var input = new AddInput(trade, book.Orders, risk, amount, state, price, rules, new EntryCounters(ban.Halted, alive, open, openAmount, taken), time.GetUtcNow());
        return new AddContext(input, account);
    }

    // The settings, the account, its reads at Bybit and the counters of an entry on Bybit, by an idea or by hand.
    private async Task<EntryContext> ReadBybitAsync(EntryIntent intent, decimal price, PairRules? rules, Guid? accountId, decimal? amount, CancellationToken cancellationToken)
    {
        TradeSettings risk = await settings.GetAsync(Exchange.Bybit, cancellationToken);
        ExchangeAccount? account = await Account(accountId ?? risk.DefaultAccountId, accountId is not null, cancellationToken);
        decimal chosen = amount ?? risk.DefaultAmount ?? risk.MaxAmount ?? 0m;
        (EntryAccount? state, ExchangeCredentials? credentials) = account is null ? (null, null) : await Read(account, intent.Symbol, cancellationToken);

        (int open, decimal openAmount, bool taken) = await trades.CountersAsync(Exchange.Bybit, account?.Id, intent.Symbol, cancellationToken);
        TradeHalt ban = await halt.GetAsync(Exchange.Bybit, cancellationToken);
        bool alive = (await trader.StateAsync(cancellationToken))?.Alive ?? false;
        var input = new EntryInput(intent, risk, chosen, state, price, rules, new EntryCounters(ban.Halted, alive, open, openAmount, taken), time.GetUtcNow());
        return new EntryContext(input, account, credentials);
    }

    private async Task<ExchangeAccount?> Account(Guid? id, bool asked, CancellationToken cancellationToken)
    {
        if (id is { } wanted)
        {
            ExchangeAccount? found = await accounts.FindAsync(wanted, cancellationToken);
            if (found is not null || asked)
            {
                return found ?? throw new KeyNotFoundException($"There is no account {wanted}.");
            }
        }

        // The first account of Bybit: the trades by ideas go on Bybit only (change add-tinvest-accounts, design.md, decision 4).
        return (await accounts.AllAsync(cancellationToken)).FirstOrDefault(account => account.Exchange == Exchange.Bybit);
    }

    private async Task<(EntryAccount, ExchangeCredentials?)> Read(ExchangeAccount account, string symbol, CancellationToken cancellationToken)
    {
        // An account trades on its own exchange (change add-tinvest-accounts, spec exchange-accounts «Аккаунт торгует на своей
        // бирже»): an account of T-Invest is refused before any call of an exchange, and its token is not decrypted.
        if (account.Exchange != Exchange.Bybit)
        {
            return (Refused(account, $"Аккаунт «{account.Name}» — Т-Инвест, а {symbol} торгуется на Bybit"), null);
        }

        ExchangeCredentials credentials;
        try
        {
            ProtectedSecret secret = await accounts.SecretAsync(account.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no account {account.Id}.");
            credentials = new ExchangeCredentials(account.BybitKey, protector.Reveal(account.Id, secret));
        }
        catch (SecretUnreadableException)
        {
            return (Refused(account, "Секрет аккаунта не читается: удалите аккаунт и добавьте его заново"), null);
        }

        try
        {
            ExchangeKeyInfo key = await keys.InspectAsync(credentials.ApiKey, credentials.Secret, cancellationToken);
            if (ExchangeKeyRules.Check(key) is { } problem)
            {
                return (Refused(account, problem.Code == "WithdrawPermission" ? "У ключа аккаунта есть право вывода" : $"Ключ аккаунта не подходит: {problem.Reason}"), credentials);
            }
        }
        catch (ExchangeKeyRejectedException exception)
        {
            return (Refused(account, $"Bybit не принимает ключ аккаунта: {exception.Message}"), credentials);
        }

        string? mode = await keys.MarginModeAsync(credentials.ApiKey, credentials.Secret, cancellationToken);
        await accounts.SetMarginModeAsync(account.Id, mode, cancellationToken);
        IReadOnlyList<ExchangePosition> positions = await trading.PositionsAsync(credentials, symbol, cancellationToken);
        decimal free = await keys.FreeAsync(credentials.ApiKey, credentials.Secret, cancellationToken);
        return (new EntryAccount(account.Id, account.Name, null, mode, positions, free), credentials);
    }

    // An idea of a share (change take-moex-idea-trades, design.md, decisions 3, 4 and 17): the set, the ban and the counters of
    // T-Invest; the account of T-Invest asked for, the default of the set or the first one; the terms of the share from the
    // catalog, the calendar, and the reads of the broker by the token of the account.
    private async Task<EntryContext> ReadShareAsync(Idea idea, Guid? accountId, decimal? amount, bool fresh, CancellationToken cancellationToken)
    {
        TradeSettings risk = await settings.GetAsync(Exchange.TInvest, cancellationToken);
        ExchangeAccount? account = await ShareAccount(accountId ?? risk.DefaultAccountId, accountId is not null, cancellationToken);
        decimal chosen = amount ?? risk.DefaultAmount ?? risk.MaxAmount ?? 0m;
        ShareTerms? terms = (await catalog.Shares(cancellationToken)).FirstOrDefault(instrument => instrument.Symbol == idea.Symbol)?.Share;
        TradingCalendar calendar = await calendars.Get(Exchange.TInvest, cancellationToken);
        EntryAccount? state = null;
        ExchangeCredentials? credentials = null;
        decimal price = 0m;
        bool? open = null, margin = null;
        long? shortLots = null;
        decimal? free = null;
        bool recounting = false;
        decimal foreign = 0m;
        string? paused = null;
        if (account is not null && account.Exchange != Exchange.TInvest)
        {
            state = Refused(account, $"Аккаунт «{account.Name}» — Bybit, а {idea.Symbol} торгуется через Т-Инвест");
        }
        else if (account is { BrokerAccount: { } number })
        {
            string? problem = null;
            try
            {
                ProtectedSecret secret = await accounts.SecretAsync(account.Id, cancellationToken) ?? throw new KeyNotFoundException($"There is no account {account.Id}.");
                credentials = ExchangeCredentials.TInvest(protector.Reveal(account.Id, secret), number);
            }
            catch (SecretUnreadableException)
            {
                problem = "Токен аккаунта не читается: удалите аккаунт и добавьте его заново";
            }

            if (credentials is { } token)
            {
                try
                {
                    IReadOnlyList<BrokerAccountInfo> told = await reads.GetAsync(account.Id, "accounts", fresh, () => tinvest.AccountsAsync(token.Secret, cancellationToken));
                    problem = TokenProblem(told.FirstOrDefault(found => found.Id == number));
                    if (terms is not null)
                    {
                        price = await broker.LastPriceAsync(token, terms.Uid, cancellationToken) ?? 0m;
                        open = (await broker.TradingStatusAsync(token, terms.Uid, cancellationToken)).Open;
                        IReadOnlyList<ExchangePosition> positions = await reads.GetAsync(account.Id, "positions", fresh, () => broker.PositionsAsync(token, cancellationToken));
                        foreign = positions.FirstOrDefault(position => position.Symbol == terms.Uid)?.Size ?? 0m;
                        if (idea.Side == EntrySide.Short)
                        {
                            MarginTrading trading = await reads.GetAsync(account.Id, "margin", fresh, () => tinvest.MarginAsync(token.Secret, number, cancellationToken));
                            margin = trading switch
                            {
                                MarginTrading.Enabled => true,
                                MarginTrading.Disabled => false,
                                _ => null
                            };
                            shortLots = price > 0 ? await reads.GetAsync(account.Id, $"short:{terms.Uid}", fresh, () => broker.MaxShortLotsAsync(token, terms.Uid, price, cancellationToken)) : null;
                        }
                        else
                        {
                            TInvestFree money = await reads.GetAsync(account.Id, "free", fresh, () => tinvest.FreeAsync(token.Secret, number, cancellationToken));
                            (free, recounting) = (money.Rubles, money.Recounting);
                        }
                    }
                }
                catch (ExchangeKeyRejectedException)
                {
                    problem = "Т-Инвест не принимает токен аккаунта";
                }
                catch (ExchangePausedException exception)
                {
                    // A read the limiter put off is a reason of a check, not a wait (design.md, decision 4).
                    int seconds = Math.Max(1, (int)Math.Ceiling((exception.RetryAt - time.GetUtcNow()).TotalSeconds));
                    paused = $"Т-Инвест ограничил запросы, повторите через {seconds} с";
                }
            }

            state = new EntryAccount(account.Id, account.Name, problem, null, [], free);
        }

        (int open, decimal openAmount, bool taken) counters = await trades.CountersAsync(Exchange.TInvest, account?.Id, idea.Symbol, cancellationToken);
        TradeHalt ban = await halt.GetAsync(Exchange.TInvest, cancellationToken);
        bool alive = (await trader.StateAsync(cancellationToken))?.Alive ?? false;
        var input = new EntryInput(idea, risk, chosen, state, price, null, new EntryCounters(ban.Halted, alive, counters.open, counters.openAmount, counters.taken), time.GetUtcNow())
        {
            Share = new ShareEntry(terms, calendar, switches.Enabled, switches.ShortsOn, open, margin, shortLots, free, recounting, foreign, paused)
        };
        return new EntryContext(input, account, credentials) { Terms = terms };
    }

    // The token may trade on the account (spec trade-risk «Токен счёта действует»): the account is the token's, open, and the
    // access is full.
    private static string? TokenProblem(BrokerAccountInfo? account)
    {
        return account switch
        {
            null => "Счёта аккаунта нет среди счетов токена",
            { Status: not BrokerAccountStatus.Open } => "Счёт брокера закрыт",
            { Access: not BrokerAccess.Full } => "Токен аккаунта не может торговать: доступ к счёту не полный",
            _ => null
        };
    }

    private async Task<ExchangeAccount?> ShareAccount(Guid? id, bool asked, CancellationToken cancellationToken)
    {
        if (id is { } wanted)
        {
            ExchangeAccount? found = await accounts.FindAsync(wanted, cancellationToken);
            if (found is not null || asked)
            {
                return found ?? throw new KeyNotFoundException($"There is no account {wanted}.");
            }
        }

        return (await accounts.AllAsync(cancellationToken)).FirstOrDefault(account => account.Exchange == Exchange.TInvest);
    }

    private static EntryAccount Refused(ExchangeAccount account, string reason)
    {
        return new EntryAccount(account.Id, account.Name, reason, null, [], null);
    }
}

/// <summary>
///     What an add to the position of a trade was counted from, with the account of the trade; null once it was removed (change
///     add-to-trade, design.md, decision 2).
/// </summary>
public sealed record AddContext(AddInput Input, ExchangeAccount? Account);

/// <summary>
///     What an entry was counted from, with the account and its key for the calls that follow; the key is null when the secret
///     could not be read.
/// </summary>
public sealed record EntryContext(EntryInput Input, ExchangeAccount? Account, ExchangeCredentials? Credentials)
{
    /// <summary>
    ///     The terms of the share of an idea of a share (change take-moex-idea-trades); null on Bybit.
    /// </summary>
    public ShareTerms? Terms { get; init; }
}
