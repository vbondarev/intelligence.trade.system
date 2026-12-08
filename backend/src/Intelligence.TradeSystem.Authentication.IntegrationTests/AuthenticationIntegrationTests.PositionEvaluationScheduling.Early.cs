using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Realtime.State;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests
{
    private static readonly int[] BlockedPortfolioSnapshotSeconds = [1, 2];
    [Fact]
    public Task Early_recommendation_seeds_schedule_and_failure_preserves_reserve() =>
        WithScheduleRegressionAsync(async run =>
        {
            var owner = UserId.FromGuid(userId);
            var positionId = run.Position.Id.Value;
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var evaluation = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
            var manual = await evaluation.EvaluateAsync(owner, run.Position.Id);
            Assert.Equal(PositionEvaluationOutcome.Succeeded, manual.Outcome);
            Assert.Empty(await run.Db.PositionEvaluationSchedules.ToArrayAsync());

            var recommendation = await run.Db.Recommendations.AsNoTracking().SingleAsync();
            var due = recommendation.CreatedAt.AddSeconds(1);
            await run.Db.Recommendations.Where(row => row.Id == recommendation.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, due));

            run.Clock.Set(due);
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            await signals.SeedRecommendationSchedulesAsync(default);
            var schedule = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(due + RegressionInterval, schedule.NextCheckAt);
            Assert.Null(schedule.LastCheckedAt);

            var accountId = run.Position.ExchangePositionKey.ExchangeAccountId;
            await new PortfolioStateRepository(run.Db).SaveAsync(owner, PortfolioState.Create(accountId, [run.Position],
                new PortfolioCapitalState(1_000m, 0m, due, 1_000m), due, TimeSpan.FromMinutes(10),
                positionsFullyReconciled: true));

            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var previousCalls = run.Market.Calls;
            run.Market.BeforeSnapshot = _ => throw new MarketDataUnavailableException("Тестовый отказ рынка.");
            await run.Worker.SweepAsync(default);
            Assert.Equal(previousCalls + 1, run.Market.Calls);
            var rejected = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(due, rejected.LastCheckedAt);
            Assert.Null(rejected.LastSucceededAt);
            Assert.Equal(schedule.NextCheckAt, rejected.NextCheckAt);
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            Assert.Single(await run.Db.Set<PositionAssessmentComparisonEntity>().AsNoTracking()
                .Where(comparison => comparison.PositionId == positionId).ToArrayAsync());

            await signals.RecordLifecycleAsync(userId, accountId.Value, positionId, 1, default);
            await run.Db.Recommendations.Where(row => row.Id == recommendation.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.AddDecision, AddDecision.AddAllowed));
            await signals.MarkPortfolioDirtyAsync(owner.Value, accountId.Value, default);
            await signals.ProcessPortfolioPageAsync(default);
            var transition = await run.Db.PositionEvaluationPortfolioWork.AsNoTracking().SingleAsync();
            Assert.Equal(due, transition.TransitionAt);
            await signals.ProcessPortfolioPageAsync(default);
            Assert.Null((await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync()).PortfolioRequestedAt);
            await run.Db.Recommendations.Where(row => row.Id == recommendation.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.AddDecision, recommendation.AddDecision));
            await run.Worker.SweepAsync(default);
            Assert.Equal(previousCalls + 1, run.Market.Calls);

            run.Market.BeforeSnapshot = null;
            run.Clock.Set(schedule.NextCheckAt);
            await run.Worker.SweepAsync(default);
            Assert.Equal(previousCalls + 2, run.Market.Calls);
            await AssertScheduledSuccessAsync(run.Db, positionId, schedule.NextCheckAt, before);
            var comparisons = await run.Db.Set<PositionAssessmentComparisonEntity>().AsNoTracking()
                .Where(comparison => comparison.PositionId == positionId).ToArrayAsync();
            Assert.Equal(2, comparisons.Length);
            var manualId = manual.Snapshot!.Assessment.Id.Value;
            Assert.Equal(manualId, Assert.Single(comparisons, comparison => comparison.AssessmentId != manualId).PreviousAssessmentId);
        }, earlyTriggers: true);

    [Fact]
    public Task Portfolio_initial_dirty_preserves_transition_between_two_blocked_snapshots() =>
        WithScheduleRegressionAsync(async run =>
        {
            var owner = UserId.FromGuid(userId);
            var account = run.Position.ExchangePositionKey.ExchangeAccountId;
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var evaluation = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
            Assert.Equal(PositionEvaluationOutcome.Succeeded, (await evaluation.EvaluateAsync(owner, run.Position.Id)).Outcome);
            // Задаём сохранённое условие отбора для fan-out без зависимости от выбранного действия оценки.
            await run.Db.Recommendations.ExecuteUpdateAsync(set => set.SetProperty(r => r.AddDecision, AddDecision.AddAllowed));

            var store = new PortfolioStateRepository(run.Db);
            foreach (var seconds in BlockedPortfolioSnapshotSeconds)
            {
                var asOf = run.InitialTime.AddSeconds(seconds);
                await store.SaveAsync(owner, PortfolioState.Create(account, [run.Position],
                    new PortfolioCapitalState(1_000m, 0m, asOf, 1_000m),
                    asOf, TimeSpan.FromMinutes(10), positionsFullyReconciled: true));
            }

            run.Clock.Set(run.InitialTime.AddSeconds(2));
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            await signals.MarkPortfolioDirtyAsync(owner.Value, account.Value, default);
            await signals.ProcessPortfolioPageAsync(default);
            var transition = await run.Db.PositionEvaluationPortfolioWork.AsNoTracking().SingleAsync();
            Assert.Equal(run.InitialTime.AddSeconds(1), transition.TransitionAt);
            await signals.ProcessPortfolioPageAsync(default);
            var pending = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.Equal(run.Position.Id.Value, pending.PositionId);
            Assert.Equal(transition.TransitionId, pending.PortfolioTransitionId);
            Assert.NotNull(pending.PortfolioRequestedAt);
            Assert.Equal(run.InitialTime.AddSeconds(2) + RegressionInterval,
                (await ReadScheduleAsync(run.Db, run.Position.Id.Value)).NextCheckAt);

            await signals.MarkPortfolioDirtyAsync(owner.Value, account.Value, default);
            await signals.ProcessPortfolioPageAsync(default);
            await signals.ProcessPortfolioPageAsync(default);
            Assert.Equal(transition.TransitionId,
                (await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync()).PortfolioTransitionId);
        }, earlyTriggers: true);

    [Fact]
    public Task Stale_price_parks_unattempted_episode_until_new_observation_inside_same_zone() =>
        WithScheduleRegressionAsync(async run =>
        {
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            var market = scope.ServiceProvider.GetRequiredService<IMarketMarkPriceStore>();

            MarketMarkPrice Quote(DateTimeOffset at) => new()
            {
                Exchange = ExchangeId.Bybit,
                Category = MarketCategory.Linear,
                Symbol = run.Position.ExchangePositionKey.InstrumentId,
                MarkPrice = 50.1m,
                ObservedAt = at,
                ReceivedAt = at,
                Source = MarketMarkPriceSource.PublicTicker,
            };

            await market.UpsertAsync([Quote(run.InitialTime)]);
            await signals.ReadMarketPageAsync(null, default);
            var initial = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.Equal(run.InitialTime, initial.Liquidation.EnteredAt);
            Assert.NotNull(initial.Liquidation.RequestedAt);

            run.Clock.Set(run.InitialTime.AddSeconds(5));
            await run.Worker.SweepAsync(default);
            Assert.Equal(0, run.Market.Calls);
            var rejectedAttempt = Assert.Single(run.Log.Attempts);
            Assert.Equal("excluded", rejectedAttempt["Outcome"]);
            Assert.Equal("not_confirmed", rejectedAttempt["Timing"]);
            Assert.Null(rejectedAttempt["WaitMs"]);
            Assert.Null(rejectedAttempt["DurationMs"]);
            Assert.IsType<double>(rejectedAttempt["ProcessingMs"]);
            var parked = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.Equal(initial.Liquidation.EnteredAt, parked.Liquidation.EnteredAt);
            Assert.False(parked.Liquidation.Attempted);
            Assert.Null(parked.Liquidation.RequestedAt);

            var newPriceAt = run.InitialTime.AddSeconds(6);
            run.Clock.Set(newPriceAt);
            await market.UpsertAsync([Quote(newPriceAt)]);
            await run.Worker.SweepAsync(default);
            await run.Worker.SweepAsync(default);
            Assert.Equal(1, run.Market.Calls);
            var completed = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.True(completed.Liquidation.Attempted);
            Assert.Equal(initial.Liquidation.EnteredAt, completed.Liquidation.EnteredAt);
            Assert.Equal(newPriceAt, completed.Liquidation.ObservedAt);
        }, earlyTriggers: true);

    [Fact]
    public Task Adverse_move_uses_the_last_reliable_atr_and_triggers_at_the_threshold() =>
        WithScheduleRegressionAsync(async run =>
        {
            var owner = UserId.FromGuid(userId);
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
            Assert.Equal(PositionEvaluationOutcome.Succeeded, (await service.EvaluateAsync(owner, run.Position.Id)).Outcome);
            var baseAssessment = await run.Db.PositionAssessments.AsNoTracking().SingleAsync();
            var observedAt = baseAssessment.CreatedAt.AddSeconds(1);
            run.Clock.Set(observedAt);
            var market = scope.ServiceProvider.GetRequiredService<IMarketMarkPriceStore>();
            await market.UpsertAsync([new MarketMarkPrice
            {
                Exchange = ExchangeId.Bybit,
                Category = MarketCategory.Linear,
                Symbol = run.Position.ExchangePositionKey.InstrumentId,
                MarkPrice = 103m,
                ObservedAt = observedAt,
                ReceivedAt = observedAt,
                Source = MarketMarkPriceSource.PublicTicker,
            }]);

            var before = await ReadEvaluationWritesAsync(run.Db, run.Position.Id.Value);
            await run.Worker.SweepAsync(default);
            await AssertScheduledSuccessAsync(run.Db, run.Position.Id.Value, observedAt, before);
            var earlyAssessment = await run.Db.PositionAssessments.AsNoTracking()
                .SingleAsync(assessment => assessment.Id != baseAssessment.Id);
            var comparisons = scope.ServiceProvider.GetRequiredService<IPositionAssessmentComparisonStore>();
            var comparison = await comparisons.GetAsync(owner, run.Position.Id, PositionAssessmentId.FromGuid(earlyAssessment.Id));
            Assert.Equal(baseAssessment.Id, comparison!.PreviousAssessmentId!.Value.Value);
            Assert.DoesNotContain(comparison.Comparison.Fields, field => field.Status == AssessmentComparisonStatus.Changed);
            var signal = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.True(signal.AdverseMove.Attempted);
            Assert.False(signal.Liquidation.Attempted);
        }, earlyTriggers: true);

    [Fact]
    public Task New_lifecycle_input_during_early_attempt_is_available_after_the_conflict() =>
        WithScheduleRegressionAsync(async run =>
        {
            var owner = UserId.FromGuid(userId);
            var account = run.Position.ExchangePositionKey.ExchangeAccountId;
            var positionId = run.Position.Id.Value;
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            await signals.RecordLifecycleAsync(owner.Value, account.Value, positionId, 1, default);
            run.Market.BeforeSnapshot = async ct =>
            {
                run.Market.BeforeSnapshot = null;
                await using var changeScope = run.ScopeFactory.CreateAsyncScope();
                var context = changeScope.ServiceProvider.GetRequiredService<TradeSystemDbContext>();
                var positions = new PositionRepository(context);
                var previous = await positions.GetByIdAsync(owner, run.Position.Id, ct);
                Assert.NotNull(previous);
                var position = previous.Value;
                var observedAt = TimestampCanonicalizer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
                position.ApplyObservation(2m, observedAt, position.AverageEntryPrice,
                    positionValue: 200m, leverage: 2m, markPrice: 105m, liquidationPrice: 50m,
                    unrealizedPnl: 10m, stopLoss: 95m);
                await positions.SaveAsync(owner, position, previous.Version, ct);
                await new PortfolioStateRepository(context).SaveAsync(owner, PortfolioState.Create(account, [position],
                    new PortfolioCapitalState(1_000m, 800m, observedAt, 1_000m), observedAt,
                    TimeSpan.FromMinutes(10), positionsFullyReconciled: true), ct);
                await changeScope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>()
                    .RecordLifecycleAsync(owner.Value, account.Value, positionId, 2, ct);
            };

            await run.Worker.SweepAsync(default);
            Assert.Equal(1, run.Market.Calls);
            Assert.Empty(await run.Db.PositionAssessments.ToArrayAsync());
            var waiting = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync();
            Assert.Equal(1, waiting.LifecycleAttempted);
            Assert.Equal(2, waiting.LifecycleSeen);
            Assert.NotNull(waiting.LifecycleRequestedAt);

            await run.Worker.SweepAsync(default);
            Assert.Equal(2, run.Market.Calls);
            Assert.Single(await run.Db.PositionAssessments.ToArrayAsync());
            Assert.Null((await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync()).LifecycleRequestedAt);
        }, earlyTriggers: true);

    [Fact]
    public Task Single_slot_worker_serves_reserve_even_when_early_work_is_available() =>
        WithScheduleRegressionAsync(async run =>
        {
            var planned = run.Position.Id.Value;
            var other = await SeedScheduledPositionAsync(run.DbOptions, run.InitialTime, secondUserId, completePortfolio: true);
            await run.Worker.SweepAsync(default);
            await run.Db.PositionEvaluationSchedules.Where(row => row.PositionId == planned)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.NextCheckAt, run.InitialTime));

            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            await signals.RecordLifecycleAsync(secondUserId, other.ExchangePositionKey.ExchangeAccountId.Value,
                other.Id.Value, 1, default);

            await run.Worker.SweepAsync(default);
            Assert.Equal(1, run.Market.Calls);
            Assert.Single(await run.Db.PositionEvaluationSchedules.AsNoTracking()
                .Where(row => row.LastSucceededAt != null).ToArrayAsync());

            await run.Worker.SweepAsync(default);
            Assert.Equal(2, run.Market.Calls);
            Assert.Equal(2, await run.Db.PositionEvaluationSchedules.CountAsync(row => row.LastSucceededAt != null));
        }, earlyTriggers: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Early_backlog_preserves_plan_and_budget_after_rate_limit_or_timeout(bool timeout) =>
        WithScheduleRegressionAsync(async run =>
        {
            var planned = run.Position.Id.Value;
            var candidates = new Dictionary<Guid, (Guid Owner, Guid Account)>();
            for (var index = 0; index < 3; index++)
            {
                var owner = Guid.NewGuid();
                var position = await SeedScheduledPositionAsync(
                    run.DbOptions, run.InitialTime, owner, completePortfolio: true);
                candidates.Add(position.Id.Value, (owner, position.ExchangePositionKey.ExchangeAccountId.Value));
            }

            await run.Worker.SweepAsync(default);
            Assert.Equal(0, run.Market.Calls);
            await run.Db.PositionEvaluationSchedules.Where(row => row.PositionId == planned)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.NextCheckAt, run.InitialTime));

            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var signals = scope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>();
            foreach (var (positionId, candidate) in candidates)
                await signals.RecordLifecycleAsync(candidate.Owner, candidate.Account, positionId, 1, default);

            run.Market.BeforeSnapshot = ct => run.Market.Calls != 1
                ? Task.CompletedTask
                : timeout
                    ? Task.Delay(Timeout.InfiniteTimeSpan, ct)
                    : Task.FromException(new MarketDataUnavailableException("Bybit 10006: Too many visits"));
            await run.Worker.SweepAsync(default);
            Assert.Equal(1, run.Market.Calls);
            var failed = await run.Db.PositionEvaluationSchedules.AsNoTracking()
                .SingleAsync(row => row.LastCheckedAt != null && row.LastSucceededAt == null);
            Assert.Contains(failed.PositionId, candidates.Keys);
            Assert.Equal(run.InitialTime + RegressionInterval, failed.NextCheckAt);
            Assert.Null(failed.LeaseToken);

            var failedCandidate = candidates[failed.PositionId];
            await signals.RecordLifecycleAsync(failedCandidate.Owner, failedCandidate.Account, failed.PositionId, 1, default);
            await run.Worker.SweepAsync(default);
            Assert.Equal(2, run.Market.Calls);
            Assert.Equal(run.InitialTime, (await ReadScheduleAsync(run.Db, planned)).LastSucceededAt);

            await run.Worker.SweepAsync(default);
            Assert.Equal(3, run.Market.Calls);
            await run.Worker.SweepAsync(default);
            Assert.Equal(4, run.Market.Calls);
            await run.Worker.SweepAsync(default);
            Assert.Equal(4, run.Market.Calls);
            var preserved = await ReadScheduleAsync(run.Db, failed.PositionId);
            Assert.Equal(failed.NextCheckAt, preserved.NextCheckAt);
            Assert.Null(preserved.LastSucceededAt);
            Assert.Equal(3, await run.Db.PositionEvaluationSchedules.CountAsync(row => row.LastSucceededAt != null));
        }, earlyTriggers: true);

    [Fact]
    public Task First_signal_and_discovery_wait_under_parent_lock_and_create_one_schedule() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var accountId = run.Position.ExchangePositionKey.ExchangeAccountId.Value;
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var ct = deadline.Token;

            await using var signalScope = run.ScopeFactory.CreateAsyncScope();
            await using var discoveryScope = run.ScopeFactory.CreateAsyncScope();
            var signalDb = signalScope.ServiceProvider.GetRequiredService<TradeSystemDbContext>();
            var discoveryDb = discoveryScope.ServiceProvider.GetRequiredService<TradeSystemDbContext>();
            await signalDb.Database.OpenConnectionAsync(ct);
            await discoveryDb.Database.OpenConnectionAsync(ct);
            var signalPid = await signalDb.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(ct);
            var discoveryPid = await discoveryDb.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync(ct);

            // Воссоздаём блокировку позиции входом сохранения оценки либо reconciliation.
            await using var positionLock = await run.Db.Database.BeginTransactionAsync(ct);
            await run.Db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT position_id FROM positions WHERE position_id = {positionId} FOR UPDATE", ct);

            var signal = signalScope.ServiceProvider.GetRequiredService<PositionEvaluationSignalStore>()
                .RecordLifecycleAsync(userId, accountId, positionId, 1, ct);
            var discovery = discoveryScope.ServiceProvider.GetRequiredService<PositionEvaluationScheduleStore>()
                .DiscoverAsync(null, 1, RegressionInterval, ct);
            var writers = Task.WhenAll(signal, discovery);

            // Наблюдаем настоящие ожидания блокировок. До их появления транзакция остаётся открытой.
            await using var observer = new TradeSystemDbContext(run.DbOptions);
            var waiting = 0;
            try
            {
                while (waiting < 2 && !writers.IsCompleted)
                {
                    waiting = await observer.Database.SqlQuery<int>($"""
                        SELECT count(*)::integer AS "Value"
                        FROM pg_stat_activity
                        WHERE pid IN ({signalPid}, {discoveryPid}) AND wait_event_type = 'Lock'
                        """).SingleAsync(ct);
                    if (waiting < 2)
                        await Task.Delay(20, ct);
                }
            }
            finally
            {
                await positionLock.RollbackAsync(CancellationToken.None);
            }

            await writers.WaitAsync(ct);
            Assert.Equal(2, waiting);
            var schedule = await run.Db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(ct);
            var persisted = await run.Db.PositionEvaluationSignals.AsNoTracking().SingleAsync(ct);
            Assert.Equal(positionId, schedule.PositionId);
            Assert.Equal(positionId, persisted.PositionId);
            Assert.Equal(run.InitialTime + RegressionInterval, schedule.NextCheckAt);
            Assert.Null(schedule.LeaseToken);
            Assert.Equal(1, persisted.LifecycleSeen);
            Assert.Equal(run.InitialTime, persisted.LifecycleRequestedAt);
        }, earlyTriggers: true);
}
