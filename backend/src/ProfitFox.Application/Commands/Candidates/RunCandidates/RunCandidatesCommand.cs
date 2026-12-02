using MediatR;

using Microsoft.Extensions.Logging;

using ProfitFox.Application.Ports.Exchange;
using ProfitFox.Application.Ports.MarketData;
using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Repositories;

namespace ProfitFox.Application.Commands.Candidates.RunCandidates;

/// <summary>
///     Runs the processor of the pilot of candidates (change add-idea-candidate-shadow, design.md, decision 2) as the Worker
///     <see cref="Worker" /> that holds its lease, until the request is cancelled — the Worker stops or loses the lease. A
///     pass follows <see cref="CandidateSettings.PollInterval" /> while the pilot is on or work is left, and
///     <see cref="CandidateSettings.IdlePollInterval" /> otherwise; a failed pass is logged and the next goes on. It ends with
///     <c>true</c>.
/// </summary>
public sealed record RunCandidatesCommand(string Worker) : IRequest<bool>;

internal sealed class RunCandidatesCommandHandler(
    ICandidateRepository candidates,
    IIdeaRepository ideas,
    ILivePairFeed feed,
    IExchangeMarket market,
    IRecentHistory history,
    IInstrumentCatalog catalog,
    CandidatePilot pilot,
    TimeProvider time,
    ILogger<CandidateProcessor> logger) : IRequestHandler<RunCandidatesCommand, bool>
{
    public async Task<bool> Handle(RunCandidatesCommand request, CancellationToken cancellationToken)
    {
        // The subscriptions of the live pairs live as long as the lease (change use-live-book-in-candidate-pilot, design.md,
        // decision 2): a lost lease closes them, and the next holder opens its own.
        await using var processor = new CandidateProcessor(candidates, ideas, feed, market, history, catalog, pilot, time, logger);
        logger.LogInformation(
            "The pilot of candidates runs on {Worker}: {State}.",
            request.Worker,
            pilot.Profile is null ? "new decisions are off" : $"version {pilot.Profile.Version}, {(pilot.Profile.AllPairs ? "every pair" : $"{pilot.Profile.Symbols.Count} pairs")}, {pilot.Profile.Combos.Count} combinations");
        while (!cancellationToken.IsCancellationRequested)
        {
            bool work = false;
            try
            {
                work = await processor.PassAsync(cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogError(exception, "A pass of the pilot of candidates failed.");
            }

            try
            {
                await Task.Delay(pilot.Enabled || work ? pilot.Settings.PollInterval : pilot.Settings.IdlePollInterval, time, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        return true;
    }
}
