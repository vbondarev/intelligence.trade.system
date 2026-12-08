using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Intelligence.TradeSystem.Infrastructure.ApplicationEvents;

public sealed class ApplicationEventOutboxDispatcherWorker(
    IServiceScopeFactory scopeFactory,
    IOptions<ApplicationEventOutboxDispatcherOptions> options,
    TimeProvider timeProvider,
    ILogger<ApplicationEventOutboxDispatcherWorker> logger)
    : BackgroundService
{
    private static readonly TimeSpan StateSampleInterval = TimeSpan.FromMinutes(1);
    private readonly ApplicationEventOutboxDispatcherOptions settings = options.Value;
    private readonly string instanceId = CreateInstanceId();

    internal static string CreateInstanceId() => Guid.NewGuid().ToString("N");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Enabled)
        {
            ApplicationEventOutboxLogMessages.LogDisabled(logger);
            return;
        }

        var active = new List<Task>(settings.MaxConcurrency);
        var nextStateSampleAt = DateTimeOffset.MinValue;
        try
        {
            while (true)
            {
                stoppingToken.ThrowIfCancellationRequested();
                for (var index = active.Count - 1; index >= 0; index--)
                {
                    if (!active[index].IsCompleted)
                        continue;
                    await active[index].ConfigureAwait(false);
                    active.RemoveAt(index);
                }

                var now = timeProvider.GetUtcNow();
                if (now >= nextStateSampleAt)
                {
                    nextStateSampleAt = now + StateSampleInterval;
                    await SampleStateAsync(stoppingToken).ConfigureAwait(false);
                }

                var slots = settings.MaxConcurrency - active.Count;
                if (slots == 0)
                {
                    try
                    {
                        await Task.WhenAny(active).WaitAsync(StateSampleInterval, timeProvider, stoppingToken)
                            .ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                        // При занятой очереди продолжаем наблюдать истёкшие аренды.
                    }
                    continue;
                }

                IReadOnlyList<OutboxMessageClaim> claims;
                try
                {
                    await using var scope = scopeFactory.CreateAsyncScope();
                    claims = await scope.ServiceProvider.GetRequiredService<IOutboxMessageStore>()
                        .ClaimAsync(Math.Min(slots, settings.BatchSize), instanceId, settings.ClaimDuration, stoppingToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
                {
                    ApplicationEventOutboxLogMessages.LogClaimFailed(logger, exception.GetType().FullName);
                    await DelayAsync(stoppingToken).ConfigureAwait(false);
                    continue;
                }

                if (claims.Count == 0)
                {
                    await DelayAsync(stoppingToken).ConfigureAwait(false);
                    continue;
                }

                ApplicationEventOutboxTelemetry.RecordClaimed(
                    claims.Count, now, claims.Min(claim => claim.CreatedAt));
                foreach (var claim in claims)
                    active.Add(DispatchOneAsync(claim, stoppingToken));
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            ApplicationEventOutboxLogMessages.LogStopping(logger);
        }
        finally
        {
            await Task.WhenAll(active).ConfigureAwait(false);
        }
    }

    private async Task SampleStateAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var counts = await scope.ServiceProvider.GetRequiredService<IOutboxMessageStore>()
                .ReadStateCountsAsync(cancellationToken).ConfigureAwait(false);
            ApplicationEventOutboxTelemetry.RecordState(counts);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            ApplicationEventOutboxLogMessages.LogStateSampleFailed(logger, exception.GetType().FullName);
        }
    }

    internal async Task DispatchOneAsync(OutboxMessageClaim claim, CancellationToken cancellationToken)
    {
        var eventType = ApplicationEventHandlerDispatcher.SafeEventType(claim.EventType);
        var startedAt = timeProvider.GetTimestamp();
        var outcome = "pending";
        using var activity = ApplicationEventOutboxTelemetry.StartDispatchActivity(eventType);
        try
        {
            await using var storeScope = scopeFactory.CreateAsyncScope();
            var store = storeScope.ServiceProvider.GetRequiredService<IOutboxMessageStore>();
            var remainingLease = await store.GetRemainingLeaseAsync(claim, cancellationToken).ConfigureAwait(false);
            if (remainingLease <= TimeSpan.Zero)
            {
                outcome = "claim_lost";
                return;
            }

            var failure = claim.AttemptCount >= settings.MaxDeliveryAttempts
                ? OutboxFailureCategory.BudgetExhausted
                : await InvokeHandlersAsync(claim, remainingLease, cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            using var persistTimeout = new CancellationTokenSource(TimeSpan.FromMinutes(1), timeProvider);
            using var persistToken = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, persistTimeout.Token);
            try
            {
                var result = await store.FinishAsync(claim, failure, settings.MaxDeliveryAttempts,
                    CalculateRetryDelay(settings.RetryBaseDelay, claim.AttemptCount), persistToken.Token)
                    .ConfigureAwait(false);
                outcome = RecordDelivery(result, claim.EventId, eventType, failure);
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                outcome = "commit_unknown";
                ApplicationEventOutboxLogMessages.LogCommitUnknown(
                    logger, claim.EventId, eventType, exception.GetType().FullName);
                await ReadPersistedOutcomeAsync(claim, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            outcome = "cancelled";
        }
        catch (Exception exception)
        {
            outcome = "lease_unverified";
            ApplicationEventOutboxLogMessages.LogLeaseUnverified(
                logger, claim.EventId, eventType, exception.GetType().FullName);
        }
        finally
        {
            activity?.SetTag("outcome", outcome);
            ApplicationEventOutboxTelemetry.RecordDispatchDuration(
                eventType, timeProvider.GetElapsedTime(startedAt), outcome);
        }
    }

    private async Task<OutboxFailureCategory?> InvokeHandlersAsync(
        OutboxMessageClaim claim, TimeSpan remainingLease, CancellationToken cancellationToken)
    {
        var deadline = TimeSpan.FromTicks(Math.Min(TimeSpan.FromMinutes(1).Ticks, remainingLease.Ticks / 2));
        using var timeout = new CancellationTokenSource(deadline, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        var startedAt = timeProvider.GetTimestamp();
        if (string.IsNullOrWhiteSpace(claim.EventType) || string.IsNullOrWhiteSpace(claim.Payload))
            return OutboxFailureCategory.ContractInvalid;

        IApplicationEvent applicationEvent;
        try
        {
            applicationEvent = ApplicationEventSerializer.Deserialize(claim.EventType, claim.SchemaVersion, claim.Payload);
            if (applicationEvent.EventId != claim.EventId || OutboxLifecycleKey.From(applicationEvent) != claim.LifecycleKey)
                return OutboxFailureCategory.ContractInvalid;
        }
        catch (ApplicationEventSerializationException)
        {
            return OutboxFailureCategory.ContractInvalid;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var handled = await ApplicationEventHandlerDispatcher
                .DispatchAsync(scope.ServiceProvider, applicationEvent, linked.Token).ConfigureAwait(false);
            if (timeout.IsCancellationRequested || timeProvider.GetElapsedTime(startedAt) >= deadline)
                return OutboxFailureCategory.HandlerTimeout;
            return handled ? null : OutboxFailureCategory.NoHandlers;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return timeout.IsCancellationRequested || timeProvider.GetElapsedTime(startedAt) >= deadline
                ? OutboxFailureCategory.HandlerTimeout
                : OutboxFailureCategory.HandlerFailed;
        }
    }

    private async Task ReadPersistedOutcomeAsync(OutboxMessageClaim claim, CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10), timeProvider);
        using var token = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, timeout.Token);
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var persisted = await scope.ServiceProvider.GetRequiredService<IOutboxMessageStore>()
                .ReadOutcomeAsync(claim, token.Token).ConfigureAwait(false);
            ApplicationEventOutboxLogMessages.LogPersistedOutcome(logger, claim.EventId, persisted);
        }
        catch (Exception) when (!stoppingToken.IsCancellationRequested)
        {
            // Следующий worker увидит сохранённые данные после восстановления БД.
        }
    }

    private string RecordDelivery(
        OutboxDeliveryOutcome outcome, Guid eventId, string eventType, OutboxFailureCategory? failure)
    {
        switch (outcome)
        {
            case OutboxDeliveryOutcome.Processed:
                ApplicationEventOutboxLogMessages.LogDelivered(logger, eventId, eventType);
                ApplicationEventOutboxTelemetry.RecordProcessed(eventType);
                return "processed";
            case OutboxDeliveryOutcome.RetryScheduled:
                ApplicationEventOutboxLogMessages.LogDeliveryFailed(logger, eventId, eventType, failure.ToString(), "retry");
                ApplicationEventOutboxTelemetry.RecordFailed(eventType);
                ApplicationEventOutboxTelemetry.RecordRetry(eventType);
                return "retry";
            case OutboxDeliveryOutcome.TerminalFailure:
                ApplicationEventOutboxLogMessages.LogDeliveryFailed(logger, eventId, eventType, failure.ToString(), "terminal_failure");
                ApplicationEventOutboxTelemetry.RecordFailed(eventType);
                return "terminal_failure";
            default:
                return "claim_lost";
        }
    }

    private Task DelayAsync(CancellationToken cancellationToken) =>
        Task.Delay(settings.PollingInterval, timeProvider, cancellationToken);

    internal static TimeSpan CalculateRetryDelay(TimeSpan baseDelay, int attemptCount)
    {
        var multiplier = 1L << Math.Min(attemptCount, 10);
        var maximum = TimeSpan.FromHours(1).Ticks;
        return TimeSpan.FromTicks(baseDelay.Ticks > maximum / multiplier ? maximum : baseDelay.Ticks * multiplier);
    }
}
