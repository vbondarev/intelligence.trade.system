using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-Migrations")]
public sealed class PositionEvaluationSchedulePostgreSqlTests(PostgreSqlMigrationFixture fixture)
{
    private static readonly DateTimeOffset T0 = new(2026, 9, 22, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(2);

    [Fact]
    public async Task Comparison_migration_keeps_existing_assessments_without_write_order()
    {
        await WithDatabaseAsync(async (_, db) =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261207150541_AddPositionEvaluationSignals");
            var account = AddAccount(db, UserId.New());
            var position = AddPosition(db, account, 1);
            await db.SaveChangesAsync();
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO position_assessments (
                    position_assessment_id, position_id, exchange_account_id, instrument_id,
                    position_observed_at, portfolio_calculated_at, market_captured_at,
                    rule_version, base_policy_configuration_version, base_policy_configuration_hash,
                    policy_configuration_version, policy_configuration_hash,
                    created_at, valid_until, portfolio_risk_decision)
                SELECT {id}, position_id, exchange_account_id, instrument_id,
                    {T0}, {T0}, {T0}, 'legacy', 'legacy', 'legacy', 'legacy', 'legacy',
                    {T0}, {T0 + Interval}, 'Blocked'
                FROM positions WHERE position_id = {position}
                """);

            await db.Database.MigrateAsync();
            var assessment = await db.PositionAssessments.SingleAsync(row => row.Id == id);
            Assert.Null(assessment.WriteOrder);
            Assert.False(db.Database.HasPendingModelChanges());
        });
    }

    [Fact]
    public async Task Existing_and_new_positions_are_discovered_in_bounded_pages_and_keep_history()
    {
        await WithDatabaseAsync(async (options, db) =>
        {
            await db.GetService<IMigrator>().MigrateAsync("20261203182651_AddPositionDisplayEntryPrice");
            var firstUser = UserId.New();
            var secondUser = UserId.New();
            var enabledAccount = AddAccount(db, firstUser);
            var disabledAccount = AddAccount(db, secondUser, ExchangeAccountConnectionStatus.Disabled);
            var secondAccount = AddAccount(db, secondUser, ExchangeAccountConnectionStatus.Unavailable);
            var disabled = AddPosition(db, disabledAccount, 1);
            var closed = AddPosition(db, enabledAccount, 2, state: PositionTrackingState.Closed);
            var spot = AddPosition(db, enabledAccount, 3, MarketCategory.Spot);
            var stale = AddPosition(db, secondAccount, 4, MarketCategory.Inverse, PositionTrackingState.Stale);
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.False(db.Database.HasPendingModelChanges());

            var clock = new TestClock(T0);
            var store = new PositionEvaluationScheduleStore(db, clock);
            var cursor = await store.DiscoverAsync(null, 1, Interval, default);
            Assert.Equal(disabled, cursor);
            Assert.Empty(await db.PositionEvaluationSchedules.ToArrayAsync());
            cursor = await store.DiscoverAsync(cursor, 1, Interval, default);
            Assert.Equal(spot, cursor);
            cursor = await store.DiscoverAsync(cursor, 1, Interval, default);
            Assert.Equal(stale, cursor);
            Assert.Null(await store.DiscoverAsync(cursor, 1, Interval, default));

            var rows = await db.PositionEvaluationSchedules.AsNoTracking().OrderBy(s => s.PositionId).ToArrayAsync();
            Assert.Equal(new[] { spot, stale }, rows.Select(s => s.PositionId));
            Assert.DoesNotContain(rows, row => row.PositionId == closed);
            Assert.All(rows, row =>
            {
                Assert.Equal(T0 + Interval, row.NextCheckAt);
                Assert.Null(row.LastCheckedAt);
                Assert.Null(row.LastSucceededAt);
            });
            Assert.Null(await store.ClaimAsync(LeaseDuration, default));

            clock.Now = T0 + Interval;
            await using var otherContext = new TradeSystemDbContext(options);
            var otherStore = new PositionEvaluationScheduleStore(otherContext, clock);
            var first = Assert.IsType<PositionEvaluationLease>(await store.ClaimAsync(LeaseDuration, default));
            Assert.Equal(spot, first.PositionId.Value);
            Assert.Equal(firstUser, first.UserId);
            var second = Assert.IsType<PositionEvaluationLease>(await otherStore.ClaimAsync(LeaseDuration, default));
            Assert.Equal(stale, second.PositionId.Value);
            Assert.Equal(secondUser, second.UserId);
            Assert.Null(await store.ClaimAsync(LeaseDuration, default));

            Assert.False(await otherStore.FinishAsync(first with { UserId = secondUser }, Interval, false, default));
            Assert.True(await store.FinishAsync(first, Interval, false, default));
            var failed = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(s => s.PositionId == spot);
            Assert.Equal(clock.Now, failed.LastCheckedAt);
            Assert.Equal(clock.Now + Interval, failed.NextCheckAt);
            Assert.Null(failed.LastSucceededAt);

            clock.Now += LeaseDuration;
            var replacement = Assert.IsType<PositionEvaluationLease>(await otherStore.ClaimAsync(LeaseDuration, default));
            Assert.Equal(second.PositionId, replacement.PositionId);
            Assert.NotEqual(second.Token, replacement.Token);
            Assert.False(await store.FinishAsync(second, Interval, false, default));
            Assert.True(await otherStore.FinishAsync(replacement, Interval, true, default));
            var excluded = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(s => s.PositionId == stale);
            Assert.Null(excluded.LastCheckedAt);
            Assert.Equal(T0 + Interval, excluded.NextCheckAt);

            var unknown = AddPosition(db, secondAccount, 5, state: PositionTrackingState.Unknown);
            await db.SaveChangesAsync();
            await db.ExchangeAccounts.Where(a => a.Id == disabledAccount).ExecuteUpdateAsync(
                update => update.SetProperty(a => a.ConnectionStatus, ExchangeAccountConnectionStatus.Unknown));
            await store.DiscoverAsync(null, 32, Interval, default);
            var discovered = await db.PositionEvaluationSchedules.AsNoTracking()
                .Where(s => s.PositionId == unknown || s.PositionId == disabled).ToArrayAsync();
            Assert.Equal(2, discovered.Length);
            Assert.All(discovered, row => Assert.Equal(clock.Now + Interval, row.NextCheckAt));
        });
    }

    [Fact]
    public async Task Commit_requires_an_owned_unexpired_lease_and_is_atomic_with_evaluation_transaction()
    {
        await WithDatabaseAsync(async (options, db) =>
        {
            await db.Database.MigrateAsync();
            var user = UserId.New();
            var account = AddAccount(db, user);
            var position = AddPosition(db, account, 1);
            await db.SaveChangesAsync();

            var clock = new TestClock(T0);
            var store = new PositionEvaluationScheduleStore(db, clock);
            await store.DiscoverAsync(null, 10, Interval, default);
            clock.Now += Interval;
            var lease = Assert.IsType<PositionEvaluationLease>(await store.ClaimAsync(LeaseDuration, default));
            var commit = store.Bind(lease, Interval);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => commit.LockOwnedLeaseAsync(user, lease.PositionId, default));

            clock.Now += LeaseDuration;
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                Assert.False(await commit.LockOwnedLeaseAsync(user, lease.PositionId, default));
                await transaction.RollbackAsync();
            }

            await using var secondContext = new TradeSystemDbContext(options);
            var secondStore = new PositionEvaluationScheduleStore(secondContext, clock);
            lease = Assert.IsType<PositionEvaluationLease>(await secondStore.ClaimAsync(LeaseDuration, default));
            commit = store.Bind(lease, Interval);
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                Assert.True(await commit.LockOwnedLeaseAsync(user, lease.PositionId, default));
                clock.Now += LeaseDuration;
                Assert.Null(await secondStore.ClaimAsync(LeaseDuration, default));
                await commit.CompleteSuccessAsync(default);
                await transaction.RollbackAsync();
            }

            var previousState = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(position, previousState.PositionId);
            Assert.Equal(lease.Token, previousState.LeaseToken);
            Assert.Null(previousState.LastSucceededAt);
            var nextLease = Assert.IsType<PositionEvaluationLease>(await secondStore.ClaimAsync(LeaseDuration, default));
            var success = store.Bind(nextLease, Interval);
            await using (var transaction = await db.Database.BeginTransactionAsync())
            {
                Assert.True(await success.LockOwnedLeaseAsync(user, nextLease.PositionId, default));
                await success.CompleteSuccessAsync(default);
                await transaction.CommitAsync();
            }

            // Повтор записи отказа моделирует потерю подтверждения после состоявшегося commit.
            Assert.False(await secondStore.FinishAsync(nextLease, Interval, false, default));
            var finished = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(clock.Now, finished.LastCheckedAt);
            Assert.Equal(clock.Now, finished.LastSucceededAt);
            Assert.Equal(clock.Now + Interval, finished.NextCheckAt);
            Assert.Null(finished.LeaseToken);
        });
    }

    [Fact]
    public async Task Production_database_clock_does_not_claim_future_rows()
    {
        await WithDatabaseAsync(async (options, db) =>
        {
            await db.Database.MigrateAsync();
            var account = AddAccount(db, UserId.New());
            AddPosition(db, account, 1);
            await db.SaveChangesAsync();
            var services = new ServiceCollection();
            services.AddScoped<TradeSystemDbContext>(_ => new TradeSystemDbContext(options));
            services.AddSingleton<PositionEvaluationScheduleClock>();
            services.AddScoped<PositionEvaluationScheduleStore>();
            await using var provider = services.BuildServiceProvider();
            var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();
            using var slowWorker = new PositionEvaluationScheduleWorker(
                scopeFactory, Options.Create(new PositionEvaluationScheduleOptions()), new OffsetTimeProvider(-12),
                NullLogger<PositionEvaluationScheduleWorker>.Instance);
            using var fastWorker = new PositionEvaluationScheduleWorker(
                scopeFactory, Options.Create(new PositionEvaluationScheduleOptions()), new OffsetTimeProvider(12),
                NullLogger<PositionEvaluationScheduleWorker>.Instance);
            await slowWorker.SweepAsync(default);
            await fastWorker.SweepAsync(default);

            var row = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(0, row.NextCheckAt.Ticks % 10);
            Assert.Null(row.LeaseToken);
            Assert.Null(row.LastCheckedAt);
        });
    }

    [Fact]
    public async Task Early_and_reserve_claims_share_lease_and_keep_reserve_after_early_failure()
    {
        await WithDatabaseAsync(async (options, db) =>
        {
            await db.Database.MigrateAsync();
            var account = AddAccount(db, UserId.New());
            var planned = AddPosition(db, account, 1);
            var eligibleEarly = AddPosition(db, account, 2);
            await db.SaveChangesAsync();
            var clock = new TestClock(T0);
            var store = new PositionEvaluationScheduleStore(db, clock);
            await store.DiscoverAsync(null, 10, Interval, default);
            await db.PositionEvaluationSchedules.Where(row => row.PositionId == planned)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.NextCheckAt, T0));
            db.PositionEvaluationSignals.Add(new PositionEvaluationSignalEntity
            {
                PositionId = eligibleEarly,
                LifecycleSeen = 1,
                LifecycleRequestedAt = T0,
            });
            await db.SaveChangesAsync();

            var scheduled = Assert.IsType<PositionEvaluationLease>(await store.ClaimAsync(LeaseDuration, default));
            Assert.Equal(planned, scheduled.PositionId.Value);
            var early = Assert.IsType<PositionEvaluationLease>(await store.ClaimAsync(LeaseDuration, default, early: true));
            Assert.Equal(eligibleEarly, early.PositionId.Value);
            await using var other = new TradeSystemDbContext(options);
            Assert.Null(await new PositionEvaluationScheduleStore(other, clock).ClaimAsync(LeaseDuration, default, early: true));

            Assert.True(await store.FinishAsync(early, Interval, excluded: false, default));
            var row = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(r => r.PositionId == eligibleEarly);
            Assert.Equal(T0 + Interval, row.NextCheckAt);
            Assert.Equal(T0, row.LastCheckedAt);
            Assert.Null(row.LastSucceededAt);
            Assert.Null(row.LeaseToken);
        });
    }

    private async Task WithDatabaseAsync(Func<DbContextOptions<TradeSystemDbContext>, TradeSystemDbContext, Task> action)
    {
        var name = $"schedule_{Guid.NewGuid():N}";
        await fixture.CreateDatabaseAsync(name);
        try
        {
            var options = new DbContextOptionsBuilder<TradeSystemDbContext>()
                .UseNpgsql(fixture.BuildDatabaseConnectionString(name)).Options;
            await using var context = new TradeSystemDbContext(options);
            await action(options, context);
        }
        finally
        {
            await fixture.DropDatabaseAsync(name);
        }
    }

    private static Guid AddAccount(
        TradeSystemDbContext db, UserId userId,
        ExchangeAccountConnectionStatus status = ExchangeAccountConnectionStatus.Connected)
    {
        var id = Guid.NewGuid();
        db.ExchangeAccounts.Add(new ExchangeAccountEntity
        {
            Id = id,
            UserId = userId.Value,
            ExchangeId = ExchangeId.Bybit,
            ProviderAccountId = id.ToString(),
            DisplayName = "Проверка расписания",
            ConnectionStatus = status,
        });
        return id;
    }

    private static Guid AddPosition(
        TradeSystemDbContext db, Guid account, int key, MarketCategory category = MarketCategory.Linear,
        PositionTrackingState state = PositionTrackingState.Active)
    {
        var id = new Guid(key, 0, 0, new byte[8]);
        db.Positions.Add(new PositionEntity
        {
            Id = id,
            ExchangeAccountId = account,
            InstrumentId = $"POSITION{key}USD",
            PositionSide = PositionSide.Long,
            MarketCategory = category,
            SettlementAsset = "USD",
            Size = 1m,
            FirstDetectedAt = T0,
            LastObservedAt = T0,
            ClosedAt = state == PositionTrackingState.Closed ? T0 : null,
            TrackingState = state,
        });
        return id;
    }

    private sealed class OffsetTimeProvider(int hours) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddHours(hours);
    }

    private sealed class TestClock(DateTimeOffset now) : PositionEvaluationScheduleClock
    {
        internal DateTimeOffset Now { get; set; } = now;

        internal override Task<DateTimeOffset> GetUtcNowAsync(
            NpgsqlTransaction transaction, CancellationToken cancellationToken) => Task.FromResult(Now);
    }
}
