using System.Text.Json;

using MediatR;

using ProfitFox.Application.Commands.Strategies.Base;
using ProfitFox.Application.Contracts.Backtests;
using ProfitFox.Application.Contracts.Backtests.Converters;
using ProfitFox.Application.Exceptions;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.MarketData;
using ProfitFox.Domain.Entities.Backtests;
using ProfitFox.Domain.Entities.Strategies;
using ProfitFox.Domain.Exceptions;
using ProfitFox.Domain.Repositories;
using ProfitFox.Domain.Services.Backtests;
using ProfitFox.Domain.Services.Graph;
using ProfitFox.Domain.Services.Signals;
using ProfitFox.Domain.ValueObjects.Backtests;
using ProfitFox.Domain.ValueObjects.Graph;
using ProfitFox.Domain.ValueObjects.MarketData;
using ProfitFox.Domain.ValueObjects.MarketData.Enums;
using ProfitFox.Domain.ValueObjects.Trades;

namespace ProfitFox.Application.Commands.Backtests.EnqueueBacktest;

/// <summary>
///     The request is checked whole before anything is written: the version of the strategy, its graph by the rules of its
///     kind with the saved signals it points at, and the settings with the listed pairs and the clock. A backtest keeps the
///     expanded graph of the version, so a later version or the deletion of the strategy does not change it.
/// </summary>
internal sealed class EnqueueBacktestCommandHandler(
    IStrategyRepository strategies,
    ISignalRepository signals,
    IInstrumentCatalog instruments,
    IBacktestRepository backtests,
    TimeProvider time,
    TInvestSettings? tinvest = null,
    ShareCosts? shareCosts = null) : IRequestHandler<EnqueueBacktestCommand, BacktestInternal>
{
    /// <exception cref="StrategyLibraryException">There is no such strategy or version, or it does not read.</exception>
    /// <exception cref="BacktestRequestException">The graph of the version or a setting has an error.</exception>
    /// <exception cref="HistoryUnavailableException">The catalog of pairs did not answer.</exception>
    public async Task<BacktestInternal> Handle(EnqueueBacktestCommand request, CancellationToken cancellationToken)
    {
        StrategyDocument strategy = await VersionOf(request.Strategy, request.Version, cancellationToken);
        using var graph = JsonDocument.Parse(StrategyGraph.Write(strategy.Graph));
        StrategyGraphCheck check = await StrategyChecks.CheckAsync(signals, graph.RootElement, strategy.Kind, cancellationToken);
        List<BacktestError> errors = [.. check.Errors.Select(error => BacktestError.Of(error) with { Field = error.Field ?? "graph" })];
        string[] listed = [.. (await instruments.LinearUsdtPerpetuals(cancellationToken)).Select(pair => pair.Symbol)];
        // A run of shares (change add-moex-shares) checks its tickers and its graph against the set of shares.
        bool ofShares = request.Request.Exchange == Exchanges.Name(Exchange.TInvest) && tinvest is { Enabled: true };
        string[] shares = ofShares ? [.. (await instruments.Shares(cancellationToken)).Select(share => share.Symbol)] : [];
        if (check.Strategy is { } checkedStrategy)
        {
            List<GraphError> graphErrors = ofShares ? ShareGraphs.Check(checkedStrategy.Graph, shares) : StrategyGraph.CheckNamedPairs(checkedStrategy.Graph, listed);
            errors.AddRange(graphErrors.Select(error => BacktestError.Of(error) with { Field = error.Field ?? "graph" }));
        }

        DateTimeOffset now = time.GetUtcNow();
        var market = new BacktestMarket(tinvest is { Enabled: true }, shares, shareCosts ?? ShareCosts.Default, (tinvest ?? new TInvestSettings()).HistoryStartAt(now));
        BacktestCheck settings = BacktestRules.Check(request.Request, strategy.Graph, strategy.Kind, listed, now, market);
        errors.AddRange(settings.Errors);
        if (errors.Count > 0 || check.Strategy is null || settings.Settings is null)
        {
            throw new BacktestRequestException(errors);
        }

        IReadOnlyList<BacktestSet> sets = BacktestGrid.Of(settings.Settings);
        var backtest = new Backtest
        {
            Id = Guid.NewGuid().ToString("N"),
            StrategyId = strategy.Id,
            StrategyName = strategy.Name,
            StrategyVersion = strategy.Version,
            Kind = strategy.Kind,
            Graph = check.Strategy.Graph,
            Settings = settings.Settings,
            Sets = [.. sets.Select(set => new BacktestSetOutcome(set, Numbers: null))],
            SetCount = sets.Count
        };
        return (await backtests.EnqueueAsync(backtest, cancellationToken)).ToInternal();
    }

    private async Task<StrategyDocument> VersionOf(string name, int? version, CancellationToken cancellationToken)
    {
        if (version is not { } number)
        {
            return await StrategyChecks.ReadAsync(strategies, name, cancellationToken);
        }

        if (!SignalNames.IsValid(name) || await strategies.ReadVersionAsync(name, number, cancellationToken) is not { } read)
        {
            throw new StrategyLibraryException(StrategyProblem.NotFound, $"there is no version {number} of the strategy {name}");
        }

        return read.Strategy ?? throw new StrategyLibraryException(StrategyProblem.Unreadable, string.Join("; ", read.Errors));
    }
}
