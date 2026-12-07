using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Recommendations;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal sealed partial class PositionEvaluationSignalStore
{
    internal Task MarkPortfolioDirtyAsync(Guid owner, Guid accountId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO position_evaluation_portfolio_work (exchange_account_id, dirty_version, handled_version)
            SELECT exchange_account_id, 1, 0 FROM exchange_accounts
            WHERE exchange_account_id = {accountId} AND user_id = {owner} AND exchange_id = 'Bybit'
            ON CONFLICT (exchange_account_id) DO UPDATE
            SET dirty_version = position_evaluation_portfolio_work.dirty_version + 1
            """, ct);

    internal Task ProcessPortfolioPageAsync(CancellationToken ct) => InTransactionAsync(async (tx, now) =>
    {
        var entry = await LockPortfolioWorkAsync(tx, ct);
        if (entry is not { } active)
            return false;

        var work = await db.PositionEvaluationPortfolioWork.FindAsync([active.Account], ct)
            ?? throw new InvalidOperationException("The locked portfolio work row does not exist.");
        work.LastServedAt = now;
        var snapshots = db.PortfolioStates.AsNoTracking().Where(s => s.ExchangeAccountId == active.Account);
        var eligible = ActiveAddAllowedPositions(active.Account, now);
        var latest = await snapshots.OrderByDescending(s => s.CalculatedAt).ThenByDescending(s => s.Id)
            .FirstOrDefaultAsync(ct);

        if (latest is null)
        {
            CompletePortfolioRead(work);
        }
        else if (work.TransitionAt is { } transitionAt && work.TransitionId is { } transitionId)
        {
            if (ResolveDecision(latest) == RiskIncreaseDecision.Blocked)
                await RecordPortfolioPageAsync(tx, work, active.Owner, eligible, new(transitionAt, transitionId), now, ct);
            else
                ClearPortfolioTransition(work);
        }
        else
        {
            if (work.ReadingVersion is null)
            {
                work.ReadingVersion = work.DirtyVersion;
                work.UpperAt = latest.CalculatedAt;
                work.UpperId = latest.Id;
            }

            if (work.CheckpointAt is null)
                await InitializePortfolioCursorAsync(work, snapshots, eligible, ct);

            await ReadPortfolioTransitionsAsync(work, snapshots, ct);
        }

        await db.SaveChangesAsync(ct);
        return true;
    }, ct);

    private IQueryable<RecommendationEntity> ActiveAddAllowedPositions(Guid accountId, DateTimeOffset now) =>
        from r in db.Recommendations.AsNoTracking()
        join p in db.Positions on r.PositionId equals p.Id
        where p.ExchangeAccountId == accountId && p.TrackingState == PositionTrackingState.Active &&
              (p.MarketCategory == MarketCategory.Spot || p.MarketCategory == MarketCategory.Linear ||
                  p.MarketCategory == MarketCategory.Inverse) &&
              (r.Status == RecommendationStatus.Active || r.Status == RecommendationStatus.Acknowledged) &&
              r.ValidUntil > now && r.AddDecision == AddDecision.AddAllowed
        select r;

    private async Task InitializePortfolioCursorAsync(
        PositionEvaluationPortfolioWorkEntity work, IQueryable<PortfolioStateEntity> snapshots,
        IQueryable<RecommendationEntity> eligible, CancellationToken ct)
    {
        var anchor = await (from r in eligible
                            join assessment in db.PositionAssessments on r.AssessmentId equals assessment.Id
                            where assessment.ExchangeAccountId == work.ExchangeAccountId &&
                                  assessment.PositionId == r.PositionId &&
                                  assessment.PortfolioCalculatedAt <= work.UpperAt
                            select (DateTimeOffset?)assessment.PortfolioCalculatedAt).MinAsync(ct);
        if (anchor is null)
        {
            var upper = await snapshots.SingleAsync(s => s.Id == work.UpperId, ct);
            SetPortfolioCheckpoint(work, upper);
            return;
        }

        var baseline = await snapshots.Where(s => s.CalculatedAt <= anchor.Value)
            .OrderByDescending(s => s.CalculatedAt).ThenByDescending(s => s.Id).FirstOrDefaultAsync(ct);
        if (baseline is not null)
            SetPortfolioCheckpoint(work, baseline);
    }

    private async Task ReadPortfolioTransitionsAsync(
        PositionEvaluationPortfolioWorkEntity work, IQueryable<PortfolioStateEntity> snapshots, CancellationToken ct)
    {
        var lowerAt = work.CheckpointAt;
        var lowerId = work.CheckpointId;
        var upperAt = work.UpperAt;
        var upperId = work.UpperId;
        var page = await snapshots.Where(s =>
                (lowerAt == null || s.CalculatedAt > lowerAt || s.CalculatedAt == lowerAt && s.Id > lowerId) &&
                (s.CalculatedAt < upperAt || s.CalculatedAt == upperAt && s.Id <= upperId))
            .OrderBy(s => s.CalculatedAt).ThenBy(s => s.Id).Take(settings.DiscoveryBatchSize)
            .ToArrayAsync(ct);

        foreach (var snapshot in page)
        {
            var previous = work.CheckpointDecision;
            SetPortfolioCheckpoint(work, snapshot);
            if (previous != RiskIncreaseDecision.Allowed || work.CheckpointDecision != RiskIncreaseDecision.Blocked)
                continue;

            work.TransitionAt = snapshot.CalculatedAt;
            work.TransitionId = snapshot.Id;
            return;
        }

        if (page.Length < settings.DiscoveryBatchSize || work.CheckpointId == upperId)
            CompletePortfolioRead(work);
    }

    private async Task RecordPortfolioPageAsync(
        NpgsqlTransaction tx, PositionEvaluationPortfolioWorkEntity work, Guid owner,
        IQueryable<RecommendationEntity> eligible, PortfolioKey transition, DateTimeOffset now, CancellationToken ct)
    {
        var cursor = work.PositionCursor;
        var ids = await eligible.Where(r => cursor == null || r.PositionId.CompareTo(cursor.Value) > 0)
            .OrderBy(r => r.PositionId).Select(r => r.PositionId).Take(settings.DiscoveryBatchSize).ToArrayAsync(ct);
        await EnsureSchedulesAsync(tx, ids.Select(id => new PositionKey(owner, id)).ToArray(), now, ct);

        foreach (var positionId in ids)
        {
            if (await LockScheduleAsync(tx, owner, positionId, ct) is null ||
                !await eligible.AnyAsync(r => r.PositionId == positionId, ct))
            {
                continue;
            }

            var signal = await GetSignalAsync(positionId, ct);
            if (!transition.IsAfter(signal.PortfolioTransitionAt, signal.PortfolioTransitionId) ||
                !transition.IsAfter(signal.PortfolioAttemptedAt, signal.PortfolioAttemptedId))
            {
                continue;
            }

            signal.PortfolioTransitionAt = transition.At;
            signal.PortfolioTransitionId = transition.Id;
            signal.PortfolioRequestedAt ??= now;
        }

        if (ids.Length < settings.DiscoveryBatchSize)
            ClearPortfolioTransition(work);
        else
            work.PositionCursor = ids[^1];
    }

    private static async Task<(Guid Account, Guid Owner)?> LockPortfolioWorkAsync(NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            SELECT w.exchange_account_id, a.user_id
            FROM position_evaluation_portfolio_work w JOIN exchange_accounts a USING (exchange_account_id)
            WHERE w.dirty_version <> w.handled_version AND a.connection_status <> 'Disabled' AND a.exchange_id = 'Bybit'
            ORDER BY w.last_served_at NULLS FIRST, w.exchange_account_id
            LIMIT 1 FOR UPDATE OF w SKIP LOCKED
            """, tx.Connection, tx);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? (reader.GetGuid(0), reader.GetGuid(1)) : null;
    }

    private RiskIncreaseDecision ResolveDecision(PortfolioStateEntity state) =>
        PortfolioRiskPolicy.EvaluateRiskIncrease(state.IsComplete, state.IsFresh, state.FreeCapitalPercent,
            state.GrossExposureToEquityPercent, state.LargestPositionConcentrationPercent, policies.PortfolioRisk).Decision;

    private void SetPortfolioCheckpoint(PositionEvaluationPortfolioWorkEntity work, PortfolioStateEntity snapshot)
    {
        work.CheckpointAt = snapshot.CalculatedAt;
        work.CheckpointId = snapshot.Id;
        work.CheckpointDecision = ResolveDecision(snapshot);
    }

    private static void ClearPortfolioTransition(PositionEvaluationPortfolioWorkEntity work)
    {
        work.TransitionAt = null;
        work.TransitionId = null;
        work.PositionCursor = null;
    }

    private static void CompletePortfolioRead(PositionEvaluationPortfolioWorkEntity work)
    {
        work.HandledVersion = work.ReadingVersion ?? work.DirtyVersion;
        work.ReadingVersion = null;
        work.UpperAt = null;
        work.UpperId = null;
        ClearPortfolioTransition(work);
    }
}
