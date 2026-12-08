using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Intelligence.TradeSystem.Infrastructure.ApplicationEvents;

public sealed class OutboxOperations(TradeSystemDbContext db, IServiceProvider services)
{
    public async Task<IReadOnlyList<OutboxDiagnostic>> ReadAsync(
        Guid? eventId, int offset, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        var rows = await db.Database.SqlQuery<OutboxDiagnostic>($"""
            SELECT message.event_id AS "EventId", message.event_type AS "EventType",
                   CASE
                       WHEN message.processed_at IS NOT NULL THEN 'processed'
                       WHEN message.terminal_failed_at IS NOT NULL THEN 'terminal_failure'
                       WHEN predecessor.event_id IS NOT NULL THEN 'held'
                       WHEN message.claim_expires_at > timestamp.now THEN 'leased'
                       WHEN message.claim_expires_at <= timestamp.now THEN 'lease_expired'
                       WHEN message.next_attempt_at > timestamp.now THEN 'retry_wait'
                       ELSE 'pending'
                   END AS "State",
                   message.attempt_count AS "AttemptCount", message.delivery_generation AS "DeliveryGeneration",
                   message.last_failure_at AS "LastFailureAt", message.last_failure_category AS "FailureCategory",
                   message.terminal_failed_at AS "TerminalFailedAt", message.next_attempt_at AS "NextAttemptAt",
                   message.lifecycle_user_id AS "LifecycleUserId",
                   message.lifecycle_position_id AS "LifecyclePositionId",
                   message.lifecycle_sequence AS "LifecycleSequence",
                   predecessor.event_id AS "HoldingEventId",
                   message.lifecycle_gap AS "LifecycleGap",
                   message.processed_at IS NULL AND EXISTS (
                       SELECT 1 FROM outbox_messages AS later
                       WHERE later.processed_at IS NOT NULL
                         AND later.lifecycle_user_id = message.lifecycle_user_id
                         AND later.lifecycle_position_id = message.lifecycle_position_id
                         AND (later.lifecycle_sequence, later.event_id)
                             > (message.lifecycle_sequence, message.event_id)
                   ) AS "HistoricalGap"
            FROM outbox_messages AS message
            CROSS JOIN (SELECT clock_timestamp() AS now) AS timestamp
            LEFT JOIN LATERAL (
                SELECT prior.event_id FROM outbox_messages AS prior
                WHERE message.processed_at IS NULL
                  AND prior.processed_at IS NULL
                  AND prior.terminal_failed_at IS NOT NULL
                  AND prior.lifecycle_user_id = message.lifecycle_user_id
                  AND prior.lifecycle_position_id = message.lifecycle_position_id
                  AND (prior.lifecycle_sequence, prior.event_id)
                      < (message.lifecycle_sequence, message.event_id)
                ORDER BY prior.lifecycle_sequence, prior.event_id
                LIMIT 1
            ) AS predecessor ON true
            WHERE (CAST({eventId} AS uuid) IS NOT NULL AND message.event_id = {eventId})
               OR (CAST({eventId} AS uuid) IS NULL AND message.processed_at IS NULL
                   AND (message.terminal_failed_at IS NOT NULL OR predecessor.event_id IS NOT NULL
                        OR message.lifecycle_gap OR message.claim_expires_at <= timestamp.now))
            ORDER BY message.created_at, message.event_id
            LIMIT 100 OFFSET {offset}
            """).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => row with
        {
            EventType = ApplicationEventHandlerDispatcher.SafeEventType(row.EventType),
            FailureCategory = Enum.TryParse<OutboxFailureCategory>(row.FailureCategory, out var category) &&
                Enum.IsDefined(category) ? category.ToString() : null,
        }).ToArray();
    }

    public async Task<OutboxRecoveryResult> RequeueAsync(
        Guid eventId, Guid expectedUserId, int expectedGeneration, Guid operationId,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedGeneration);
        if (eventId == Guid.Empty || expectedUserId == Guid.Empty || operationId == Guid.Empty)
            throw new ArgumentException("Требуются EventId, UserId и идентификатор операции.");

        try
        {
            return await RequeueCoreAsync(eventId, expectedUserId, expectedGeneration, operationId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Конкурент мог использовать этот UUID для другой строки. Незавершённая транзакция уже откатилась.
            db.ChangeTracker.Clear();
            var recorded = await FindRecoveryAsync(operationId, cancellationToken).ConfigureAwait(false);
            if (recorded is null)
                throw;

            return CompareRecovery(recorded, eventId, expectedUserId, expectedGeneration);
        }
    }

    private async Task<OutboxRecoveryResult> RequeueCoreAsync(
        Guid eventId, Guid expectedUserId, int expectedGeneration, Guid operationId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var message = await ApplicationEventOutbox.LockMessageAsync(db, eventId, cancellationToken).ConfigureAwait(false);
        var recorded = await FindRecoveryAsync(operationId, cancellationToken).ConfigureAwait(false);
        if (recorded is not null)
            return CompareRecovery(recorded, eventId, expectedUserId, expectedGeneration);
        if (message is null || message.DeliveryGeneration != expectedGeneration || message.TerminalFailedAt is null)
            return OutboxRecoveryResult.StateChanged;
        if (!await CanRecoverAsync(message, expectedUserId, cancellationToken).ConfigureAwait(false))
            return OutboxRecoveryResult.UnverifiedEvent;

        var principal = await db.Database.SqlQuery<string>($"SELECT current_user::text AS \"Value\"")
            .SingleAsync(cancellationToken).ConfigureAwait(false);
        var now = await ApplicationEventOutbox.ReadDatabaseNowAsync(db, cancellationToken).ConfigureAwait(false);
        db.OutboxRecoveries.Add(new()
        {
            OperationId = operationId,
            EventId = eventId,
            UserId = expectedUserId,
            PreviousGeneration = expectedGeneration,
            PreviousAttemptCount = message.AttemptCount,
            PreviousTerminalFailedAt = message.TerminalFailedAt.Value,
            PreviousLastFailureAt = message.LastFailureAt,
            PreviousFailureCategory = message.LastFailureCategory,
            DatabasePrincipal = principal,
            RecoveredAt = now,
        });
        message.DeliveryGeneration = checked(expectedGeneration + 1);
        message.AttemptCount = 0;
        message.TerminalFailedAt = null;
        message.LastFailureCategory = null;
        message.LastFailureAt = null;
        message.NextAttemptAt = now;
        ApplicationEventOutbox.ClearLease(message);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return OutboxRecoveryResult.Requeued;
    }

    private async Task<bool> CanRecoverAsync(
        OutboxMessageEntity message, Guid expectedUserId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(message.EventType) || string.IsNullOrWhiteSpace(message.Payload))
            return false;

        IApplicationEvent applicationEvent;
        try
        {
            applicationEvent = ApplicationEventSerializer.Deserialize(message.EventType, message.SchemaVersion, message.Payload);
        }
        catch (ApplicationEventSerializationException)
        {
            return false;
        }

        if (message.EventId != applicationEvent.EventId || message.LifecycleGap ||
            message.LifecycleKey != OutboxLifecycleKey.From(applicationEvent))
            return false;

        var scope = DeliveryScope.From(applicationEvent);
        if (scope.UserId != expectedUserId || !await ConfirmsOwnerAsync(scope, cancellationToken).ConfigureAwait(false))
            return false;

        if (message.LifecycleKey is { } key &&
            !await db.PositionChanges.AnyAsync(change => change.PositionId == key.PositionId &&
                change.Sequence == key.Sequence && change.Kind == scope.ChangeKind &&
                change.OccurredAt == message.OccurredAt, cancellationToken).ConfigureAwait(false))
            return false;

        return await ApplicationEventHandlerDispatcher.HasHandlersAsync(services, applicationEvent).ConfigureAwait(false);
    }

    private async Task<bool> ConfirmsOwnerAsync(DeliveryScope scope, CancellationToken cancellationToken)
    {
        var accounts = db.ExchangeAccounts.Where(account => account.UserId == scope.UserId);
        if (scope.AccountId is { } accountId)
            accounts = accounts.Where(account => account.Id == accountId);
        if (scope.PositionId is { } positionId)
        {
            return await db.Positions.AnyAsync(position => position.Id == positionId &&
                accounts.Any(account => account.Id == position.ExchangeAccountId), cancellationToken).ConfigureAwait(false);
        }

        return scope.AccountId is not null && await accounts.AnyAsync(cancellationToken).ConfigureAwait(false);
    }

    private Task<OutboxRecoveryEntity?> FindRecoveryAsync(Guid operationId, CancellationToken cancellationToken) =>
        db.OutboxRecoveries.AsNoTracking().SingleOrDefaultAsync(recovery =>
            recovery.OperationId == operationId, cancellationToken);

    private static OutboxRecoveryResult CompareRecovery(
        OutboxRecoveryEntity recorded, Guid eventId, Guid userId, int generation) =>
        recorded.EventId == eventId && recorded.UserId == userId && recorded.PreviousGeneration == generation
            ? OutboxRecoveryResult.AlreadyRequeued
            : OutboxRecoveryResult.OperationConflict;

    private readonly record struct DeliveryScope(
        Guid UserId, Guid? AccountId, Guid? PositionId, PositionChangeKind? ChangeKind = null)
    {
        public static DeliveryScope From(IApplicationEvent applicationEvent) => applicationEvent switch
        {
            PositionOpenedEventV1 value => new(value.UserId, value.ExchangeAccountId, value.PositionId, value.PositionChangeKind),
            PositionChangedEventV1 value => new(value.UserId, value.ExchangeAccountId, value.PositionId, value.PositionChangeKind),
            PositionClosedEventV1 value => new(value.UserId, value.ExchangeAccountId, value.PositionId, value.PositionChangeKind),
            ExchangeAccountUpdatedEventV1 value => new(value.UserId, value.ExchangeAccountId, null),
            ExchangeAccountSyncDegradedEventV1 value => new(value.UserId, value.ExchangeAccountId, null),
            PortfolioUpdatedEventV1 value => new(value.UserId, value.ExchangeAccountId, null),
            PositionEvaluationUpdatedEventV1 value => new(value.UserId, null, value.PositionId),
            PositionMonitoringRecordedEventV1 value => new(value.UserId, null, value.PositionId),
            _ => default,
        };
    }
}

public sealed record OutboxDiagnostic(
    Guid EventId, string EventType, string State, int AttemptCount, int DeliveryGeneration,
    DateTimeOffset? LastFailureAt, string? FailureCategory, DateTimeOffset? TerminalFailedAt,
    DateTimeOffset NextAttemptAt, Guid? LifecycleUserId, Guid? LifecyclePositionId,
    int? LifecycleSequence, Guid? HoldingEventId, bool LifecycleGap, bool HistoricalGap);

public enum OutboxRecoveryResult
{
    Requeued,
    AlreadyRequeued,
    OperationConflict,
    StateChanged,
    UnverifiedEvent,
}
