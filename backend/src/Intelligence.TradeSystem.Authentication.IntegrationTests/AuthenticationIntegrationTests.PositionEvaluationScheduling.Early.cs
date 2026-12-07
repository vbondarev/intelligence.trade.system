using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Realtime.State;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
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
            var observedAt = (await run.Db.PositionAssessments.AsNoTracking().SingleAsync()).CreatedAt.AddSeconds(1);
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
}
