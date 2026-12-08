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
    private const string Succeeded = "succeeded";
    private const string Excluded = "excluded";
    private const string LeaseLost = "lease_lost";
    private const string Cancelled = "cancelled";
    private const string TechnicalError = "technical_error";
    private const string CommitUnconfirmed = "commit_unconfirmed";
    private const string Claim = "claim";
    private const string Evaluation = "evaluation";
    private const string Finish = "finish";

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
                    RecordSweepFailure("sweep", TechnicalError, exception.GetType().Name);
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
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                await DiscoverAsync(scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>(), stoppingToken);
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                RecordSweepFailure("prepare", TechnicalError, exception.GetType().Name);
                return;
            }
        }

        var completed = 0;
        var claimed = 0;
        var preferEarly = settings.MaxChecksPerSweep == 1 && preferSingleEarly;
        preferSingleEarly = !preferSingleEarly;
        for (; claimed < settings.MaxChecksPerSweep; claimed++)
        {
            stoppingToken.ThrowIfCancellationRequested();
            var early = settings.EarlyTriggersEnabled && preferEarly;
            var lease = await TryClaimAsync(early, stoppingToken);
            if (lease is null)
                break;

            preferEarly = !lease.Early;
            if (await ExecuteAttemptAsync(lease, stoppingToken))
                completed++;
        }

        LogSweepCompleted(logger, claimed, completed);
    }

    private async Task<PositionEvaluationLease?> TryClaimAsync(bool early, CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>();
            var lease = await store.ClaimAsync(settings.LeaseDuration, stoppingToken, early);
            return lease is null && settings.EarlyTriggersEnabled
                ? await store.ClaimAsync(settings.LeaseDuration, stoppingToken, !early)
                : lease;
        }
        catch (PositionEvaluationCommitException exception)
        {
            var failure = GetCommitOutcome(exception);
            RecordSweepFailure(Claim, failure.Outcome, exception.InnerException!.GetType().Name);
            return null;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            RecordSweepFailure(Claim, TechnicalError, exception.GetType().Name);
            return null;
        }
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
            RecordSweepFailure("prepare", TechnicalError, exception.GetType().Name);
        }
    }

    private async Task<bool> ExecuteAttemptAsync(PositionEvaluationLease lease, CancellationToken stoppingToken)
    {
        var evaluation = new AttemptOutcome(Cancelled, Evaluation);
        AttemptOutcome? finish = null;
        try
        {
            evaluation = await EvaluateAttemptAsync(lease, stoppingToken);
            if (evaluation.Outcome == Succeeded)
                return true;

            finish = new(Cancelled, Finish);
            stoppingToken.ThrowIfCancellationRequested();
            finish = await FinishAttemptAsync(lease, evaluation.Outcome == Excluded, stoppingToken);
            return false;
        }
        finally
        {
            RecordAttempt(lease, evaluation, finish);
        }
    }

    private async Task<AttemptOutcome> EvaluateAttemptAsync(PositionEvaluationLease lease, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(settings.AttemptTimeout, timeProvider);
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, stoppingToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleExecutor>()
                .EvaluateAsync(lease, settings.Interval, attempt.Token);
            if (result.Outcome == ScheduledPositionEvaluationOutcome.Succeeded)
                return new(Succeeded);

            LogAttemptResult(logger, result.Outcome, result.NotEvaluableReason, result.Failure);
            var outcome = result switch
            {
                { Outcome: ScheduledPositionEvaluationOutcome.Excluded } => Excluded,
                { Outcome: ScheduledPositionEvaluationOutcome.Deferred } => "deferred",
                { Failure: ScheduledPositionEvaluationFailure.MarketUnavailable } => "market_unavailable",
                { Failure: ScheduledPositionEvaluationFailure.ConcurrencyConflict } => "concurrency_conflict",
                { Failure: ScheduledPositionEvaluationFailure.LeaseLost } => LeaseLost,
                { NotEvaluableReason: not null } => "not_evaluable",
                _ => TechnicalError,
            };
            return new(outcome, Evaluation, result.NotEvaluableReason);
        }
        catch (PositionEvaluationCommitException exception)
        {
            var failure = GetCommitOutcome(exception);
            RecordEvaluationFailure(failure, exception.InnerException!.GetType().Name);
            return failure;
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !stoppingToken.IsCancellationRequested)
        {
            var failure = new AttemptOutcome("timeout", Evaluation);
            RecordEvaluationFailure(failure, "AttemptTimeout");
            return failure;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            var failure = new AttemptOutcome(TechnicalError, Evaluation);
            RecordEvaluationFailure(failure, exception.GetType().Name);
            return failure;
        }
    }

    private async Task<AttemptOutcome> FinishAttemptAsync(
        PositionEvaluationLease lease, bool excluded, CancellationToken stoppingToken)
    {
        using var writeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5), timeProvider);
        using var write = CancellationTokenSource.CreateLinkedTokenSource(writeTimeout.Token, stoppingToken);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var recorded = await scope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>()
                .FinishAsync(lease, settings.Interval, excluded || (lease.Early && !lease.Started), write.Token);

            if (recorded)
                return new("recorded");

            LogCompletionSkipped(logger);
            PositionEvaluationScheduleTelemetry.RecordFailure(Finish, LeaseLost);
            return new(LeaseLost, Finish);
        }
        catch (PositionEvaluationCommitException exception)
        {
            var failure = GetCommitOutcome(exception);
            RecordFinishFailure(failure, exception.InnerException!.GetType().Name);
            return failure;
        }
        catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
        {
            var failure = new AttemptOutcome(TechnicalError, Finish);
            RecordFinishFailure(failure, exception.GetType().Name);
            return failure;
        }
    }

    private void RecordAttempt(PositionEvaluationLease lease, AttemptOutcome evaluation, AttemptOutcome? finish)
    {
        var outcome = evaluation.Outcome != CommitUnconfirmed && finish is { Phase: not null } failure
            ? failure
            : evaluation;
        var endTimestamp = timeProvider.GetTimestamp();
        var claimKind = FormatKind(lease.ClaimKind);
        var timing = lease.Timing;
        var kind = timing is null ? null : FormatKind(timing.Kind);
        var processingMs = timeProvider.GetElapsedTime(lease.ClaimTimestamp, endTimestamp).TotalMilliseconds;
        var waitMs = timing is null ? (double?)null : (timing.StartedAtUtc - timing.EffectiveDueAt).TotalMilliseconds;
        var durationMs = timing is null
            ? (double?)null
            : timeProvider.GetElapsedTime(timing.StartTimestamp, endTimestamp).TotalMilliseconds;
        PositionEvaluationScheduleTelemetry.RecordAttempt(claimKind, outcome.Outcome, processingMs, kind, waitMs, durationMs);
        LogAttemptCompleted(logger, claimKind, timing is null ? "not_confirmed" : "confirmed", kind,
            processingMs, waitMs, durationMs, outcome.Outcome, evaluation.Outcome, outcome.Phase,
            finish?.Outcome, evaluation.NotEvaluableReason);
    }

    private void RecordSweepFailure(string phase, string outcome, string technicalReason)
    {
        PositionEvaluationScheduleTelemetry.RecordFailure(phase, outcome);
        LogSweepFailed(logger, technicalReason, phase, outcome);
    }

    private void RecordEvaluationFailure(AttemptOutcome failure, string technicalReason)
    {
        PositionEvaluationScheduleTelemetry.RecordFailure(failure.Phase!, failure.Outcome);
        LogAttemptFailed(logger, technicalReason, failure.Phase!, failure.Outcome);
    }

    private void RecordFinishFailure(AttemptOutcome failure, string technicalReason)
    {
        PositionEvaluationScheduleTelemetry.RecordFailure(Finish, failure.Outcome);
        LogCompletionFailed(logger, technicalReason, failure.Outcome);
    }

    private static AttemptOutcome GetCommitOutcome(PositionEvaluationCommitException exception) =>
        new(exception.Failure == PositionEvaluationCommitFailure.Rejected ? TechnicalError : CommitUnconfirmed,
            exception.Phase switch
            {
                PositionEvaluationCommitPhase.Claim => Claim,
                PositionEvaluationCommitPhase.Preflight => "preflight",
                PositionEvaluationCommitPhase.Finish => Finish,
                _ => Evaluation,
            });

    private static string FormatKind(PositionEvaluationClaimKind kind) =>
        kind == PositionEvaluationClaimKind.Early ? "early" : "reserve";

    private readonly record struct AttemptOutcome(
        string Outcome,
        string? Phase = null,
        PositionEvaluationNotEvaluableReason? NotEvaluableReason = null);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Scheduled evaluation attempt completed. ClaimKind={ClaimKind} Timing={Timing} Kind={Kind} ProcessingMs={ProcessingMs} WaitMs={WaitMs} DurationMs={DurationMs} Outcome={Outcome} EvaluationOutcome={EvaluationOutcome} Phase={Phase} FinishOutcome={FinishOutcome} NotEvaluableReason={NotEvaluableReason}.")]
    private static partial void LogAttemptCompleted(
        ILogger logger, string claimKind, string timing, string? kind, double processingMs, double? waitMs,
        double? durationMs, string outcome, string evaluationOutcome, string? phase, string? finishOutcome,
        PositionEvaluationNotEvaluableReason? notEvaluableReason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Position evaluation sweep claimed {Claimed} schedules and committed {Completed} evaluations.")]
    private static partial void LogSweepCompleted(ILogger logger, int claimed, int completed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Position evaluation sweep failed ({TechnicalReason}). Phase={Phase} Outcome={Outcome}.")]
    private static partial void LogSweepFailed(ILogger logger, string technicalReason, string phase, string outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scheduled evaluation outcome {Outcome}, input reason {NotEvaluableReason}, failure {Failure}.")]
    private static partial void LogAttemptResult(
        ILogger logger, ScheduledPositionEvaluationOutcome outcome,
        PositionEvaluationNotEvaluableReason? notEvaluableReason, ScheduledPositionEvaluationFailure? failure);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Scheduled evaluation failed ({TechnicalReason}). Phase={Phase} Outcome={Outcome}.")]
    private static partial void LogAttemptFailed(ILogger logger, string technicalReason, string phase, string outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Schedule completion skipped because the attempt no longer owns the lease.")]
    private static partial void LogCompletionSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule completion write failed ({TechnicalReason}). Phase=finish Outcome={Outcome}.")]
    private static partial void LogCompletionFailed(ILogger logger, string technicalReason, string outcome);
}
