using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Recommendations;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Recommendations;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using NpgsqlTypes;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal sealed partial class PositionEvaluationSignalStore(
    TradeSystemDbContext db,
    PositionEvaluationScheduleClock clock,
    IMarketMarkPriceStore marketPrices,
    IRecommendationRepository recommendations,
    IPositionAssessmentRepository assessments,
    PositionEvaluationPolicySettings policies,
    IOptions<PositionEvaluationScheduleOptions> options,
    TimeProvider? timeProvider = null)
{
    private readonly PositionEvaluationScheduleOptions settings = options.Value;
    private readonly TimeProvider attemptClock = timeProvider ?? TimeProvider.System;

    private readonly record struct PositionKey(Guid UserId, Guid PositionId);

    private readonly record struct PortfolioKey(DateTimeOffset At, long Id)
    {
        internal bool IsAfter(DateTimeOffset? at, long? id) =>
            at is null || At > at || (At == at && Id > id);
    }

    internal Task RecordLifecycleAsync(Guid userId, Guid accountId, Guid positionId, int sequence, CancellationToken ct) =>
        InTransactionAsync(async (tx, now) =>
        {
            var exists = await db.Positions.AnyAsync(p => p.Id == positionId && p.ExchangeAccountId == accountId &&
                db.PositionChanges.Any(change => change.PositionId == p.Id && change.Sequence == sequence), ct);
            if (!exists)
                return false;

            await EnsureSchedulesAsync(tx, [new(userId, positionId)], now, ct);
            if (await LockScheduleAsync(tx, userId, positionId, ct) is null)
                return false;

            var signal = await GetSignalAsync(positionId, ct);
            if (sequence <= signal.LifecycleSeen || sequence <= signal.LifecycleAttempted)
                return false;

            signal.LifecycleSeen = sequence;
            signal.LifecycleRequestedAt ??= now;
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);

    internal async Task SeedRecommendationSchedulesAsync(CancellationToken ct)
    {
        await InTransactionAsync(async (tx, now) =>
        {
            var work = await (from recommendation in db.Recommendations.AsNoTracking()
                              join position in db.Positions on recommendation.PositionId equals position.Id
                              join account in db.ExchangeAccounts on position.ExchangeAccountId equals account.Id
                              where position.TrackingState == PositionTrackingState.Active &&
                                    account.ExchangeId == ExchangeId.Bybit &&
                                    account.ConnectionStatus != ExchangeAccountConnectionStatus.Disabled &&
                                    (position.MarketCategory == MarketCategory.Spot || position.MarketCategory == MarketCategory.Linear ||
                                        position.MarketCategory == MarketCategory.Inverse) &&
                                    (recommendation.Status == RecommendationStatus.Active ||
                                        recommendation.Status == RecommendationStatus.Acknowledged) &&
                                    recommendation.ContinuationContextJson != null &&
                                    recommendation.ValidUntil > now && recommendation.NextEvaluationAt <= now &&
                                    !db.PositionEvaluationSchedules.Any(schedule => schedule.PositionId == position.Id)
                              orderby recommendation.NextEvaluationAt, position.Id
                              select new PositionKey(account.UserId, position.Id))
                .Take(settings.DiscoveryBatchSize).ToArrayAsync(ct);
            await EnsureSchedulesAsync(tx, work, now, ct);
            return true;
        }, ct);
    }

    internal async Task<bool> StartAsync(
        PositionEvaluationLease lease, Versioned<Position> position, Versioned<ExchangeAccount> account,
        VersionedPortfolioState? portfolio, bool portfolioMatches, CancellationToken ct)
    {
        var timing = await InTransactionAsync<PositionEvaluationAttemptTiming?>(async (tx, now) =>
        {
            var schedule = await LockScheduleAsync(tx, lease.UserId.Value, lease.PositionId.Value, ct);
            now = await clock.GetUtcNowAsync(tx, ct);
            var timestamp = attemptClock.GetTimestamp();
            if (schedule is null || schedule.Value.Token != lease.Token ||
                schedule.Value.Until is not { } until || until <= now)
            {
                return null;
            }

            var reserve = schedule.Value.Next <= now;
            lease.Early = !reserve;
            var id = lease.PositionId.Value;
            var preparedAccountId = account.Value.Id.Value;
            var currentInput = await (
                from p in db.Positions
                join a in db.ExchangeAccounts on p.ExchangeAccountId equals a.Id
                where p.Id == id && a.Id == preparedAccountId && a.UserId == lease.UserId.Value
                select new
                {
                    PositionVersion = p.Version,
                    AccountVersion = a.Version,
                    PortfolioId = db.PortfolioStates.Where(s => s.ExchangeAccountId == p.ExchangeAccountId)
                        .OrderByDescending(s => s.CalculatedAt).ThenByDescending(s => s.Id)
                        .Select(s => (long?)s.Id).FirstOrDefault(),
                }).SingleOrDefaultAsync(ct);
            if (currentInput is null || currentInput.PositionVersion != position.Version.Value ||
                currentInput.AccountVersion != account.Version.Value || currentInput.PortfolioId != portfolio?.Id)
            {
                if (reserve)
                    throw new ConcurrencyConflictException("The scheduled preflight read outdated inputs.");

                return null;
            }

            var signal = await GetSignalAsync(id, ct);
            var current = (await recommendations.GetCurrentForPositionAsync(lease.UserId, lease.PositionId, ct))?.Value;
            if (current is not { Status: RecommendationStatus.Active or RecommendationStatus.Acknowledged } ||
                current.ValidUntil <= now)
            {
                current = null;
            }

            var lifecycle = signal.LifecycleRequestedAt is not null &&
                signal.LifecycleSeen > signal.LifecycleAttempted && signal.LifecycleSeen <= position.Value.Changes.Count;
            var portfolioSignal = IsPortfolioApplicable(signal, current, portfolio, portfolioMatches);
            var deadline = current is { HasContinuationPlan: true, NextEvaluationAt: { } due } &&
                due <= now && due <= schedule.Value.Next &&
                (signal.RecommendationId != current.Id.Value || signal.RecommendationDueAt != due);

            var key = position.Value.ExchangePositionKey;
            var (liquidation, adverse) = ((bool?)null, (bool?)null);
            if (position.Value.MarketCategory == MarketCategory.Linear &&
                (position.Value.SettlementAsset.Value is "USDT" or "USDC"))
            {
                var price = (await marketPrices.GetAsync(ExchangeId.Bybit, MarketCategory.Linear, [key.InstrumentId], ct))
                    .SingleOrDefault();
                var assessment = await assessments.GetLatestForPositionAsync(lease.UserId, lease.PositionId, ct);
                (liquidation, adverse) = PositionEvaluationTriggers.GetMarketZones(PositionEvaluationMarketInput.From(position.Value), price, assessment,
                    policies.AssessmentRules, settings.AdverseMoveAtrMultiplier, now);
                if (price is not null)
                {
                    signal.Liquidation.Observe(liquidation, price.ObservedAt, now);
                    signal.AdverseMove.Observe(adverse, price.ObservedAt, now);
                }
            }

            var liquidationApplicable = signal.Liquidation.IsApplicable(liquidation);
            var adverseApplicable = signal.AdverseMove.IsApplicable(adverse);
            var effectiveDueAt = reserve
                ? schedule.Value.Next
                : EarliestDueAt(
                    lifecycle ? signal.LifecycleRequestedAt : null,
                    portfolioSignal ? signal.PortfolioRequestedAt : null,
                    deadline ? current!.NextEvaluationAt : null,
                    liquidationApplicable ? signal.Liquidation.RequestedAt : null,
                    adverseApplicable ? signal.AdverseMove.RequestedAt : null);
            var attempt = effectiveDueAt is not null;

            // Срок и поколения фиксируются до рыночного IO. Новые наблюдения имеют собственный ключ.
            if (attempt)
            {
                if (deadline)
                {
                    signal.RecommendationId = current!.Id.Value;
                    signal.RecommendationDueAt = current.NextEvaluationAt;
                }

                signal.LifecycleAttempted = Math.Max(signal.LifecycleAttempted, position.Value.Changes.Count);
                if (portfolioMatches && portfolio?.Id is { } portfolioId)
                {
                    var accepted = new PortfolioKey(portfolio.State.CalculatedAt, portfolioId);
                    if (accepted.IsAfter(signal.PortfolioAttemptedAt, signal.PortfolioAttemptedId))
                    {
                        signal.PortfolioAttemptedAt = accepted.At;
                        signal.PortfolioAttemptedId = accepted.Id;
                    }
                }
            }

            if (signal.LifecycleSeen <= signal.LifecycleAttempted)
                signal.LifecycleRequestedAt = null;

            if (signal.PortfolioTransitionAt is { } transitionAt && signal.PortfolioTransitionId is { } transitionId &&
                (!new PortfolioKey(transitionAt, transitionId).IsAfter(signal.PortfolioAttemptedAt, signal.PortfolioAttemptedId) ||
                    !portfolioSignal && (portfolioMatches || !attempt)))
            {
                signal.PortfolioRequestedAt = null;
            }

            signal.Liquidation.Start(liquidationApplicable);
            signal.AdverseMove.Start(adverseApplicable);
            await db.SaveChangesAsync(ct);
            return effectiveDueAt is { } dueAt
                ? new(reserve ? PositionEvaluationClaimKind.Reserve : PositionEvaluationClaimKind.Early, dueAt, now, timestamp)
                : null;
        }, ct, PositionEvaluationCommitPhase.Preflight);

        lease.Timing ??= timing;
        return timing is not null;
    }

    private static DateTimeOffset? EarliestDueAt(params ReadOnlySpan<DateTimeOffset?> dueDates)
    {
        DateTimeOffset? earliest = null;
        foreach (var due in dueDates)
        {
            if (due is not null && (earliest is null || due < earliest))
                earliest = due;
        }

        return earliest;
    }

    private bool IsPortfolioApplicable(
        PositionEvaluationSignalEntity signal, Recommendation? recommendation,
        VersionedPortfolioState? portfolio, bool portfolioMatches)
    {
        if (signal.PortfolioRequestedAt is null || signal.PortfolioTransitionAt is not { } at ||
            signal.PortfolioTransitionId is not { } id || !portfolioMatches || portfolio?.Id is not { } currentId ||
            recommendation?.AddDecision != AddDecision.AddAllowed)
        {
            return false;
        }

        var transition = new PortfolioKey(at, id);
        return !transition.IsAfter(portfolio.State.CalculatedAt, currentId) &&
            transition.IsAfter(signal.PortfolioAttemptedAt, signal.PortfolioAttemptedId) &&
            PortfolioRiskPolicy.EvaluateRiskIncrease(portfolio.State, policies.PortfolioRisk).Decision == RiskIncreaseDecision.Blocked;
    }

    private async Task EnsureSchedulesAsync(
        NpgsqlTransaction tx, IReadOnlyCollection<PositionKey> work, DateTimeOffset now, CancellationToken ct)
    {
        if (work.Count == 0)
            return;

        await using var sql = new NpgsqlCommand($"""
            WITH missing AS MATERIALIZED (
                SELECT p.position_id
                FROM unnest(@ids, @owners) AS candidate(position_id, user_id)
                JOIN positions p USING (position_id)
                JOIN exchange_accounts a USING (exchange_account_id)
                WHERE a.user_id = candidate.user_id AND {PositionEvaluationScheduleStore.Eligibility}
                    AND p.tracking_state = 'Active'
                    AND NOT EXISTS (SELECT 1 FROM position_evaluation_schedules s WHERE s.position_id = p.position_id)
                ORDER BY p.position_id
                FOR KEY SHARE OF p
            )
            INSERT INTO position_evaluation_schedules (position_id, next_check_at)
            SELECT position_id, @next FROM missing ORDER BY position_id
            ON CONFLICT (position_id) DO NOTHING
            """, tx.Connection, tx);
        sql.Parameters.AddWithValue("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid, work.Select(x => x.PositionId).ToArray());
        sql.Parameters.AddWithValue("owners", NpgsqlDbType.Array | NpgsqlDbType.Uuid, work.Select(x => x.UserId).ToArray());
        sql.Parameters.AddWithValue("next", now + settings.Interval);
        await sql.ExecuteNonQueryAsync(ct);
    }

    private static async Task<(DateTimeOffset Next, Guid? Token, DateTimeOffset? Until)?> LockScheduleAsync(
        NpgsqlTransaction tx, Guid userId, Guid positionId, CancellationToken ct)
    {
        await using var sql = new NpgsqlCommand($"""
            SELECT s.next_check_at, s.lease_token, s.lease_until
            FROM position_evaluation_schedules s
            JOIN positions p USING (position_id)
            JOIN exchange_accounts a USING (exchange_account_id)
            WHERE s.position_id = @position AND a.user_id = @owner
                AND {PositionEvaluationScheduleStore.Eligibility} AND p.tracking_state = 'Active'
            FOR UPDATE OF s
            """, tx.Connection, tx);
        sql.Parameters.AddWithValue("position", positionId);
        sql.Parameters.AddWithValue("owner", userId);
        await using var reader = await sql.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            return null;

        return (reader.GetFieldValue<DateTimeOffset>(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
    }

    private async Task<PositionEvaluationSignalEntity> GetSignalAsync(Guid positionId, CancellationToken ct)
    {
        var signal = await db.PositionEvaluationSignals.FindAsync([positionId], ct);
        if (signal is not null)
            return signal;

        signal = new PositionEvaluationSignalEntity { PositionId = positionId };
        db.PositionEvaluationSignals.Add(signal);
        return signal;
    }

    private async Task<T> InTransactionAsync<T>(
        Func<NpgsqlTransaction, DateTimeOffset, Task<T>> execute, CancellationToken ct,
        PositionEvaluationCommitPhase? phase = null)
    {
        await using var tx = new PositionEvaluationCommitScope(await db.Database.BeginTransactionAsync(ct));
        var sql = (NpgsqlTransaction)tx.Transaction.GetDbTransaction();
        var now = await clock.GetUtcNowAsync(sql, ct);
        var result = await execute(sql, now);
        await tx.CommitAsync(phase, ct);
        db.ChangeTracker.Clear();
        return result;
    }
}
