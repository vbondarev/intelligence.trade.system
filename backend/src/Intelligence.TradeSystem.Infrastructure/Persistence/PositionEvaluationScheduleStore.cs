using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal enum PositionEvaluationClaimKind
{
    Reserve,
    Early,
}

internal sealed record PositionEvaluationAttemptTiming(
    PositionEvaluationClaimKind Kind,
    DateTimeOffset EffectiveDueAt,
    DateTimeOffset StartedAtUtc,
    long StartTimestamp);

internal sealed record PositionEvaluationLease(UserId UserId, PositionId PositionId, Guid Token)
{
    internal PositionEvaluationClaimKind ClaimKind { get; init; }
    internal DateTimeOffset ClaimAt { get; init; }
    internal long ClaimTimestamp { get; init; }
    internal PositionEvaluationAttemptTiming? Timing { get; set; }
    internal bool Early { get; set; }
    internal bool Started { get; set; }
}

internal sealed class PositionEvaluationScheduleStore(
    TradeSystemDbContext dbContext,
    PositionEvaluationScheduleClock clock,
    TimeProvider? timeProvider = null)
{
    private readonly PositionEvaluationScheduleClock scheduleClock = clock;
    private readonly TimeProvider attemptClock = timeProvider ?? TimeProvider.System;

    internal const string Eligibility = """
        a.exchange_id = 'Bybit' AND a.connection_status <> 'Disabled'
        AND p.market_category IN ('Spot', 'Linear', 'Inverse')
        """;

    internal async Task<Guid?> DiscoverAsync(
        Guid? cursor, int batchSize, TimeSpan interval, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var databaseTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
        var now = await scheduleClock.GetUtcNowAsync(databaseTransaction, cancellationToken);
        await using var command = CreateCommand(databaseTransaction, $"""
            WITH page AS MATERIALIZED (
                SELECT position_id, exchange_account_id, market_category
                FROM positions
                WHERE tracking_state <> 'Closed' AND (@cursor IS NULL OR position_id > @cursor)
                ORDER BY position_id
                LIMIT @batch_size
            ), added AS (
                INSERT INTO position_evaluation_schedules (position_id, next_check_at)
                SELECT p.position_id, @first_check
                FROM page p JOIN exchange_accounts a USING (exchange_account_id)
                WHERE {Eligibility}
                ORDER BY p.position_id
                ON CONFLICT (position_id) DO NOTHING
            )
            SELECT position_id FROM page ORDER BY position_id DESC LIMIT 1
            """);
        command.Parameters.AddWithValue("cursor", NpgsqlDbType.Uuid, (object?)cursor ?? DBNull.Value);
        command.Parameters.AddWithValue("batch_size", batchSize);
        command.Parameters.AddWithValue("first_check", now + interval);
        var lastPositionId = (Guid?)await command.ExecuteScalarAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return lastPositionId;
    }

    internal async Task<PositionEvaluationLease?> ClaimAsync(
        TimeSpan leaseDuration, CancellationToken cancellationToken, bool early = false)
    {
        await using var transaction = new PositionEvaluationCommitScope(
            await dbContext.Database.BeginTransactionAsync(cancellationToken));
        var databaseTransaction = (NpgsqlTransaction)transaction.Transaction.GetDbTransaction();
        var now = await scheduleClock.GetUtcNowAsync(databaseTransaction, cancellationToken);
        var timestamp = attemptClock.GetTimestamp();
        var token = Guid.NewGuid();
        var candidate = early ? EarlyCandidates : ReserveCandidate;
        await using var command = CreateCommand(databaseTransaction, $"""
            WITH candidate AS ({candidate})
            UPDATE position_evaluation_schedules s
            SET lease_token = @token, lease_until = @lease_until
            FROM candidate c
            WHERE s.position_id = c.position_id
            RETURNING c.user_id, s.position_id, s.next_check_at
            """);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("token", token);
        command.Parameters.AddWithValue("lease_until", now + leaseDuration);
        PositionEvaluationLease? lease = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                var kind = early ? PositionEvaluationClaimKind.Early : PositionEvaluationClaimKind.Reserve;
                lease = new(UserId.FromGuid(reader.GetGuid(0)), PositionId.FromGuid(reader.GetGuid(1)), token)
                {
                    ClaimKind = kind,
                    ClaimAt = now,
                    ClaimTimestamp = timestamp,
                    Timing = early ? null : new(kind, reader.GetFieldValue<DateTimeOffset>(2), now, timestamp),
                    Early = early,
                };
            }
        }

        await transaction.CommitAsync(PositionEvaluationCommitPhase.Claim, cancellationToken);
        return lease;
    }

    private static readonly string ReserveCandidate = $"""
        SELECT s.position_id, a.user_id
        FROM position_evaluation_schedules s
        JOIN positions p USING (position_id)
        JOIN exchange_accounts a USING (exchange_account_id)
        WHERE s.next_check_at <= @now AND (s.lease_until IS NULL OR s.lease_until <= @now)
            AND p.tracking_state <> 'Closed' AND {Eligibility}
        ORDER BY s.next_check_at, s.position_id
        LIMIT 1 FOR UPDATE OF s SKIP LOCKED
        """;

    private static readonly string EarlyCandidates = $"""
        WITH signal_candidate AS MATERIALIZED (
            SELECT s.position_id, a.user_id, signal.requested_at
            FROM position_evaluation_signals signal
            JOIN position_evaluation_schedules s USING (position_id)
            JOIN positions p USING (position_id)
            JOIN exchange_accounts a USING (exchange_account_id)
            WHERE signal.requested_at <= @now AND s.next_check_at > @now
                AND (s.lease_until IS NULL OR s.lease_until <= @now)
                AND p.tracking_state = 'Active' AND {Eligibility}
            ORDER BY signal.requested_at, s.position_id
            LIMIT 1 FOR UPDATE OF s SKIP LOCKED
        ), recommendation_candidate AS MATERIALIZED (
            SELECT s.position_id, a.user_id, r.next_evaluation_at AS requested_at
            FROM recommendations r
            JOIN position_evaluation_schedules s USING (position_id)
            JOIN positions p USING (position_id)
            JOIN exchange_accounts a USING (exchange_account_id)
            LEFT JOIN position_evaluation_signals signal USING (position_id)
            WHERE r.status IN ('Active', 'Acknowledged')
                AND r.continuation_context_json IS NOT NULL
                AND r.next_evaluation_at <= @now AND r.valid_until > @now AND s.next_check_at > @now
                AND (s.lease_until IS NULL OR s.lease_until <= @now)
                AND p.tracking_state = 'Active' AND {Eligibility}
                AND (signal.recommendation_id, signal.recommendation_due_at)
                    IS DISTINCT FROM (r.recommendation_id, r.next_evaluation_at)
            ORDER BY r.next_evaluation_at, s.position_id
            LIMIT 1 FOR UPDATE OF s SKIP LOCKED
        )
        SELECT due.position_id, due.user_id
        FROM (
            SELECT * FROM signal_candidate
            UNION ALL
            SELECT * FROM recommendation_candidate
        ) AS due
        ORDER BY due.requested_at, due.position_id
        LIMIT 1
        """;

    internal IPositionEvaluationScheduleCommit Bind(PositionEvaluationLease lease, TimeSpan interval) =>
        new ScheduleCommit(this, lease, interval);

    internal async Task<bool> FinishAsync(
        PositionEvaluationLease lease, TimeSpan interval, bool excluded, CancellationToken cancellationToken)
    {
        await using var transaction = new PositionEvaluationCommitScope(
            await dbContext.Database.BeginTransactionAsync(cancellationToken));
        var databaseTransaction = (NpgsqlTransaction)transaction.Transaction.GetDbTransaction();
        var leaseUntil = await LockAsync(databaseTransaction, lease, cancellationToken);
        if (leaseUntil is null)
            return false;

        var now = await scheduleClock.GetUtcNowAsync(databaseTransaction, cancellationToken);
        if (leaseUntil <= now)
            return false;

        var assignment = excluded ? "" : "last_checked_at = @now,";
        if (!excluded && !lease.Early)
            assignment += " next_check_at = @next_check,";
        await using var command = CreateOwnedCommand(databaseTransaction, lease, $"""
            UPDATE position_evaluation_schedules s SET {assignment}
                lease_token = NULL, lease_until = NULL
            FROM positions p JOIN exchange_accounts a USING (exchange_account_id)
            WHERE s.position_id = p.position_id AND s.position_id = @position_id
                AND a.user_id = @user_id AND s.lease_token = @token AND s.lease_until > @now
            """);
        command.Parameters.AddWithValue("now", now);
        if (!excluded && !lease.Early)
            command.Parameters.AddWithValue("next_check", now + interval);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(PositionEvaluationCommitPhase.Finish, cancellationToken);
        return changed == 1;
    }

    private NpgsqlTransaction GetRequiredTransaction() =>
        (NpgsqlTransaction)(dbContext.Database.CurrentTransaction?.GetDbTransaction()
            ?? throw new InvalidOperationException("Schedule commit requires the evaluation transaction."));

    private static async Task<DateTimeOffset?> LockAsync(
        NpgsqlTransaction transaction, PositionEvaluationLease lease, CancellationToken cancellationToken)
    {
        await using var command = CreateOwnedCommand(transaction, lease, """
            SELECT s.lease_until FROM position_evaluation_schedules s
            JOIN positions p USING (position_id) JOIN exchange_accounts a USING (exchange_account_id)
            WHERE s.position_id = @position_id AND a.user_id = @user_id AND s.lease_token = @token
            FOR UPDATE OF s
            """);
        return await command.ExecuteScalarAsync(cancellationToken) is DateTime until ? new DateTimeOffset(until) : null;
    }

    private static NpgsqlCommand CreateCommand(NpgsqlTransaction transaction, string sql) =>
        new(sql, transaction.Connection, transaction);

    private static NpgsqlCommand CreateOwnedCommand(
        NpgsqlTransaction transaction, PositionEvaluationLease lease, string sql)
    {
        var command = CreateCommand(transaction, sql);
        command.Parameters.AddWithValue("position_id", lease.PositionId.Value);
        command.Parameters.AddWithValue("user_id", lease.UserId.Value);
        command.Parameters.AddWithValue("token", lease.Token);
        return command;
    }

    private sealed class ScheduleCommit(
        PositionEvaluationScheduleStore store, PositionEvaluationLease lease, TimeSpan interval)
        : IPositionEvaluationScheduleCommit
    {
        private NpgsqlTransaction? lockedTransaction;

        public async Task<bool> LockOwnedLeaseAsync(
            UserId userId, PositionId positionId, CancellationToken cancellationToken)
        {
            var transaction = store.GetRequiredTransaction();
            if (lease.UserId != userId || lease.PositionId != positionId)
                return false;

            var until = await LockAsync(transaction, lease, cancellationToken);
            if (until is null || until <= await store.scheduleClock.GetUtcNowAsync(transaction, cancellationToken))
                return false;

            lockedTransaction = transaction;
            return true;
        }

        public async Task CompleteSuccessAsync(CancellationToken cancellationToken)
        {
            var transaction = store.GetRequiredTransaction();
            if (transaction != lockedTransaction)
                throw new InvalidOperationException("The schedule lease was not locked in the evaluation transaction.");

            var now = await store.scheduleClock.GetUtcNowAsync(transaction, cancellationToken);
            await using var command = CreateOwnedCommand(transaction, lease, """
                UPDATE position_evaluation_schedules s
                SET last_checked_at = @now, last_succeeded_at = @now, next_check_at = @next_check,
                    lease_token = NULL, lease_until = NULL
                FROM positions p JOIN exchange_accounts a USING (exchange_account_id)
                WHERE s.position_id = p.position_id AND s.position_id = @position_id
                    AND a.user_id = @user_id AND s.lease_token = @token
                """);
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("next_check", now + interval);
            if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
                throw new InvalidOperationException("The locked evaluation schedule could not be completed.");
        }
    }
}
