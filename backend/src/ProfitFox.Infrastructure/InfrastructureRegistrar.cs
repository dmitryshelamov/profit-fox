using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using ProfitFox.Application.Commands.Backtests.ExecuteBacktest;
using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Queries.Preview;
using ProfitFox.Application.Services.Candidates;
using ProfitFox.Application.Services.Ideas;
using ProfitFox.Application.Services.Market;
using ProfitFox.Application.Services.Trades;
using ProfitFox.Infrastructure.Clients.Bybit;
using ProfitFox.Infrastructure.Clients.MarketData;
using ProfitFox.Infrastructure.Clients.TInvest;
using ProfitFox.Infrastructure.Mediatr;
using ProfitFox.Infrastructure.Persistence.Postgres;
using ProfitFox.Infrastructure.Security;

namespace ProfitFox.Infrastructure;

public static class InfrastructureRegistrar
{
    /// <summary>
    ///     MediatR with the handlers of Application, the market-data service, the database of the bench with its repositories and
    ///     migrations, the reader of Bybit and the protector of the secrets of the accounts, the clock, the repeats of a dropped
    ///     read of a backtest, the memory of the preview, one for the process, and the default settings of the scanner of
    ///     ideas, which the Worker replaces by its own. A setting that is not there stops the start here, before anything runs.
    /// </summary>
    /// <exception cref="InvalidOperationException">A setting is not set.</exception>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        MediatrRegistrar.Configure(services);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new HistoryRepeats());
        services.AddSingleton<PreviewHistoryCache>();
        services.AddSingleton(new ScannerSettings());
        services.AddSingleton(new IdeasSettings());
        services.AddSingleton(new TradingSettings());
        // The switches of the trades on the shares (change take-moex-idea-trades, design.md, decision 17): read by the API — the
        // entry, the button and the state of the risk — and by the trading Worker; off unless the host turns them on.
        // Read when first resolved, from the configuration the host ends with.
        services.AddSingleton(_ => configuration.GetSection("Trading:TInvest").Get<TInvestTrading>() ?? new TInvestTrading());
        // The pilot of candidates is off unless the Worker gives its own section (change add-idea-candidate-shadow).
        services.AddSingleton(new CandidateSettings());
        services.AddSingleton<CandidatePilot>();
        services.AddTransient<IdeaLibrary>();
        services.AddTransient<EntryContextReader>();
        services.AddSingleton<ShareReads>();
        // The price and the step of the pair of a trade for its stop by hand (change edit-share-trade-stop-and-end, decision 1).
        services.AddTransient<ITradeQuotes, TradeQuotes>();
        services.AddSingleton<LiveCandleHub>();
        // The limit of the reads of the page of a pair, one for the process: the journal tells of each step once a minute.
        services.AddSingleton<PageReads>();
        services.AddSingleton<ChartPairs>();
        services.AddSingleton<AnswerMemory>();
        services.AddSingleton<PairBookReads>();

        MarketDataRegistrar.Configure(configuration, services);

        PostgresRegistrar.Configure(configuration, services);

        // The accounts of the exchange (change add-exchange-accounts): the reader of Bybit and the protector of the secrets,
        // which reads the master key only when it is used.
        BybitRegistrar.Configure(configuration, services);
        SecurityRegistrar.Configure(configuration, services);

        // The accounts of the broker T-Invest (change add-tinvest-accounts): the reader of T-Invest over one channel to the
        // official address.
        TInvestRegistrar.Configure(configuration, services);

        return services;
    }

    /// <summary>
    ///     The check of the master key <c>ExchangeAccounts:MasterKey</c> when the host starts (change add-exchange-accounts,
    ///     design.md, decisions 1 and 2): without it, or with a key that is not 32 bytes in base64, the host does not start.
    ///     The API calls it, and the trading Worker (change take-idea-trades, design.md, decision 2); the other Workers start
    ///     without the master key and never decrypt a secret.
    /// </summary>
    public static IServiceCollection RequireMasterKey(this IServiceCollection services)
    {
        SecurityRegistrar.RequireAtStart(services);
        return services;
    }

    /// <summary>
    ///     The check of the settings <c>TInvest</c> when the host starts (change add-tinvest-accounts, design.md, decision 5):
    ///     the token of T-Invest goes only to the official address of Invest API, and in <paramref name="development" /> also to
    ///     an https address of this machine; another address stops the start, and the message names <c>TInvest:Endpoint</c>.
    ///     A root file of T-Invest that is there and does not read stops the start as well when
    ///     <paramref name="unreadableRootStopsStart" /> — the API; the Worker passes false, starts with one error that names
    ///     the file and has T-Invest unavailable: a problem of T-Invest never stops the trading of Bybit.
    /// </summary>
    public static IServiceCollection RequireTInvestEndpoint(this IServiceCollection services, bool development, bool unreadableRootStopsStart)
    {
        TInvestRegistrar.RequireAtStart(services, development, unreadableRootStopsStart);
        return services;
    }

    /// <summary>
    ///     The value of a setting that must be there.
    /// </summary>
    /// <exception cref="InvalidOperationException">The setting is not set or is empty.</exception>
    internal static string Setting(IConfiguration configuration, string key)
    {
        return configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"The setting {key} is not set.");
    }
}
