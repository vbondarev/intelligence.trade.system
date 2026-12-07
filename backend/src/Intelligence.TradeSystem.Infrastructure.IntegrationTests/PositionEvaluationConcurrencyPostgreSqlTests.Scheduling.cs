using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

public sealed partial class PositionEvaluationConcurrencyPostgreSqlTests
{
    [Fact]
    public async Task Scheduled_and_manual_evaluations_share_locks_and_only_scheduled_success_updates_schedule()
    {
        var (user, positionId, lease) = await PrepareScheduledEvaluationAsync();
        await using var context = fixture.CreateContext();
        using var barrier = new Barrier(2);
        var clock = new FixedScheduleClock(T0.AddMinutes(3));
        var scheduled = CreateEvaluationService(context, T0.AddMinutes(3), ctx =>
            new CoordinatedPositionEvaluationTransaction(new PositionEvaluationTransaction(ctx), barrier));
        var commit = new PositionEvaluationScheduleStore(context, clock).Bind(lease, TimeSpan.FromMinutes(5));
        var automatic = Task.Run(() => scheduled.EvaluateScheduledAsync(user, positionId, commit));
        var manual = RunEvaluationAsync(user, positionId, barrier);

        await Task.WhenAll(automatic, manual).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(ScheduledPositionEvaluationOutcome.Succeeded, (await automatic).Outcome);
        Assert.Equal(PositionEvaluationOutcome.Succeeded, (await manual).Outcome);

        var row = await context.PositionEvaluationSchedules.AsNoTracking().SingleAsync(s => s.PositionId == positionId.Value);
        Assert.Equal(T0.AddMinutes(3), row.LastSucceededAt);
        Assert.Equal(T0.AddMinutes(8), row.NextCheckAt);
        Assert.Null(row.LeaseToken);
        var assessments = await context.PositionAssessments.AsNoTracking().Where(a => a.PositionId == positionId.Value)
            .OrderBy(a => a.WriteOrder).Select(a => a.Id).ToArrayAsync();
        Assert.Equal(2, assessments.Length);
        var comparisons = await context.Set<PositionAssessmentComparisonEntity>().AsNoTracking()
            .Where(comparison => comparison.PositionId == positionId.Value).ToArrayAsync();
        Assert.Null(Assert.Single(comparisons, row => row.AssessmentId == assessments[0]).PreviousAssessmentId);
        Assert.Equal(assessments[0], Assert.Single(comparisons, row => row.AssessmentId == assessments[1]).PreviousAssessmentId);
        var events = await context.OutboxMessages.Where(message => message.EventType == ApplicationEventTypes.PositionEvaluationUpdated).ToArrayAsync();
        Assert.Equal(2, events.Count(message => BelongsToUser(message, user)));
    }

    [Fact]
    public async Task Schedule_completion_failure_rolls_back_business_writes_and_allows_recording_the_failure()
    {
        var (user, positionId, lease) = await PrepareScheduledEvaluationAsync();
        var clock = new FixedScheduleClock(T0.AddMinutes(3));
        var interval = TimeSpan.FromMinutes(5);
        await using (var context = fixture.CreateContext())
        {
            var store = new PositionEvaluationScheduleStore(context, clock);
            var service = CreateEvaluationService(context, T0.AddMinutes(3), ctx => new PositionEvaluationTransaction(ctx));
            var commit = new FaultingScheduleCommit(store.Bind(lease, interval), async token =>
                Assert.True(await context.Set<PositionAssessmentComparisonEntity>()
                    .AnyAsync(comparison => comparison.PositionId == positionId.Value, token)));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.EvaluateScheduledAsync(user, positionId, commit));
        }

        await using var verification = fixture.CreateContext();
        Assert.False(await verification.PositionAssessments.AnyAsync(a => a.PositionId == positionId.Value));
        Assert.False(await verification.Recommendations.AnyAsync(r => r.PositionId == positionId.Value));
        Assert.False(await verification.Set<PositionAssessmentComparisonEntity>()
            .AnyAsync(comparison => comparison.PositionId == positionId.Value));
        Assert.False(await verification.RecommendationStabilityStates.AnyAsync(r => r.PositionId == positionId.Value));
        var events = await verification.OutboxMessages.AsNoTracking().ToArrayAsync();
        Assert.DoesNotContain(events, message => BelongsToUser(message, user));

