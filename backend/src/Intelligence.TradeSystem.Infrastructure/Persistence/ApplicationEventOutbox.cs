using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

public sealed class ApplicationEventOutbox(
    TradeSystemDbContext dbContext,
    TimeProvider? timeProvider = null)
    : IApplicationEventOutbox, IOutboxMessageStore
{
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public Task AddAsync(IApplicationEvent applicationEvent, CancellationToken cancellationToken = default) =>
        AddRangeAsync([applicationEvent], cancellationToken);

    public async Task AddRangeAsync(
        IReadOnlyCollection<IApplicationEvent> applicationEvents,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(applicationEvents);
        if (applicationEvents.Count == 0)
            return;

        var duplicateEventId = applicationEvents.GroupBy(value => value.EventId)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateEventId is not null)
            throw new ArgumentException($"Application event batch contains duplicate EventId {duplicateEventId.Key}.",
                nameof(applicationEvents));

        var createdAt = clock.GetUtcNow();
        var messages = applicationEvents.Select(applicationEvent =>
        {
            var serialized = ApplicationEventSerializer.Serialize(applicationEvent);
            var lifecycle = OutboxLifecycleKey.From(applicationEvent);
            return new OutboxMessageEntity
            {
                EventId = applicationEvent.EventId,
                EventType = serialized.EventType,
                SchemaVersion = serialized.SchemaVersion,
                OccurredAt = serialized.OccurredAt.ToUniversalTime(),
                Payload = serialized.Payload,
                CreatedAt = createdAt,
                NextAttemptAt = createdAt,
                LifecycleUserId = lifecycle?.UserId,
                LifecyclePositionId = lifecycle?.PositionId,
                LifecycleSequence = lifecycle?.Sequence,
            };
        });
        dbContext.OutboxMessages.AddRange(messages);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<OutboxMessageClaim>> ClaimAsync(
        int batchSize, string claimedBy, TimeSpan claimDuration, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(batchSize);
        ArgumentException.ThrowIfNullOrWhiteSpace(claimedBy);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(claimDuration, TimeSpan.Zero);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var now = await ReadDatabaseNowAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var messages = await dbContext.OutboxMessages.FromSqlInterpolated($"""
            SELECT candidate.*
            FROM outbox_messages AS candidate
            WHERE candidate.processed_at IS NULL
              AND candidate.terminal_failed_at IS NULL
              AND candidate.next_attempt_at <= {now}
              AND (candidate.claim_expires_at IS NULL OR candidate.claim_expires_at <= {now})
              AND (candidate.lifecycle_position_id IS NULL OR NOT EXISTS (
                  SELECT 1 FROM outbox_messages AS previous
                  WHERE previous.processed_at IS NULL
                    AND previous.lifecycle_user_id = candidate.lifecycle_user_id
                    AND previous.lifecycle_position_id = candidate.lifecycle_position_id
                    AND (previous.lifecycle_sequence, previous.event_id)
                        < (candidate.lifecycle_sequence, candidate.event_id)
              ))
            ORDER BY candidate.created_at, candidate.event_id
            LIMIT {batchSize}
            FOR UPDATE OF candidate SKIP LOCKED
            """).AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var claimedAt = messages.Count == 0 ? now :
            await ReadDatabaseNowAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var claimToken = Guid.NewGuid();
        foreach (var message in messages)
        {
            AttachFresh(dbContext, message);
            message.ClaimedAt = claimedAt;
            message.ClaimedBy = claimedBy;
            message.ClaimToken = claimToken;
            message.ClaimExpiresAt = claimedAt + claimDuration;
        }

        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return messages.Select(message => new OutboxMessageClaim(
            message.EventId, message.EventType, message.SchemaVersion, message.OccurredAt, message.Payload,
            message.CreatedAt, message.AttemptCount, claimedBy, claimToken, claimedAt,
            claimedAt + claimDuration, message.DeliveryGeneration, message.LifecycleKey)).ToArray();
    }

    public async Task<TimeSpan> GetRemainingLeaseAsync(
        OutboxMessageClaim claim, CancellationToken cancellationToken = default)
    {
        var message = await dbContext.OutboxMessages.AsNoTracking()
            .SingleOrDefaultAsync(row => row.EventId == claim.EventId, cancellationToken).ConfigureAwait(false);
        var now = await ReadDatabaseNowAsync(dbContext, cancellationToken).ConfigureAwait(false);
        return OwnsLease(message, claim, now) ? message!.ClaimExpiresAt!.Value - now : TimeSpan.Zero;
    }

    public async Task<OutboxDeliveryOutcome> FinishAsync(
        OutboxMessageClaim claim, OutboxFailureCategory? failureCategory, int maxAttempts,
        TimeSpan retryDelay, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxAttempts);
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var message = await LockMessageAsync(dbContext, claim.EventId, cancellationToken).ConfigureAwait(false);
        var now = await ReadDatabaseNowAsync(dbContext, cancellationToken).ConfigureAwait(false);
        if (!OwnsLease(message, claim, now))
            return OutboxDeliveryOutcome.ClaimLost;

        var outcome = ApplyOutcome(message!, failureCategory, now, maxAttempts, retryDelay);
        ClearLease(message!);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    public async Task<string> ReadOutcomeAsync(
        OutboxMessageClaim claim, CancellationToken cancellationToken = default)
    {
        var row = await dbContext.OutboxMessages.AsNoTracking()
            .SingleOrDefaultAsync(value => value.EventId == claim.EventId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.DeliveryGeneration != claim.DeliveryGeneration)
            return "state_changed";
        if (row.ProcessedAt.HasValue)
            return "processed";
        if (row.TerminalFailedAt.HasValue)
            return "terminal_failure";
        return row.AttemptCount > claim.AttemptCount ? "retry" : "pending";
    }

    public async Task<OutboxStateCounts> ReadStateCountsAsync(CancellationToken cancellationToken = default)
    {
        var now = await ReadDatabaseNowAsync(dbContext, cancellationToken).ConfigureAwait(false);
        var pending = dbContext.OutboxMessages.Where(row => row.ProcessedAt == null);
        var terminal = await pending.CountAsync(row => row.TerminalFailedAt != null, cancellationToken)
            .ConfigureAwait(false);
        var held = await pending.CountAsync(row => row.LifecyclePositionId != null &&
            pending.Any(previous => previous.TerminalFailedAt != null &&
                previous.LifecycleUserId == row.LifecycleUserId &&
                previous.LifecyclePositionId == row.LifecyclePositionId &&
                (previous.LifecycleSequence < row.LifecycleSequence ||
                    (previous.LifecycleSequence == row.LifecycleSequence &&
                        previous.EventId.CompareTo(row.EventId) < 0))), cancellationToken).ConfigureAwait(false);
        var expired = await pending.CountAsync(row => row.ClaimExpiresAt <= now, cancellationToken)
            .ConfigureAwait(false);
        return new(terminal, held, expired);
    }

    internal static async Task<OutboxMessageEntity?> LockMessageAsync(
        TradeSystemDbContext db, Guid eventId, CancellationToken cancellationToken)
    {
        var rows = await db.OutboxMessages.FromSqlInterpolated(
            $"SELECT * FROM outbox_messages WHERE event_id = {eventId} FOR UPDATE")
            .AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        var message = rows.SingleOrDefault();
        if (message is not null)
            AttachFresh(db, message);
        return message;
    }

    private static void AttachFresh(TradeSystemDbContext db, OutboxMessageEntity message)
    {
        var prior = db.OutboxMessages.Local.FindEntry(message.EventId);
        if (prior is not null)
            prior.State = EntityState.Detached;
        db.OutboxMessages.Attach(message);
    }

    internal static Task<DateTimeOffset> ReadDatabaseNowAsync(TradeSystemDbContext db, CancellationToken cancellationToken) =>
        db.Database.SqlQuery<DateTimeOffset>($"SELECT clock_timestamp() AS \"Value\"")
            .SingleAsync(cancellationToken);

    internal static void ClearLease(OutboxMessageEntity message)
    {
        message.ClaimedAt = null;
        message.ClaimedBy = null;
        message.ClaimToken = null;
        message.ClaimExpiresAt = null;
    }

    private static bool OwnsLease(OutboxMessageEntity? message, OutboxMessageClaim claim, DateTimeOffset now) =>
        message is { ProcessedAt: null, TerminalFailedAt: null } &&
        message.DeliveryGeneration == claim.DeliveryGeneration && message.ClaimedBy == claim.ClaimedBy &&
        message.ClaimToken == claim.ClaimToken && message.ClaimExpiresAt > now;

    private static OutboxDeliveryOutcome ApplyOutcome(OutboxMessageEntity message,
        OutboxFailureCategory? failureCategory, DateTimeOffset now, int maxAttempts, TimeSpan retryDelay)
    {
        if (failureCategory is null)
        {
            message.ProcessedAt = now;
            return OutboxDeliveryOutcome.Processed;
        }

        if (failureCategory != OutboxFailureCategory.BudgetExhausted)
        {
            message.AttemptCount++;
            message.LastFailureAt = now;
            message.LastFailureCategory = failureCategory;
        }

        if (message.AttemptCount >= maxAttempts)
        {
            message.LastFailureCategory ??= OutboxFailureCategory.BudgetExhausted;
            message.TerminalFailedAt = now;
            return OutboxDeliveryOutcome.TerminalFailure;
        }

        message.NextAttemptAt = now + retryDelay;
        return OutboxDeliveryOutcome.RetryScheduled;
    }
}
