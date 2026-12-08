using System.Collections.Concurrent;
using System.Data.Common;
using System.Diagnostics.Metrics;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using Xunit;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests
{
    private const string JobMeter = "Intelligence.TradeSystem.Infrastructure.PositionEvaluationScheduling";
    private const string JobMetricPrefix = "position.evaluation.scheduling.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Competing_workers_commit_one_evaluation_and_monitoring_change(bool expireLease) =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var firstObserved = run.InitialTime.AddSeconds(-2);
            var nextObserved = run.InitialTime.AddSeconds(-1);
            run.Market.Transform = snapshot => WithOpenInterest(snapshot, firstObserved, 0m, "neutral");
            var previous = await EstablishScheduledSuccessAsync(run);
            var recommendation = await run.Db.Recommendations.AsNoTracking().SingleAsync();
            await run.Db.Recommendations.Where(row => row.Id == recommendation.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, previous.NextCheckAt));
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            run.Log.Attempts.Clear();

            run.Market.Transform = snapshot => WithOpenInterest(snapshot, nextObserved, -2m, "falling");
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var callsBefore = run.Market.Calls;
            run.Market.BeforeSnapshot = async token =>
            {
                if (run.Market.Calls == callsBefore + 1)
                {
                    entered.TrySetResult();
                    await release.Task.WaitAsync(token);
                }
            };

            run.Clock.Set(previous.NextCheckAt);
            var first = run.Worker.SweepAsync(default);
            var completionTime = previous.NextCheckAt;
            try
            {
                await entered.Task.WaitAsync(SignalRTimeout);
                var lease = await ReadScheduleAsync(run.Db, positionId);
                Assert.NotNull(lease.LeaseUntil);
                if (expireLease)
                {
                    completionTime = lease.LeaseUntil.Value;
                    run.Clock.Set(completionTime);
                }

                using var second = run.CreateWorker();
                await second.SweepAsync(default).WaitAsync(SignalRTimeout);
                if (expireLease)
                    Assert.Equal(completionTime, (await ReadScheduleAsync(run.Db, positionId)).LastSucceededAt);
                else
                    AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            }
            finally
            {
                release.TrySetResult();
                await first.WaitAsync(SignalRTimeout);
            }

            await AssertScheduledSuccessAsync(run.Db, positionId, completionTime, before);
            var after = await ReadEvaluationWritesAsync(run.Db, positionId);
            var assessmentId = Assert.Single(after.Assessments.Except(before.Assessments));
            var comparison = Assert.Single(after.Comparisons.Except(before.Comparisons));
            Assert.Equal(assessmentId, comparison.AssessmentId);
            Assert.NotNull(comparison.MonitoringOccurredAt);
            Assert.Single(after.MonitoringRecords.Except(before.MonitoringRecords));
            Assert.Equal(callsBefore + (expireLease ? 2 : 1), run.Market.Calls);
            Assert.Single(run.Log.Attempts, attempt => Equals(attempt["Outcome"], "succeeded"));
            if (expireLease)
                Assert.Single(run.Log.Attempts, attempt => Equals(attempt["Outcome"], "lease_lost"));
        }, earlyTriggers: true);

    [Fact]
    public Task Deferred_constraint_rejection_is_reported_as_a_known_commit_failure() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            await run.Worker.SweepAsync(default);
            var scheduled = await ReadScheduleAsync(run.Db, positionId);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);

            run.Clock.Set(scheduled.NextCheckAt);
            await run.Worker.SweepAsync(default);

            var attempt = Assert.Single(run.Log.Attempts);
            Assert.Equal("technical_error", attempt["Outcome"]);
            Assert.Equal("evaluation", attempt["Phase"]);
            Assert.DoesNotContain(run.Log.Attempts, item => Equals(item["Outcome"], "commit_unconfirmed"));
            await AssertCheckedWithoutSuccessAsync(run.Db, positionId, scheduled, scheduled.NextCheckAt, before);
        }, configure: services =>
        {
            services.Replace(ServiceDescriptor.Scoped<IPositionEvaluationTransaction>(provider =>
            {
                var context = provider.GetRequiredService<TradeSystemDbContext>();
                return new DeferredConstraintEvaluationTransaction(new PositionEvaluationTransaction(context), context);
            }));
        });

    [Theory]
    [InlineData(PositionTrackingState.Stale)]
    [InlineData(PositionTrackingState.Unknown)]
    public Task Deferred_reserve_attempt_exposes_known_timing_with_early_triggers_enabled(PositionTrackingState state) =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var calls = run.Market.Calls;
            var positions = new PositionRepository(run.Db);
            var owner = UserId.FromGuid(userId);
            var tracked = await positions.GetByIdAsync(owner, run.Position.Id);
            Assert.NotNull(tracked);
            var transitionAt = previous.NextCheckAt.AddSeconds(-1);
            var stamped = state == PositionTrackingState.Stale
                ? tracked.Value.RefreshFreshness(transitionAt, TimeSpan.Zero)
                : tracked.Value.MarkUnknown(transitionAt);
            Assert.NotNull(stamped);
            await positions.SaveAsync(owner, tracked.Value, tracked.Version);

            run.Log.Attempts.Clear();
            using var measurements = new JobMeasurementListener();
            var due = previous.NextCheckAt;
            var checkedAt = due.AddMilliseconds(80);
            run.Clock.Set(checkedAt);
            run.ElapsedTime.AdvancePerRead = TimeSpan.FromMilliseconds(17);
            await run.Worker.SweepAsync(default);
            run.ElapsedTime.AdvancePerRead = TimeSpan.Zero;

            AssertAttemptTiming(run, measurements, "reserve", "deferred", 80, 17);
            Assert.Equal(calls, run.Market.Calls);
            await AssertCheckedWithoutSuccessAsync(run.Db, positionId, previous, checkedAt, before);
        }, earlyTriggers: true);

    [Fact]
    public Task Early_attempt_waits_from_the_applicable_recommendation_instead_of_an_older_portfolio_signal() =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var deadline = previous.NextCheckAt.AddSeconds(-6);
            var signal = await run.Db.PositionEvaluationSignals.SingleAsync(row => row.PositionId == positionId);
            signal.PortfolioRequestedAt = deadline.AddSeconds(-8);
            await run.Db.SaveChangesAsync();
            await run.Db.Recommendations.ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, deadline));

            run.Log.Attempts.Clear();
            using var measurements = new JobMeasurementListener();
            run.Clock.Set(deadline.AddMilliseconds(90));
            run.Market.BeforeSnapshot = _ =>
            {
                run.ElapsedTime.Advance(TimeSpan.FromMilliseconds(23));
                return Task.CompletedTask;
            };
            await run.Worker.SweepAsync(default);

            AssertAttemptTiming(run, measurements, "early", "succeeded", 90, 23);
            Assert.Equal("early", Assert.Single(run.Log.Attempts)["ClaimKind"]);
        }, earlyTriggers: true);

    [Fact]
    public Task Early_claim_that_reaches_the_reserve_uses_the_reserve_due_at_preflight()
    {
        var probe = new ScheduleCommitProbe();
        return WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var reserve = previous.NextCheckAt;
            var deadline = reserve.AddSeconds(-5);
            await run.Db.Recommendations.ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, deadline));
            run.Log.Attempts.Clear();
            probe.AfterCommit = async () =>
            {
                await using var verification = new TradeSystemDbContext(run.DbOptions);
                var schedule = await ReadScheduleAsync(verification, positionId);
                if (schedule.LeaseToken is null)
                    return;

                probe.AfterCommit = null;
                run.Clock.Set(reserve.AddMilliseconds(5));
            };

            using var measurements = new JobMeasurementListener();
            run.Clock.Set(deadline.AddMilliseconds(10));
            run.Market.BeforeSnapshot = _ =>
            {
                run.ElapsedTime.Advance(TimeSpan.FromMilliseconds(11));
                return Task.CompletedTask;
            };
            await run.Worker.SweepAsync(default);

            AssertAttemptTiming(run, measurements, "reserve", "succeeded", 5, 11, "early");
            Assert.Equal(reserve.AddMilliseconds(5), (await ReadScheduleAsync(run.Db, positionId)).LastCheckedAt);
        }, earlyTriggers: true, configure: services => ConfigureCommitProbe(services, probe));
    }

    [Fact]
    public Task Lost_preflight_commit_confirmation_leaves_early_attempt_without_timing_and_preserves_reserve()
    {
        var probe = new ScheduleCommitProbe();
        return WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var deadline = previous.NextCheckAt.AddSeconds(-5);
            var recommendation = await run.Db.Recommendations.AsNoTracking().SingleAsync();
            await run.Db.Recommendations.ExecuteUpdateAsync(update => update.SetProperty(row => row.NextEvaluationAt, deadline));
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var calls = run.Market.Calls;
            run.Log.Attempts.Clear();
            probe.AfterCommit = async () =>
            {
                await using var verification = new TradeSystemDbContext(run.DbOptions);
                var signal = await verification.PositionEvaluationSignals.AsNoTracking()
                    .SingleAsync(row => row.PositionId == positionId);
                if (signal.RecommendationId != recommendation.Id || signal.RecommendationDueAt != deadline)
                    return;

                probe.AfterCommit = null;
                throw new IOException(CommitAcknowledgementFault.PrivateMessage);
            };

            using var measurements = new JobMeasurementListener();
            run.Clock.Set(deadline);
            await run.Worker.SweepAsync(default);

            var diagnostic = Assert.Single(run.Log.Attempts);
            Assert.Equal("commit_unconfirmed", diagnostic["Outcome"]);
            Assert.Equal("preflight", diagnostic["Phase"]);
            Assert.Equal("not_confirmed", diagnostic["Timing"]);
            Assert.Null(diagnostic["WaitMs"]);
            Assert.Null(diagnostic["DurationMs"]);
            Assert.DoesNotContain(measurements.Records, metric =>
                metric.Name == JobMetricPrefix + "wait" || metric.Name == JobMetricPrefix + "duration");
            Assert.Equal(1d, measurements.Read("attempts", "early", "commit_unconfirmed"));
            Assert.Equal(calls, run.Market.Calls);
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            var after = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(previous.NextCheckAt, after.NextCheckAt);
            Assert.Equal(previous.LastSucceededAt, after.LastSucceededAt);
            Assert.Null(after.LeaseToken);

            run.Clock.Set(previous.NextCheckAt);
            await run.Worker.SweepAsync(default);
            await AssertScheduledSuccessAsync(run.Db, positionId, previous.NextCheckAt, before);
        }, earlyTriggers: true, configure: services => ConfigureCommitProbe(services, probe));
    }

    [Theory]
    [InlineData("claim")]
    [InlineData("finish")]
    public Task Lost_claim_or_finish_confirmation_is_attributed_to_the_affected_phase(string phase)
    {
        var probe = new ScheduleCommitProbe();
        return WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var due = previous.NextCheckAt;
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            run.Log.Attempts.Clear();
            if (phase == "finish")
                run.Market.BeforeSnapshot = _ => throw new MarketDataUnavailableException(CommitAcknowledgementFault.PrivateMessage);
            probe.AfterCommit = async () =>
            {
                await using var verification = new TradeSystemDbContext(run.DbOptions);
                var schedule = await ReadScheduleAsync(verification, positionId);
                var reached = phase == "claim" ? schedule.LeaseToken.HasValue : schedule.LastCheckedAt == due;
                if (!reached)
                    return;

                probe.AfterCommit = null;
                throw new IOException(CommitAcknowledgementFault.PrivateMessage);
            };

            using var measurements = new JobMeasurementListener();
            run.Clock.Set(due);
            await run.Worker.SweepAsync(default);

            var failure = Assert.Single(measurements.Records, metric => metric.Name == JobMetricPrefix + "failures");
            Assert.Equal(phase, failure.Tags["phase"]);
            Assert.Equal("commit_unconfirmed", failure.Tags["reason"]);
            Assert.DoesNotContain(run.Log.Messages, message => message.Contains(
                CommitAcknowledgementFault.PrivateMessage, StringComparison.Ordinal));
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            var schedule = await ReadScheduleAsync(run.Db, positionId);
            Assert.Equal(previous.LastSucceededAt, schedule.LastSucceededAt);
            if (phase == "claim")
            {
                Assert.Empty(run.Log.Attempts);
                Assert.NotNull(schedule.LeaseToken);
                Assert.Equal(due, schedule.NextCheckAt);
            }
            else
            {
                var diagnostic = Assert.Single(run.Log.Attempts);
                Assert.Equal("commit_unconfirmed", diagnostic["Outcome"]);
                Assert.Equal(phase, diagnostic["Phase"]);
                Assert.Equal("market_unavailable", diagnostic["EvaluationOutcome"]);
                Assert.Equal("commit_unconfirmed", diagnostic["FinishOutcome"]);
                Assert.Null(schedule.LeaseToken);
                Assert.Equal(due + RegressionInterval, schedule.NextCheckAt);
            }

            var next = schedule.LeaseUntil ?? schedule.NextCheckAt;
            run.Market.BeforeSnapshot = null;
            run.Clock.Set(next);
            await run.Worker.SweepAsync(default);
            await AssertScheduledSuccessAsync(run.Db, positionId, next, before);
        }, configure: services => ConfigureCommitProbe(services, probe));
    }

    [Fact]
    public Task Scheduling_metrics_are_exported_by_the_api_host_registration()
    {
        var exporter = new ScheduleMetricExporter();
        return WithScheduleRegressionAsync(async run =>
        {
            using var scope = run.ScopeFactory.CreateScope();
            var provider = scope.ServiceProvider.GetRequiredService<MeterProvider>();
            await EstablishScheduledSuccessAsync(run);
            Assert.True(provider.ForceFlush());
            Assert.Contains(JobMetricPrefix + "attempts", exporter.Instruments);
            Assert.Contains(JobMetricPrefix + "wait", exporter.Instruments);
            Assert.Contains(JobMetricPrefix + "duration", exporter.Instruments);
            Assert.Contains(JobMetricPrefix + "processing_duration", exporter.Instruments);
        }, configure: services => services.AddOpenTelemetry().WithMetrics(metrics =>
            metrics.AddReader(new PeriodicExportingMetricReader(exporter))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task Schedule_reports_attempt_timeout_and_host_cancellation_separately(bool cancelHost) =>
        WithScheduleRegressionAsync(async run =>
        {
            var positionId = run.Position.Id.Value;
            var previous = await EstablishScheduledSuccessAsync(run);
            var before = await ReadEvaluationWritesAsync(run.Db, positionId);
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            run.Market.BeforeSnapshot = token =>
            {
                entered.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            };
            run.Log.Attempts.Clear();
            run.Clock.Set(previous.NextCheckAt);
            using var stopping = new CancellationTokenSource(SignalRTimeout);
            using var worker = run.CreateWorker(attemptTimeout: TimeSpan.FromSeconds(cancelHost ? 5 : 2));
            var attempt = worker.SweepAsync(stopping.Token);
            await entered.Task.WaitAsync(SignalRTimeout);

            if (cancelHost)
            {
                await stopping.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt.WaitAsync(SignalRTimeout));
                var retained = await ReadScheduleAsync(run.Db, positionId);
                Assert.NotNull(retained.LeaseToken);
                Assert.Equal(previous.LastCheckedAt, retained.LastCheckedAt);
                AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, positionId));
            }
            else
            {
                await attempt.WaitAsync(SignalRTimeout);
                await AssertCheckedWithoutSuccessAsync(run.Db, positionId, previous, previous.NextCheckAt, before);
            }

            var diagnostic = Assert.Single(run.Log.Attempts);
            Assert.Equal(cancelHost ? "cancelled" : "timeout", diagnostic["Outcome"]);
            Assert.Equal("evaluation", diagnostic["Phase"]);
        });

    [Fact]
    public Task Manual_evaluation_preserves_the_original_commit_exception()
    {
        var acknowledgement = new CommitAcknowledgementFault(beforeCommit: true);
        return WithScheduleRegressionAsync(async run =>
        {
            var before = await ReadEvaluationWritesAsync(run.Db, run.Position.Id.Value);
            await using var scope = run.ScopeFactory.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
            var exception = await Assert.ThrowsAsync<IOException>(
                () => service.EvaluateAsync(UserId.FromGuid(userId), run.Position.Id));
            Assert.Equal(CommitAcknowledgementFault.PrivateMessage, exception.Message);
            Assert.Equal(1, acknowledgement.Throws);
            Assert.Empty(run.Log.Attempts);
            AssertSameWrites(before, await ReadEvaluationWritesAsync(run.Db, run.Position.Id.Value));
        }, acknowledgement);
    }

    private static MarketSnapshot WithOpenInterest(MarketSnapshot snapshot, DateTimeOffset observedAt,
        decimal change, string state) =>
        snapshot with
        {
            CapturedAtUtc = observedAt,
            OrderBook = snapshot.OrderBook with { CapturedAtUtc = observedAt },
            TradeFlow = snapshot.TradeFlow with { WindowEndUtc = observedAt },
            MarketMonitoringEvidence = new PositionMonitoringMarketEvidence(ExchangeId.Bybit, MarketCategory.Linear,
                "BTCUSDT", 1, new(observedAt, change, observedAt.AddHours(-1), 100m, 100m + change, state), null),
        };

    private static void AssertAttemptTiming(ScheduleRegression run, JobMeasurementListener listener,
        string kind, string outcome, double wait, double duration, string? claimKind = null)
    {
        var attempt = Assert.Single(run.Log.Attempts);
        Assert.Equal("confirmed", attempt["Timing"]);
        Assert.Equal(kind, attempt["Kind"]);
        Assert.True(Equals(outcome, attempt["Outcome"]),
            $"Expected {outcome}, actual {attempt["Outcome"]}, phase {attempt["Phase"]}, evaluation {attempt["EvaluationOutcome"]}, finish {attempt["FinishOutcome"]}.{Environment.NewLine}{string.Join(Environment.NewLine, run.Log.Messages)}");
        Assert.Equal(wait, Assert.IsType<double>(attempt["WaitMs"]));
        Assert.Equal(duration, Assert.IsType<double>(attempt["DurationMs"]));
        Assert.Equal(wait, listener.Read("wait", kind, outcome));
        Assert.Equal(duration, listener.Read("duration", kind, outcome));
        Assert.Equal(1d, listener.Read("attempts", claimKind ?? kind, outcome));
        Assert.All(listener.Records, metric => Assert.All(metric.Tags.Keys,
            tag => Assert.True(tag is "kind" or "outcome" or "phase" or "reason")));
    }

    private sealed class JobMeasurementListener : IDisposable
    {
        private readonly MeterListener listener = new();

        public JobMeasurementListener()
        {
            listener.InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Meter.Name == JobMeter)
                    current.EnableMeasurementEvents(instrument);
            };
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Record(instrument, value, tags));
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Record(instrument, value, tags));
            listener.Start();
        }

        public ConcurrentQueue<JobMeasurement> Records { get; } = new();

        public double Read(string name, string kind, string outcome) =>
            Assert.Single(Records, metric => metric.Name == JobMetricPrefix + name &&
                Equals(metric.Tags.GetValueOrDefault("kind"), kind) &&
                Equals(metric.Tags.GetValueOrDefault("outcome"), outcome)).Value;

        public void Dispose() => listener.Dispose();

        private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            Records.Enqueue(new(instrument.Name, value, tags.ToArray().ToDictionary()));
    }

    private sealed record JobMeasurement(string Name, double Value, IReadOnlyDictionary<string, object?> Tags);

    private static void ConfigureCommitProbe(IServiceCollection services, ScheduleCommitProbe probe) =>
        services.ConfigureDbContext<TradeSystemDbContext>(options => options.AddInterceptors(probe));

    private sealed class ScheduleCommitProbe : DbTransactionInterceptor
    {
        public Func<Task>? AfterCommit { get; set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) =>
            AfterCommit?.Invoke() ?? Task.CompletedTask;
    }

    private sealed class ScheduleMetricExporter : BaseExporter<Metric>
    {
        public ConcurrentQueue<string> Instruments { get; } = new();

        public override ExportResult Export(in Batch<Metric> batch)
        {
            foreach (var metric in batch)
            {
                if (metric.MeterName == JobMeter)
                    Instruments.Enqueue(metric.Name);
            }

            return ExportResult.Success;
        }
    }

    private sealed class DeferredConstraintEvaluationTransaction(
        IPositionEvaluationTransaction inner, TradeSystemDbContext context) : IPositionEvaluationTransaction
    {
        public Task ExecuteAsync(UserId userId, PositionId positionId, Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default, bool classifyCommitFailure = false) =>
            inner.ExecuteAsync(userId, positionId, async token =>
            {
                await operation(token);
                var recommendation = await context.Recommendations.Where(row => row.PositionId == positionId.Value)
                    .OrderBy(row => row.Id).Select(row => row.Id).FirstAsync(token);
                var missingSuccessor = Guid.NewGuid();
                Assert.Equal(1, await context.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE recommendations SET superseded_by_recommendation_id = {missingSuccessor} WHERE recommendation_id = {recommendation}",
                    token));
            }, cancellationToken, classifyCommitFailure);
    }
}
