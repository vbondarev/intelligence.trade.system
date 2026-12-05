using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal sealed record PositionEvaluationLease(UserId UserId, PositionId PositionId, Guid Token);

internal sealed class PositionEvaluationScheduleStore(
    TradeSystemDbContext dbContext,
    PositionEvaluationScheduleClock clock)
{
    private readonly PositionEvaluationScheduleClock scheduleClock = clock;

    private const string Eligibility = """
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
        TimeSpan leaseDuration, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var databaseTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
        var now = await scheduleClock.GetUtcNowAsync(databaseTransaction, cancellationToken);
        var token = Guid.NewGuid();
        await using var command = CreateCommand(databaseTransaction, $"""
            WITH candidate AS (
                SELECT s.position_id, a.user_id
                FROM position_evaluation_schedules s
                JOIN positions p USING (position_id)
                JOIN exchange_accounts a USING (exchange_account_id)
                WHERE s.next_check_at <= @now AND (s.lease_until IS NULL OR s.lease_until <= @now)
                    AND p.tracking_state <> 'Closed' AND {Eligibility}
                ORDER BY s.next_check_at, s.position_id
                LIMIT 1 FOR UPDATE OF s SKIP LOCKED
            )
            UPDATE position_evaluation_schedules s
            SET lease_token = @token, lease_until = @lease_until
            FROM candidate c
            WHERE s.position_id = c.position_id
            RETURNING c.user_id, s.position_id
            """);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("token", token);
        command.Parameters.AddWithValue("lease_until", now + leaseDuration);
        PositionEvaluationLease? lease = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
                lease = new(UserId.FromGuid(reader.GetGuid(0)), PositionId.FromGuid(reader.GetGuid(1)), token);
        }

        await transaction.CommitAsync(cancellationToken);
        return lease;
    }

    internal IPositionEvaluationScheduleCommit Bind(PositionEvaluationLease lease, TimeSpan interval) =>
        new ScheduleCommit(this, lease, interval);

    internal async Task<bool> FinishAsync(
        PositionEvaluationLease lease, TimeSpan interval, bool excluded, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        var databaseTransaction = (NpgsqlTransaction)transaction.GetDbTransaction();
        var leaseUntil = await LockAsync(databaseTransaction, lease, cancellationToken);
        if (leaseUntil is null)
            return false;

        var now = await scheduleClock.GetUtcNowAsync(databaseTransaction, cancellationToken);
        if (leaseUntil <= now)
            return false;

        var assignment = excluded ? "" : "last_checked_at = @now, next_check_at = @next_check,";
        await using var command = CreateOwnedCommand(databaseTransaction, lease, $"""
            UPDATE position_evaluation_schedules s SET {assignment}
                lease_token = NULL, lease_until = NULL
            FROM positions p JOIN exchange_accounts a USING (exchange_account_id)
            WHERE s.position_id = p.position_id AND s.position_id = @position_id
                AND a.user_id = @user_id AND s.lease_token = @token AND s.lease_until > @now
            """);
        command.Parameters.AddWithValue("now", now);
        if (!excluded)
            command.Parameters.AddWithValue("next_check", now + interval);
        var changed = await command.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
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
