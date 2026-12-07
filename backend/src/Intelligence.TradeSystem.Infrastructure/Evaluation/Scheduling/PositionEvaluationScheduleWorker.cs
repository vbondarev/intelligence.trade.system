using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal sealed partial class PositionEvaluationScheduleWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<PositionEvaluationScheduleOptions> options,
    TimeProvider timeProvider,
    ILogger<PositionEvaluationScheduleWorker> logger)
    : BackgroundService
{
    private readonly PositionEvaluationScheduleOptions settings = options.Value;
    private Guid? discoveryCursor;
    private Guid? marketCursor;
    private bool preferSingleEarly;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled)
            return;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await SweepAsync(stoppingToken);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    LogSweepFailed(logger, exception.GetType().Name);
                }

                await Task.Delay(settings.PollInterval, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Незавершённое задание станет доступным после истечения аренды.
        }
    }

    internal async Task SweepAsync(CancellationToken stoppingToken)
    {
        if (settings.EarlyTriggersEnabled)
        {
            await PrepareAsync<PositionEvaluationScheduleStore>(DiscoverAsync, stoppingToken);
            await PrepareAsync<PositionEvaluationSignalStore>((store, ct) => store.SeedRecommendationSchedulesAsync(ct), stoppingToken);
            await PrepareAsync<PositionEvaluationSignalStore>((store, ct) => store.ProcessPortfolioPageAsync(ct), stoppingToken);
            await PrepareAsync<PositionEvaluationSignalStore>(async (store, ct) =>
                marketCursor = await store.ReadMarketPageAsync(marketCursor, ct), stoppingToken);
        }
        else
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await DiscoverAsync(scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>(), stoppingToken);
        }

        var completed = 0;
        var claimed = 0;
        var preferEarly = settings.MaxChecksPerSweep == 1 && preferSingleEarly;
        preferSingleEarly = !preferSingleEarly;
        for (; claimed < settings.MaxChecksPerSweep; claimed++)
        {
            stoppingToken.ThrowIfCancellationRequested();
            var early = settings.EarlyTriggersEnabled && preferEarly;
            PositionEvaluationLease? lease;
            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>();
                lease = await store.ClaimAsync(settings.LeaseDuration, stoppingToken, early);
                if (lease is null && settings.EarlyTriggersEnabled)
                    lease = await store.ClaimAsync(settings.LeaseDuration, stoppingToken, !early);
            }

            if (lease is null)
                break;

            preferEarly = !lease.Early;
            if (await ExecuteAttemptAsync(lease, stoppingToken))
                completed++;
        }

        LogSweepCompleted(logger, claimed, completed);
    }

    private async Task DiscoverAsync(PositionEvaluationScheduleStore store, CancellationToken stoppingToken) =>
        discoveryCursor = await store.DiscoverAsync(discoveryCursor, settings.DiscoveryBatchSize, settings.Interval, stoppingToken);

    private async Task PrepareAsync<TStore>(Func<TStore, CancellationToken, Task> operation, CancellationToken stoppingToken)
        where TStore : notnull
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), timeProvider);
        using var prepare = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await operation(scope.ServiceProvider.GetRequiredService<TStore>(), prepare.Token);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            LogSweepFailed(logger, exception.GetType().Name);
        }
    }

    private async Task<bool> ExecuteAttemptAsync(PositionEvaluationLease lease, CancellationToken stoppingToken)
    {
        var excluded = false;
        using var timeout = new CancellationTokenSource(settings.AttemptTimeout, timeProvider);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleExecutor>()
                .EvaluateAsync(lease, settings.Interval, attempt.Token);
            if (result.Outcome == ScheduledPositionEvaluationOutcome.Succeeded)
                return true;

            excluded = result.Outcome == ScheduledPositionEvaluationOutcome.Excluded;
            LogAttemptResult(logger, result.Outcome, result.NotEvaluableReason, result.Failure);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            LogAttemptFailed(logger, "AttemptTimeout");
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            LogAttemptFailed(logger, exception.GetType().Name);
        }

        stoppingToken.ThrowIfCancellationRequested();
        using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), timeProvider);
        using var write = CancellationTokenSource.CreateLinkedTokenSource(writeTimeout.Token, stoppingToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var recorded = await scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>()
                .FinishAsync(lease, settings.Interval, excluded || (lease.Early && !lease.Started), write.Token);

            if (!recorded)
                LogCompletionSkipped(logger);
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            LogCompletionFailed(logger, exception.GetType().Name);
        }

        return false;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Position evaluation sweep claimed {Claimed} schedules and committed {Completed} evaluations.")]
    private static partial void LogSweepCompleted(ILogger logger, int claimed, int completed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Position evaluation sweep failed ({TechnicalReason}).")]
    private static partial void LogSweepFailed(ILogger logger, string technicalReason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scheduled evaluation outcome {Outcome}, input reason {NotEvaluableReason}, failure {Failure}.")]
    private static partial void LogAttemptResult(
        ILogger logger, ScheduledPositionEvaluationOutcome outcome,
        PositionEvaluationNotEvaluableReason? notEvaluableReason, ScheduledPositionEvaluationFailure? failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled evaluation failed ({TechnicalReason}).")]
    private static partial void LogAttemptFailed(ILogger logger, string technicalReason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Schedule completion skipped because the attempt no longer owns the lease.")]
    private static partial void LogCompletionSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule completion write failed ({TechnicalReason}).")]
    private static partial void LogCompletionFailed(ILogger logger, string technicalReason);
}
