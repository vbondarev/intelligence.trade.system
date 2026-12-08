using System.Collections.Concurrent;
using System.Data.Common;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Recommendations;
using Intelligence.TradeSystem.Infrastructure;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests
{
    private static readonly TimeSpan RegressionInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DatabaseClockTick = TimeSpan.FromTicks(10);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task Scheduled_evaluation_uses_the_same_due_time_with_early_or_late_recommendation(bool early) =>
        WithScheduleRegressionAsync(async run =>
        {
            await using (var scope = run.ScopeFactory.CreateAsyncScope())
            {
                var evaluation = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
                var manual = await evaluation.EvaluateAsync(UserId.FromGuid(userId), run.Position.Id);
                Assert.Equal(PositionEvaluationOutcome.Succeeded, manual.Outcome);
            }

            var recommendation = await run.Db.Recommendations.AsNoTracking().SingleAsync();
            run.Clock.Set(recommendation.CreatedAt);
            await run.Worker.SweepAsync(default);
            var positionId = run.Position.Id.Value;
            var schedule = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(recommendation.CreatedAt + RegressionInterval, schedule.NextCheckAt);
            Assert.Null(schedule.LastCheckedAt);
            Assert.Null(schedule.LastSucceededAt);

            var recommendationDue = early ? recommendation.CreatedAt.AddSeconds(1) : recommendation.ValidUntil;
            Assert.True(early ? recommendationDue < schedule.NextCheckAt : recommendationDue > schedule.NextCheckAt);
            Assert.Equal(1, await run.Db.Recommendations.Where(row => row.Id == recommendation.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, recommendationDue)));

            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var marketCalls = run.Market.Calls;
            if (early)
            {
                run.Clock.Set(recommendationDue);
                await run.Worker.SweepAsync(default);
                Assert.Equal(marketCalls, run.Market.Calls);
                AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            }

            run.Clock.Set(schedule.NextCheckAt - DatabaseClockTick);
            await run.Worker.SweepAsync(default);
            Assert.Equal(marketCalls, run.Market.Calls);
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            Assert.Equal(recommendationDue, await run.Db.Recommendations.AsNoTracking()
                .Where(row => row.Id == recommendation.Id).Select(row => row.NextEvaluationAt).SingleAsync());

            run.Clock.Set(schedule.NextCheckAt);
            await run.Worker.SweepAsync(default);
            Assert.Equal(marketCalls + 1, run.Market.Calls);
            await AssertScheduledSuccessAsync(run.Db, positionId, schedule.NextCheckAt, before);
        });

    [Theory]
    [InlineData(PositionTrackingState.Stale)]
    [InlineData(PositionTrackingState.Unknown)]
    public Task Scheduled_evaluation_resumes_at_first_due_time_after_tracking_becomes_active(PositionTrackingState state) =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var calls = run.Market.Calls;
            var position = run.Db.Positions.Where(row => row.Id == positionId);
            Assert.Equal(1, await position.ExecuteUpdateAsync(update => update.SetProperty(row => row.TrackingState, state)));

            var due = previous.NextCheckAt;
            run.Clock.Set(due);
            await run.Worker.SweepAsync(default);
            var deferred = await AssertCheckedWithoutSuccessAsync(run.Db, positionId, previous, due, before);
            Assert.Equal(calls, run.Market.Calls);

            Assert.Equal(1, await position.ExecuteUpdateAsync(
                update => update.SetProperty(row => row.TrackingState, PositionTrackingState.Active)));
            Assert.Equal(1, await run.Db.PortfolioPositionStates.Where(row => row.PositionId == positionId)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.TrackingState, PositionTrackingState.Active)));
            await run.Worker.SweepAsync(default);
            Assert.Equal(calls, run.Market.Calls);

            run.Clock.Set(deferred.NextCheckAt - DatabaseClockTick);
            await run.Worker.SweepAsync(default);
            Assert.Equal(calls, run.Market.Calls);
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));

            run.Clock.Set(deferred.NextCheckAt);
            await run.Worker.SweepAsync(default);
            Assert.Equal(calls + 1, run.Market.Calls);
            await AssertScheduledSuccessAsync(run.Db, positionId, deferred.NextCheckAt, before);
        });

    [Fact]
    public Task Worker_records_inconsistent_portfolio_and_retries_at_the_next_due_time() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var calls = run.Market.Calls;
            var portfolioPosition = run.Db.PortfolioPositionStates.Where(row => row.PositionId == positionId);
            Assert.Equal(1, await portfolioPosition.ExecuteUpdateAsync(update => update.SetProperty(row => row.Size, 2m)));

            run.Clock.Set(previous.NextCheckAt);
            await run.Worker.SweepAsync(default);
            Assert.Contains(run.Log.Messages, message => message.Contains(
                "PortfolioInconsistent", StringComparison.Ordinal));
            var diagnostic = Assert.Single(run.Log.Attempts, item => Equals(item["Outcome"], "not_evaluable"));
            Assert.Equal(PositionEvaluationNotEvaluableReason.PortfolioInconsistent, diagnostic["NotEvaluableReason"]);
            Assert.Equal(calls, run.Market.Calls);
            var retry = await AssertCheckedWithoutSuccessAsync(run.Db, positionId, previous, previous.NextCheckAt, before);

            Assert.Equal(1, await portfolioPosition.ExecuteUpdateAsync(update => update.SetProperty(row => row.Size, 1m)));
            await AssertWorkerRetryAsync(run, retry.NextCheckAt, before);
        });

    [Fact]
    public Task Worker_records_version_conflict_and_retries_at_the_next_due_time() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var enterMarket = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resumeMarket = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run.Market.BeforeSnapshot = async token =>
            {
                enterMarket.TrySetResult();
                await resumeMarket.Task.WaitAsync(token);
            };

            run.Clock.Set(previous.NextCheckAt);
            var attempt = run.Worker.SweepAsync(default);
            try
            {
                await enterMarket.Task.WaitAsync(SignalRTimeout);
                await using var mutation = new TradeSystemDbContext(run.DbOptions);
                Assert.Equal(1, await mutation.Positions.Where(row => row.Id == positionId)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.Version, row => row.Version + 1)));
            }
            finally
            {
                resumeMarket.TrySetResult();
                await attempt.WaitAsync(SignalRTimeout);
            }

            Assert.Contains(run.Log.Messages, message => message.Contains("ConcurrencyConflict", StringComparison.Ordinal));
            Assert.Single(run.Log.Attempts, item => Equals(item["Outcome"], "concurrency_conflict"));
            var retry = await AssertCheckedWithoutSuccessAsync(run.Db, positionId, previous, previous.NextCheckAt, before);
            run.Market.BeforeSnapshot = null;
            await AssertWorkerRetryAsync(run, retry.NextCheckAt, before);
        });

    [Fact]
    public Task Failed_schedule_write_does_not_stop_the_sweep_and_the_lease_is_reclaimed_on_expiry() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionA = run.Position.Id.Value;
            var previousA = await EstablishScheduledSuccessAsync(run);
            var beforeA = await ReadEvaluationWritesAsync(run.Db, positionA);
            var positionB = (await SeedScheduledPositionAsync(run.DbOptions, run.InitialTime, secondUserId)).Id.Value;
            await run.Worker.SweepAsync(default);
            await run.Worker.SweepAsync(default);
            var scheduleB = await ReadScheduleAsync(run.Db, positionB);
            Assert.Null(scheduleB.LastCheckedAt);
            Assert.Null(scheduleB.LastSucceededAt);

            // Задаём B более поздний срок, чтобы A гарантированно захватывалось первым.
            Assert.Equal(1, await run.Db.PositionEvaluationSchedules.Where(row => row.PositionId == positionB)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextCheckAt, previousA.NextCheckAt + DatabaseClockTick)));
            var due = previousA.NextCheckAt + DatabaseClockTick;
            var beforeB = await ReadEvaluationWritesAsync(run.Db, positionB);
            await InstallFailureCompletionTriggerAsync(run.Db, positionA);

            run.Market.BeforeSnapshot = _ =>
            {
                run.Market.BeforeSnapshot = null;
                throw new MarketDataUnavailableException("Тестовая недоступность рынка.");
            };

            run.Clock.Set(due);
            using (var worker = run.CreateWorker(maxChecks: 2))
                await worker.SweepAsync(default);

            Assert.Contains(run.Log.Messages, message => message.Contains("Schedule completion write failed", StringComparison.Ordinal));
            var diagnostic = Assert.Single(run.Log.Attempts, item => Equals(item["Phase"], "finish"));
            Assert.Equal("technical_error", diagnostic["Outcome"]);
            Assert.Equal("market_unavailable", diagnostic["EvaluationOutcome"]);
            var retained = await ReadScheduleAsync(run.Db, positionA);
            Assert.Equal(previousA.LastCheckedAt, retained.LastCheckedAt);
            Assert.Equal(previousA.LastSucceededAt, retained.LastSucceededAt);
            Assert.Equal(previousA.NextCheckAt, retained.NextCheckAt);
            Assert.NotNull(retained.LeaseToken);
            Assert.Equal(due + TimeSpan.FromSeconds(10), retained.LeaseUntil);
            AssertSameWrites(beforeA, await ReadEvaluationWritesAsync(run.Db, positionA));
            await AssertScheduledSuccessAsync(run.Db, positionB, due, beforeB);

            await run.Db.Database.ExecuteSqlRawAsync(
                "DROP TRIGGER fail_schedule_completion ON position_evaluation_schedules");
            using var restarted = run.CreateWorker();
            var expires = retained.LeaseUntil!.Value;
            var calls = run.Market.Calls;
            run.Clock.Set(expires - DatabaseClockTick);
            await restarted.SweepAsync(default);
            Assert.Equal(calls, run.Market.Calls);
            Assert.Equal(retained.LeaseToken, (await ReadScheduleAsync(run.Db, positionA)).LeaseToken);

            run.Clock.Set(expires);
            await restarted.SweepAsync(default);
            Assert.Equal(calls + 1, run.Market.Calls);
            await AssertScheduledSuccessAsync(run.Db, positionA, expires, beforeA);
        });

    [Fact]
    public Task Lost_commit_acknowledgement_preserves_success_and_does_not_duplicate_evaluation_after_restart()
    {
        var acknowledgement = new CommitAcknowledgementFault();
        return WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            await run.Worker.SweepAsync(default);
            var schedule = await ReadScheduleAsync(run.Db, positionId);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);

            run.Clock.Set(schedule.NextCheckAt);
            await run.Worker.SweepAsync(default);
            Assert.Equal(1, acknowledgement.Throws);
            var diagnostic = Assert.Single(run.Log.Attempts);
            Assert.Equal("commit_unconfirmed", diagnostic["Outcome"]);
            Assert.Equal("evaluation", diagnostic["Phase"]);
            Assert.Equal("lease_lost", diagnostic["FinishOutcome"]);
            Assert.DoesNotContain(run.Log.Messages, message => message.Contains(
                CommitAcknowledgementFault.PrivateMessage, StringComparison.Ordinal));
            await AssertScheduledSuccessAsync(run.Db, positionId, schedule.NextCheckAt, before);

            var committed = await ReadEvaluationWritesAsync(run.Db, positionId);
            var completed = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(Assert.Single(committed.Assessments), Assert.Single(committed.Recommendations).AssessmentId);
            using var restarted = run.CreateWorker();
            var calls = run.Market.Calls;
            run.Clock.Set(completed.NextCheckAt - DatabaseClockTick);
            await restarted.SweepAsync(default);
            Assert.Equal(calls, run.Market.Calls);
            AssertSameWrites(committed, await ReadEvaluationWritesAsync(run.Db, positionId));
            var afterRestart = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(completed.LastCheckedAt, afterRestart.LastCheckedAt);
            Assert.Equal(completed.LastSucceededAt, afterRestart.LastSucceededAt);
            Assert.Equal(completed.NextCheckAt, afterRestart.NextCheckAt);
            Assert.Null(afterRestart.LeaseToken);
        }, acknowledgement);
    }

    private Task WithScheduleRegressionAsync(
        Func<ScheduleRegression, Task> scenario,
        CommitAcknowledgementFault? acknowledgement = null,
        bool earlyTriggers = false,
        Action<IServiceCollection>? configure = null) =>
        Fixture.WithIsolatedBusinessDatabaseAsync(async connectionString =>
        {
            var now = TimestampCanonicalizer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
            var options = new DbContextOptionsBuilder<TradeSystemDbContext>().UseNpgsql(connectionString).Options;
            var position = await SeedScheduledPositionAsync(options, now, completePortfolio: earlyTriggers);
            var clock = new ControlledScheduleClock(now);
            var elapsedTime = new ScheduleElapsedTimeProvider();
            var market = new ScheduleMarketProbe();
            var log = new ScheduleRegressionLogger();
            using var root = new AuthenticationIntegrationFixture.ApiWebApplicationFactory(identityFactory, connectionString);
            using var host = root.WithWebHostBuilder(builder => builder
                .UseSetting("ApplicationEventOutboxDispatcher:Enabled", "false")
                .ConfigureTestServices(services =>
            {
                services.AddPositionEvaluationScheduling(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["PositionEvaluationScheduling:Interval"] = "00:00:30",
                        ["PositionEvaluationScheduling:Enabled"] = "false",
                        ["PositionEvaluationScheduling:EarlyTriggersEnabled"] = earlyTriggers ? "true" : "false",
                    }).Build());
                services.Replace(ServiceDescriptor.Singleton<PositionEvaluationScheduleClock>(clock));
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(elapsedTime));
                if (earlyTriggers)
                {
                    services.Replace(ServiceDescriptor.Singleton(new PositionEvaluationPolicySettings(
                        PositionAssessmentRules.Default, new PortfolioRiskPolicySettings(20m, 200m, 100m))));
                }
                services.RemoveAll<IMarketSnapshotService>();
                services.AddScoped<IMarketSnapshotService>(_ => new ScheduleTestMarket(now, market.ObserveAsync,
                    market.ConfigureSnapshot));

                if (acknowledgement is not null)
                {
                    services.ConfigureDbContext<TradeSystemDbContext>(options => options.AddInterceptors(acknowledgement));
                    services.Replace(ServiceDescriptor.Scoped<IPositionEvaluationTransaction>(provider =>
                        new InterceptedEvaluationTransaction(
                            new PositionEvaluationTransaction(provider.GetRequiredService<TradeSystemDbContext>()),
                            acknowledgement)));
                }

                configure?.Invoke(services);
            }));

            await using var db = new TradeSystemDbContext(options);
            var scopeFactory = host.Services.GetRequiredService<IServiceScopeFactory>();
            using var worker = CreateRegressionWorker(scopeFactory, log, maxChecks: 1, earlyTriggers, elapsedTime);
            await scenario(new ScheduleRegression(db, options, scopeFactory, position, now, clock, elapsedTime, market, log,
                worker, earlyTriggers));
        });

    private static async Task<PositionEvaluationScheduleEntity> EstablishScheduledSuccessAsync(ScheduleRegression run)
    {
        var positionId = run.Position.Id.Value;
        await run.Worker.SweepAsync(default);
        var schedule = await ReadScheduleAsync(run.Db, positionId);
        var before = await ReadEvaluationWritesAsync(run.Db, positionId);
        run.Clock.Set(schedule.NextCheckAt);
        await run.Worker.SweepAsync(default);
        Assert.Contains(run.Log.Attempts, attempt => Equals(attempt["Outcome"], "succeeded"));
        await AssertScheduledSuccessAsync(run.Db, positionId, schedule.NextCheckAt, before);
        return await ReadScheduleAsync(run.Db, positionId);
    }

    private static async Task AssertWorkerRetryAsync(ScheduleRegression run, DateTimeOffset due, EvaluationWrites before)
    {
        var calls = run.Market.Calls;
        var positionId = run.Position.Id.Value;
        run.Clock.Set(due - DatabaseClockTick);
        await run.Worker.SweepAsync(default);
        Assert.Equal(calls, run.Market.Calls);
        AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));

        run.Clock.Set(due);
        await run.Worker.SweepAsync(default);
        Assert.Equal(calls + 1, run.Market.Calls);
        await AssertScheduledSuccessAsync(run.Db, positionId, due, before);
    }

    private static async Task<PositionEvaluationScheduleEntity> AssertCheckedWithoutSuccessAsync(
        TradeSystemDbContext db, Guid positionId, PositionEvaluationScheduleEntity previous,
        DateTimeOffset checkedAt, EvaluationWrites before)
    {
        var actual = await ReadScheduleAsync(db, positionId);
        Assert.Equal(checkedAt, actual.LastCheckedAt);
        Assert.Equal(checkedAt + RegressionInterval, actual.NextCheckAt);
        Assert.Equal(previous.LastSucceededAt, actual.LastSucceededAt);
        Assert.Null(actual.LeaseToken);
        Assert.Null(actual.LeaseUntil);
        AssertSameWrites(before, await ReadEvaluationWritesAsync(db, positionId));
        return actual;
    }

    private static async Task AssertScheduledSuccessAsync(
        TradeSystemDbContext db, Guid positionId, DateTimeOffset completedAt, EvaluationWrites before)
    {
        var schedule = await ReadScheduleAsync(db, positionId);
        Assert.Equal(completedAt, schedule.LastCheckedAt);
        Assert.Equal(completedAt, schedule.LastSucceededAt);
        Assert.Equal(completedAt + RegressionInterval, schedule.NextCheckAt);
        Assert.Null(schedule.LeaseToken);
        Assert.Null(schedule.LeaseUntil);

        var after = await ReadEvaluationWritesAsync(db, positionId);
        Assert.Single(after.Assessments.Except(before.Assessments));
        Assert.Empty(before.Assessments.Except(after.Assessments));
        Assert.Single(after.Events.Except(before.Events));
        Assert.Empty(before.Events.Except(after.Events));
    }

    private static void AssertSameWrites(EvaluationWrites expected, EvaluationWrites actual)
    {
        Assert.Equal(expected.Assessments, actual.Assessments);
        Assert.Equal(expected.Recommendations, actual.Recommendations);
        Assert.Equal(expected.Events, actual.Events);
        Assert.Equal(expected.Comparisons, actual.Comparisons);
        Assert.Equal(expected.MonitoringRecords, actual.MonitoringRecords);
    }

    private static Task<PositionEvaluationScheduleEntity> ReadScheduleAsync(TradeSystemDbContext db, Guid positionId) =>
        db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(row => row.PositionId == positionId);

    private static async Task<EvaluationWrites> ReadEvaluationWritesAsync(TradeSystemDbContext db, Guid positionId)
    {
        var assessments = await db.PositionAssessments.Where(row => row.PositionId == positionId)
            .OrderBy(row => row.Id).Select(row => row.Id).ToArrayAsync();
        var recommendations = await db.Recommendations.Where(row => row.PositionId == positionId)
            .OrderBy(row => row.Id)
            .Select(row => new RecommendationWrite(row.Id, row.AssessmentId, row.Status, row.Version))
            .ToArrayAsync();
        var comparisons = await db.Set<PositionAssessmentComparisonEntity>().AsNoTracking()
            .Where(row => row.PositionId == positionId).OrderBy(row => row.AssessmentId)
            .Select(row => new ComparisonWrite(row.AssessmentId, row.MonitoringOccurredAt)).ToArrayAsync();
        var events = await db.OutboxMessages.AsNoTracking()
            .Where(row => row.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
            .OrderBy(row => row.EventId).ToArrayAsync();
        var monitoring = await db.OutboxMessages.AsNoTracking()
            .Where(row => row.EventType == ApplicationEventTypes.PositionMonitoringRecorded)
            .OrderBy(row => row.EventId).ToArrayAsync();
        return new EvaluationWrites(assessments, recommendations, events
            .Select(row => (PositionEvaluationUpdatedEventV1)ApplicationEventSerializer.Deserialize(
                row.EventType, row.SchemaVersion, row.Payload))
            .Where(message => message.PositionId == positionId)
            .Select(message => message.EventId).ToArray(), comparisons, monitoring
            .Select(row => (PositionMonitoringRecordedEventV1)ApplicationEventSerializer.Deserialize(
                row.EventType, row.SchemaVersion, row.Payload))
            .Where(message => message.PositionId == positionId)
            .Select(message => message.EventId).ToArray());
    }

    private static async Task InstallFailureCompletionTriggerAsync(TradeSystemDbContext db, Guid positionId)
    {
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE test_failure_schedule (position_id uuid PRIMARY KEY)");
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO test_failure_schedule (position_id) VALUES ({positionId})");
        await db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION reject_failed_schedule_completion() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF OLD.lease_token IS NOT NULL AND NEW.lease_token IS NULL
                    AND NEW.last_checked_at IS DISTINCT FROM OLD.last_checked_at
                    AND NEW.last_succeeded_at IS NOT DISTINCT FROM OLD.last_succeeded_at
                    AND EXISTS (SELECT 1 FROM test_failure_schedule marker WHERE marker.position_id = OLD.position_id)
                THEN
                    RAISE EXCEPTION 'Тестовый сбой записи отказа';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER fail_schedule_completion
                BEFORE UPDATE ON position_evaluation_schedules
                FOR EACH ROW EXECUTE FUNCTION reject_failed_schedule_completion();
            """);
    }

    private sealed record RecommendationWrite(Guid Id, Guid AssessmentId, RecommendationStatus Status, long Version);

    private sealed record ComparisonWrite(Guid AssessmentId, DateTimeOffset? MonitoringOccurredAt);

    private sealed record EvaluationWrites(
        Guid[] Assessments, RecommendationWrite[] Recommendations, Guid[] Events, ComparisonWrite[] Comparisons, Guid[] MonitoringRecords);

    private sealed record ScheduleRegression(
        TradeSystemDbContext Db,
        DbContextOptions<TradeSystemDbContext> DbOptions,
        IServiceScopeFactory ScopeFactory,
        Position Position,
        DateTimeOffset InitialTime,
        ControlledScheduleClock Clock,
        ScheduleElapsedTimeProvider ElapsedTime,
        ScheduleMarketProbe Market,
        ScheduleRegressionLogger Log,
        PositionEvaluationScheduleWorker Worker,
        bool EarlyTriggers)
    {
        public PositionEvaluationScheduleWorker CreateWorker(int maxChecks = 1, TimeSpan? attemptTimeout = null) =>
            CreateRegressionWorker(ScopeFactory, Log, maxChecks, EarlyTriggers, ElapsedTime, attemptTimeout);
    }

    private static PositionEvaluationScheduleWorker CreateRegressionWorker(
        IServiceScopeFactory scopeFactory, ScheduleRegressionLogger log, int maxChecks, bool earlyTriggers = false,
        TimeProvider? elapsedTime = null, TimeSpan? attemptTimeout = null) =>
        new(scopeFactory,
            Options.Create(new PositionEvaluationScheduleOptions
            {
                Interval = RegressionInterval,
                EarlyTriggersEnabled = earlyTriggers,
                MaxChecksPerSweep = maxChecks,
                AttemptTimeout = attemptTimeout ?? TimeSpan.FromSeconds(5),
                LeaseDuration = TimeSpan.FromSeconds(10),
            }),
            elapsedTime ?? TimeProvider.System, log);

    private sealed class ScheduleElapsedTimeProvider : TimeProvider
    {
        private long ticks;

        public TimeSpan AdvancePerRead { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Add(ref ticks, AdvancePerRead.Ticks) - AdvancePerRead.Ticks;

        public void Advance(TimeSpan elapsed) => Interlocked.Add(ref ticks, elapsed.Ticks);
    }

    private sealed class ScheduleMarketProbe
    {
        private int calls;

        public int Calls => Volatile.Read(ref calls);
        public Func<CancellationToken, Task>? BeforeSnapshot { get; set; }

        public Func<MarketSnapshot, MarketSnapshot>? Transform { get; set; }

        public MarketSnapshot ConfigureSnapshot(MarketSnapshot snapshot) => Transform?.Invoke(snapshot) ?? snapshot;

        public Task ObserveAsync(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            return BeforeSnapshot?.Invoke(token) ?? Task.CompletedTask;
        }
    }

    private sealed class ScheduleRegressionLogger : ILogger<PositionEvaluationScheduleWorker>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ConcurrentQueue<IReadOnlyDictionary<string, object?>> Attempts { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (logLevel == LogLevel.Information &&
                state is IReadOnlyList<KeyValuePair<string, object?>> properties &&
                properties.Any(property => property.Key == "ClaimKind"))
            {
                Attempts.Enqueue(properties.ToDictionary());
            }
        }
    }

    private sealed class CommitAcknowledgementFault(bool beforeCommit = false) : DbTransactionInterceptor
    {
        private readonly AsyncLocal<bool> evaluationCommit = new();
        private int throws;

        public const string PrivateMessage = "test-only sensitive payload in commit acknowledgement";

        public int Throws => Volatile.Read(ref throws);

        public async Task ObserveEvaluationAsync(Func<Task> evaluation)
        {
            evaluationCommit.Value = true;
            try
            {
                await evaluation();
            }
            finally
            {
                evaluationCommit.Value = false;
            }
        }

        public override Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (!beforeCommit)
                ThrowOnce();

            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction, TransactionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (beforeCommit)
                ThrowOnce();

            return ValueTask.FromResult(result);
        }

        private void ThrowOnce()
        {
            if (evaluationCommit.Value && Interlocked.CompareExchange(ref throws, 1, 0) == 0)
                throw new IOException(PrivateMessage);
        }
    }

    private sealed class InterceptedEvaluationTransaction(
        IPositionEvaluationTransaction inner, CommitAcknowledgementFault fault) : IPositionEvaluationTransaction
    {
        public Task ExecuteAsync(
            UserId userId, PositionId positionId, Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default, bool classifyCommitFailure = false) =>
            fault.ObserveEvaluationAsync(() => inner.ExecuteAsync(userId, positionId, operation, cancellationToken,
                classifyCommitFailure));
    }
}
