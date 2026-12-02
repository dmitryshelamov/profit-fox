using Npgsql;

using ProfitFox.Application.Commands.Candidates.RunCandidates;
using ProfitFox.Application.Commands.Runs.RunNext;
using ProfitFox.Application.Services.Candidates;
using ProfitFox.Domain.Repositories;
using ProfitFox.Infrastructure.Persistence.Postgres;
using ProfitFox.Worker.Logging;

namespace ProfitFox.Worker.BackgroundServices;

/// <summary>
///     The lane of the Worker for the pilot of candidates (change add-idea-candidate-shadow, design.md, decision 2): one Worker
///     of the bench holds the lease of the processor, follows the public book and trades of its pairs by the socket (change
///     use-live-book-in-candidate-pilot) and moves the virtual attempts; the others try to
///     take it every <see cref="WorkerSettings.LeaseRenewal" /> and take the work over once the holder stopped; a Worker with
///     the pilot on takes it over at once from one with it off. The lease tells whether the pilot takes new decisions. With the pilot off the lane still finishes the attempts and positions left, and
///     asks nothing of the exchange and subscribes to nothing while there are none.
/// </summary>
internal sealed class CandidateBackgroundService(
    NpgsqlDataSource database,
    IServiceScopeFactory scopes,
    ICandidateLeaseRepository lease,
    ICandidateRepository candidates,
    CandidatePilot pilot,
    WorkerSettings worker,
    TimeProvider time,
    ILogger<CandidateBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await BenchSchema.WaitFor(database, worker.SchemaPollInterval, new LogWriter(logger), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                bool taken = false;
                try
                {
                    taken = await Take(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(exception, "The Worker could not ask for the lease of the pilot of candidates.");
                }

                if (!taken || !await Process(stoppingToken))
                {
                    await Task.Delay(worker.LeaseRenewal, time, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The Worker is shut down.
        }
        finally
        {
            try
            {
                await lease.ReleaseAsync(worker.Name, CancellationToken.None);
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "The Worker could not give the lease of the pilot of candidates up.");
            }
        }
    }

    // The profile is kept before the lease is asked, so a Worker with the pilot on tells it at once and takes the lease over
    // from one with it off.
    private async Task<bool> Take(CancellationToken cancellationToken)
    {
        if (pilot.Profile is not null && !pilot.Registered)
        {
            await pilot.RegisterAsync(candidates, logger, cancellationToken);
        }

        return await lease.TakeAsync(worker.Name, worker.LeaseDuration, pilot.Enabled, pilot.Profile?.Version, cancellationToken);
    }

    // The processor while the lease holds; false when it failed.
    private async Task<bool> Process(CancellationToken stoppingToken)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var done = new CancellationTokenSource();
        Task keeper = LeaseKeeper.KeepAsync(Take, worker, time, work, done.Token);
        try
        {
            await scopes.SendAsync(new RunCandidatesCommand(worker.Name), work.Token);
            return true;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            if (exception is OperationCanceledException)
            {
                logger.LogWarning("The pilot of candidates lost its lease and stopped.");
                return false;
            }

            logger.LogError(exception, "The pilot of candidates stopped.");
            return false;
        }
        finally
        {
            await done.CancelAsync();
            await keeper;
        }
    }
}