        var fallback = new PositionEvaluationScheduleStore(verification, clock);
        Assert.True(await fallback.FinishAsync(lease, interval, false, default));
        var state = await verification.PositionEvaluationSchedules.AsNoTracking().SingleAsync(s => s.PositionId == positionId.Value);
        Assert.Equal(T0.AddMinutes(3), state.LastCheckedAt);
        Assert.Equal(T0.AddMinutes(8), state.NextCheckAt);
        Assert.Null(state.LastSucceededAt);
        Assert.Null(state.LeaseToken);
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("disabled")]
    [InlineData("new-lease")]
    public async Task Scheduled_evaluation_revalidates_position_account_and_lease_after_loading_inputs(string mutation)
    {
        var (user, positionId, lease) = await PrepareScheduledEvaluationAsync();
        var gate = new BlockingPositionEvaluationCoordinator();
        var clock = new FixedScheduleClock(T0.AddMinutes(3));
        await using var context = fixture.CreateContext();
        var service = CreateEvaluationService(context, T0.AddMinutes(3), ctx =>
            new BlockingPositionEvaluationTransaction(new PositionEvaluationTransaction(ctx), gate));
        var store = new PositionEvaluationScheduleStore(context, clock);
        var attempt = service.EvaluateScheduledAsync(user, positionId, store.Bind(lease, TimeSpan.FromMinutes(5)));
        try
        {
            await gate.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await using var mutationContext = fixture.CreateContext();
            var positions = new PositionRepository(mutationContext);
            var position = await positions.GetByIdAsync(user, positionId);
            Assert.NotNull(position);
            switch (mutation)
            {
                case "closed":
                    position.Value.Close(T0.AddMinutes(3));
                    await positions.SaveAsync(user, position.Value, position.Version);
                    break;
                case "disabled":
                    var accountId = position.Value.ExchangePositionKey.ExchangeAccountId.Value;
                    await mutationContext.ExchangeAccounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(
                        update => update.SetProperty(a => a.ConnectionStatus, ExchangeAccountConnectionStatus.Disabled));
                    break;
                case "new-lease":
                    await mutationContext.PositionEvaluationSchedules.Where(s => s.PositionId == positionId.Value)
                        .ExecuteUpdateAsync(update => update.SetProperty(s => s.LeaseToken, Guid.NewGuid()));
                    break;
            }
        }
        finally
        {
            gate.Continue.TrySetResult(null);
        }

        var outcome = await attempt.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ScheduledPositionEvaluationOutcome.Failed, outcome.Outcome);
        Assert.Equal(mutation == "new-lease" ? ScheduledPositionEvaluationFailure.LeaseLost
            : ScheduledPositionEvaluationFailure.ConcurrencyConflict, outcome.Failure);
        Assert.False(await context.PositionAssessments.AnyAsync(a => a.PositionId == positionId.Value));
        Assert.False(await context.Recommendations.AnyAsync(r => r.PositionId == positionId.Value));
        var events = await context.OutboxMessages.AsNoTracking().ToArrayAsync();
        Assert.DoesNotContain(events, message => BelongsToUser(message, user));
        var row = await context.PositionEvaluationSchedules.AsNoTracking().SingleAsync(s => s.PositionId == positionId.Value);
        Assert.Null(row.LastSucceededAt);
        Assert.Null(row.LastCheckedAt);
        Assert.Equal(T0.AddMinutes(2), row.NextCheckAt);
    }

    private async Task<(UserId User, PositionId PositionId, PositionEvaluationLease Lease)> PrepareScheduledEvaluationAsync()
    {
        var user = UserId.New();
        var account = CreateAccount(user);
        var position = CreatePosition(account.Id);
        var token = Guid.NewGuid();
        await using var db = fixture.CreateContext();
        await new ExchangeAccountRepository(db).SaveAsync(user, account, expectedVersion: null);
        await new PositionRepository(db).SaveAsync(user, position, expectedVersion: null);
        var portfolio = PortfolioState.Create(
            account.Id, [position], new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1), TimeSpan.FromMinutes(10), positionsFullyReconciled: true);
        await new PortfolioStateRepository(db).SaveAsync(user, portfolio);
        db.PositionEvaluationSchedules.Add(new PositionEvaluationScheduleEntity
        {
            PositionId = position.Id.Value,
            NextCheckAt = T0.AddMinutes(2),
            LeaseToken = token,
            LeaseUntil = T0.AddMinutes(4),
        });
        await db.SaveChangesAsync();
        return (user, position.Id, new PositionEvaluationLease(user, position.Id, token));
    }

    private sealed class FixedScheduleClock(DateTimeOffset now) : PositionEvaluationScheduleClock
    {
        internal override Task<DateTimeOffset> GetUtcNowAsync(
            NpgsqlTransaction transaction, CancellationToken cancellationToken) => Task.FromResult(now);
    }

    [Fact]
    public async Task Replaying_older_assessment_does_not_touch_recommendation_outbox_or_lease()
    {
        var (user, positionId, lease) = await PrepareScheduledEvaluationAsync();
        var accepted = await RunEvaluationAsync(user, positionId, T0.AddMinutes(3),
            ctx => new PositionEvaluationTransaction(ctx));
        var newest = await RunEvaluationAsync(user, positionId, T0.AddMinutes(4),
            ctx => new PositionEvaluationTransaction(ctx));
        var original = accepted.Snapshot!.Assessment;
        Assert.NotEqual(original.Id, newest.Snapshot!.Assessment.Id);

        await using var db = fixture.CreateContext();
        var beforeOutbox = (await db.OutboxMessages.Where(message =>
            message.EventType == ApplicationEventTypes.PositionEvaluationUpdated).ToArrayAsync())
            .Count(message => BelongsToUser(message, user));
        var beforeRecommendations = await db.Recommendations.AsNoTracking()
            .Where(recommendation => recommendation.PositionId == positionId.Value)
            .OrderBy(recommendation => recommendation.Id)
            .Select(recommendation => new { recommendation.Id, recommendation.Version }).ToArrayAsync();
        var beforeSchedule = await db.PositionEvaluationSchedules.AsNoTracking()
            .SingleAsync(row => row.PositionId == positionId.Value);
        var store = new PositionAssessmentComparisonStore(db, new PositionAssessmentRepository(db));
        var beforeComparison = (await store.GetAsync(user, positionId, original.Id))!;

        var replay = CreateEvaluationService(db, T0.AddMinutes(3),
            ctx => new PositionEvaluationTransaction(ctx), assessmentService: new FixedAssessmentService(original));
        Assert.Equal(ScheduledPositionEvaluationOutcome.Succeeded,
            (await replay.EvaluateScheduledAsync(user, positionId, new UnusedScheduleCommit())).Outcome);

        var conflicting = PositionAssessment.Restore(original.Id, original.InputVersions, original.RuleVersion,
            original.CreatedAt, original.ValidUntil.AddSeconds(1), original.PortfolioRiskDecision,
            original.Result, original.ReasonCodes);
        var alteredReplay = CreateEvaluationService(db, T0.AddMinutes(3),
            ctx => new PositionEvaluationTransaction(ctx), assessmentService: new FixedAssessmentService(conflicting));
        Assert.Equal(ScheduledPositionEvaluationFailure.ConcurrencyConflict,
            (await alteredReplay.EvaluateScheduledAsync(user, positionId, new UnusedScheduleCommit())).Failure);

        Assert.Equal(2, await db.PositionAssessments.CountAsync(row => row.PositionId == positionId.Value));
        Assert.Equal(2, await db.Set<PositionAssessmentComparisonEntity>().CountAsync(row => row.PositionId == positionId.Value));
        Assert.Equal(beforeComparison.PreviousAssessmentId, (await store.GetAsync(user, positionId, original.Id))!.PreviousAssessmentId);
        Assert.Null(await store.GetAsync(UserId.New(), positionId, original.Id));
        Assert.Equal(beforeOutbox, (await db.OutboxMessages.Where(message =>
            message.EventType == ApplicationEventTypes.PositionEvaluationUpdated).ToArrayAsync())
            .Count(message => BelongsToUser(message, user)));
        Assert.Equal(beforeRecommendations, await db.Recommendations.AsNoTracking()
            .Where(recommendation => recommendation.PositionId == positionId.Value)
            .OrderBy(recommendation => recommendation.Id)
            .Select(recommendation => new { recommendation.Id, recommendation.Version }).ToArrayAsync());
        var afterSchedule = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync(row => row.PositionId == positionId.Value);
        Assert.Equal(lease.Token, afterSchedule.LeaseToken);
        Assert.Equal(beforeSchedule.LastSucceededAt, afterSchedule.LastSucceededAt);
        Assert.Equal(beforeSchedule.NextCheckAt, afterSchedule.NextCheckAt);
    }

    private sealed class FixedAssessmentService(PositionAssessment assessment) : IPositionAssessmentService
    {
        public PositionAssessment Assess(PositionAssessmentInput input) => assessment;
    }

    private sealed class UnusedScheduleCommit : IPositionEvaluationScheduleCommit
    {
        public Task<bool> LockOwnedLeaseAsync(UserId userId, PositionId positionId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A replay must not lock the schedule lease.");

        public Task CompleteSuccessAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("A replay must not advance the schedule.");
    }

    private sealed class FaultingScheduleCommit(
        IPositionEvaluationScheduleCommit inner, Func<CancellationToken, Task> assertComparison)
        : IPositionEvaluationScheduleCommit
    {
        public Task<bool> LockOwnedLeaseAsync(UserId userId, PositionId positionId, CancellationToken cancellationToken) =>
            inner.LockOwnedLeaseAsync(userId, positionId, cancellationToken);

        public async Task CompleteSuccessAsync(CancellationToken cancellationToken)
        {
            await assertComparison(cancellationToken);
            await inner.CompleteSuccessAsync(cancellationToken);
            throw new InvalidOperationException("Test fixture");
        }
    }
}
