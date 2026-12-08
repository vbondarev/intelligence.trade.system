using Intelligence.TradeSystem.Application.Accounts;
using Intelligence.TradeSystem.Application.Accounts.Access;
using Intelligence.TradeSystem.Application.Accounts.Credentials;
using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Application.Recommendations;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Recommendations;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-B")]
public sealed partial class PositionEvaluationConcurrencyPostgreSqlTests(
    PostgreSqlFixture fixture)
{
    private static readonly DateTimeOffset T0 =
        new(2026, 9, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Concurrent_full_evaluations_for_one_position_complete_without_deadlock()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        using var transactionBoundary = new Barrier(2);
        var first = RunEvaluationAsync(
            userId,
            position.Id,
            transactionBoundary);
        var second = RunEvaluationAsync(
            userId,
            position.Id,
            transactionBoundary);

        var results = await Task
            .WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.All(
            results,
            result => Assert.Equal(PositionEvaluationOutcome.Succeeded, result.Outcome));

        await using var verification = fixture.CreateContext();
        Assert.Equal(
            2,
            await verification.PositionAssessments.CountAsync(
                assessment =>
                    assessment.PositionId == position.Id.Value &&
                    assessment.ExchangeAccountId == account.Id.Value));

        var currentRecommendations = await verification.Recommendations
            .Where(recommendation =>
                recommendation.PositionId == position.Id.Value &&
                (recommendation.Status == RecommendationStatus.Active ||
                 recommendation.Status == RecommendationStatus.Acknowledged))
            .ToArrayAsync();
        Assert.Single(currentRecommendations);
        Assert.Equal(position.Id.Value, currentRecommendations[0].PositionId);

        var stabilityStates = await verification.RecommendationStabilityStates
            .Where(state => state.PositionId == position.Id.Value)
            .ToArrayAsync();
        Assert.InRange(stabilityStates.Length, 0, 1);
        if (stabilityStates is [{ } state])
        {
            Assert.Equal(
                currentRecommendations[0].Id,
                state.BaselineRecommendationId);
            Assert.True(state.ConsecutiveObservations > 0);
        }

        var evaluationEvents = (await verification.OutboxMessages
                .Where(message =>
                    message.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
                .ToArrayAsync())
            .Where(message =>
                message.Payload.Contains(
                    position.Id.Value.ToString(),
                    StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(2, evaluationEvents.Length);
    }

    [Fact]
    public async Task Late_success_preserves_recommendation_and_event_without_a_reverse_comparison()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id, [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1), TimeSpan.FromMinutes(10), positionsFullyReconciled: true);
        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup).SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup).SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup).SaveAsync(userId, portfolio);
        }

        var results = new List<PositionEvaluationResult>();
        foreach (var minute in new[] { 2, 4, 3, 5, 6 })
        {
            results.Add(await RunEvaluationAsync(
                userId, position.Id, T0.AddMinutes(minute), context => new PositionEvaluationTransaction(context)));
        }

        Assert.All(results, result => Assert.Equal(PositionEvaluationOutcome.Succeeded, result.Outcome));
        var ids = results.Select(result => result.Snapshot!.Assessment.Id).ToArray();
        Assert.All(results, result => Assert.Equal(results[0].Snapshot!.Recommendation!.Id, result.Snapshot!.Recommendation!.Id));
        await using var verification = fixture.CreateContext();
        var store = new PositionAssessmentComparisonStore(verification, new PositionAssessmentRepository(verification));
        for (var index = 1; index < ids.Length; index++)
        {
            var comparison = await store.GetAsync(userId, position.Id, ids[index]);
            Assert.Equal(ids[index - 1], comparison!.PreviousAssessmentId);
            Assert.All(comparison.Comparison.Fields.Skip(3), field =>
                Assert.Equal(index is 2 or 3 ? AssessmentComparisonReason.LateEvaluation : null, field.Reason));
        }

        var events = await verification.OutboxMessages.Where(message =>
            message.EventType == ApplicationEventTypes.PositionEvaluationUpdated).ToArrayAsync();
        Assert.Equal(5, events.Count(message => BelongsToUser(message, userId)));
    }

    [Fact]
    public async Task Monitoring_changes_and_outbox_follow_the_evaluation_commit_and_replay()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup).SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup).SaveAsync(userId, position, expectedVersion: null);
            var portfolio = PortfolioState.Create(account.Id, [position],
                new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
                T0.AddMinutes(1), TimeSpan.FromMinutes(10));
            await new PortfolioStateRepository(setup).SaveAsync(userId, portfolio);
        }

        var initialTime = T0.AddMinutes(3);
        var nextTime = T0.AddMinutes(4);
        var settlement = nextTime.AddMinutes(-1);
        var priorSettlement = settlement.AddHours(-8);
        var neutral = InterestEvidence(initialTime.AddMinutes(-1), 0m, "neutral") with
        {
            Funding = new(priorSettlement, 0.0005m, 480, "neutral",
                [new(priorSettlement.AddHours(-16), 0.0005m), new(priorSettlement.AddHours(-8), 0.0005m),
                 new(priorSettlement, 0.0005m)]),
        };
        var falling = InterestEvidence(settlement, -100m, "falling") with
        {
            Funding = new(settlement, 0.0011m, 480, "positiveExtreme",
                [new(priorSettlement.AddHours(-8), 0.0005m), new(priorSettlement, 0.0005m), new(settlement, 0.0011m)]),
        };
        var initial = await RunEvaluationAsync(userId, position.Id, initialTime,
            context => new PositionEvaluationTransaction(context), monitoringEvidence: neutral);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RunEvaluationAsync(userId, position.Id, nextTime,
            context => new RollbackAfterMonitoringEvaluation(new PositionEvaluationTransaction(context)),
            monitoringEvidence: falling));

        await using (var afterRollback = fixture.CreateContext())
        {
            Assert.Equal(1, await afterRollback.PositionAssessments.CountAsync(x => x.PositionId == position.Id.Value));
            var messages = await afterRollback.OutboxMessages
                .Where(x => x.EventType == ApplicationEventTypes.PositionMonitoringRecorded).ToArrayAsync();
            Assert.DoesNotContain(messages, message => BelongsToUser(message, userId));
        }

        var result = await RunEvaluationAsync(userId, position.Id, nextTime,
            context => new PositionEvaluationTransaction(context), monitoringEvidence: falling);
        Assert.Equal(PositionEvaluationOutcome.Succeeded, result.Outcome);
        var assessment = result.Snapshot!.Assessment;
        await using var replayContext = fixture.CreateContext();
        var replayService = CreateEvaluationService(replayContext, nextTime,
            context => new PositionEvaluationTransaction(context),
            assessmentService: new RepeatedMonitoringAssessment(assessment), monitoringEvidence: falling);
        var replay = await replayService.EvaluateAsync(userId, position.Id);
        Assert.Equal(assessment.Id, replay.Snapshot!.Assessment.Id);
        await using var verification = fixture.CreateContext();
        var store = new PositionAssessmentComparisonStore(verification, new PositionAssessmentRepository(verification));
        var comparison = Assert.IsType<StoredPositionAssessmentComparison>(
            await store.GetAsync(userId, position.Id, assessment.Id));
        Assert.Equal(initial.Snapshot!.Assessment.Id, comparison.PreviousAssessmentId);
        Assert.Equal(assessment.CreatedAt, comparison.MonitoringOccurredAt);
        Assert.Null(await store.GetAsync(UserId.New(), position.Id, assessment.Id));
        var change = Assert.Single(comparison.MonitoringChanges!.Changes, x => x.Kind == "openInterest");
        Assert.Equal(("neutral", 0m), (change.Before.State, change.Before.Value!.Value));
        Assert.Equal(("falling", -100m), (change.After.State, change.After.Value!.Value));
        var fundingChange = Assert.Single(comparison.MonitoringChanges.Changes, x => x.Kind == "funding");
        Assert.Equal(new("funding", new("neutral", 0.0005m, priorSettlement, 480),
            new("positiveExtreme", 0.0011m, settlement, 480)), fundingChange);
        var monitoringMessages = await verification.OutboxMessages
            .Where(x => x.EventType == ApplicationEventTypes.PositionMonitoringRecorded).ToArrayAsync();
        var message = Assert.Single(monitoringMessages, x => BelongsToUser(x, userId));
        var published = Assert.IsType<PositionMonitoringRecordedEventV1>(
            ApplicationEventSerializer.Deserialize(message.EventType, message.SchemaVersion, message.Payload));
        Assert.Equal(assessment.Id.Value, published.AssessmentId);
        Assert.Equal(comparison.MonitoringChanges.Changes.AsEnumerable(), published.Changes);
    }

    private static PositionMonitoringMarketEvidence InterestEvidence(
        DateTimeOffset observedAt, decimal value, string state) => new(ExchangeId.Bybit, MarketCategory.Linear,
            "BTCUSDT", 1, new(observedAt, value, observedAt.AddHours(-1), 100m, 100m + value, state), null);

    private sealed class RepeatedMonitoringAssessment(PositionAssessment assessment) : IPositionAssessmentService
    {
        public PositionAssessment Assess(PositionAssessmentInput input) => assessment;
    }

    private sealed class RollbackAfterMonitoringEvaluation(IPositionEvaluationTransaction inner) : IPositionEvaluationTransaction
    {
        public Task ExecuteAsync(UserId userId, PositionId positionId, Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default,
            bool classifyCommitFailure = false) => inner.ExecuteAsync(userId, positionId, async token =>
        {
            await operation(token);
            throw new InvalidOperationException("Тестовый откат после добавления события сопровождения.");
        }, cancellationToken, classifyCommitFailure);
    }

    [Fact]
    public async Task Concurrent_evaluations_with_inverted_logical_time_return_concurrency_conflict_without_partial_state()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        var coordinator = new InvertedLogicalTimeCoordinator();
        var earlier = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(3),
            context => new InvertedLogicalTimeEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                coordinator,
                isEarlier: true));
        await coordinator.EarlierReached.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var later = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(4),
            context => new InvertedLogicalTimeEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                coordinator,
                isEarlier: false));

        var laterResult = await later.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(PositionEvaluationOutcome.Succeeded, laterResult.Outcome);
        await Assert.ThrowsAsync<ConcurrencyConflictException>(
            async () => await earlier.WaitAsync(TimeSpan.FromSeconds(30)));

        await using var verification = fixture.CreateContext();
        var assessments = await verification.PositionAssessments
            .Where(assessment =>
                assessment.PositionId == position.Id.Value &&
                assessment.ExchangeAccountId == account.Id.Value)
            .ToArrayAsync();
        Assert.Single(assessments);
        Assert.Equal(T0.AddMinutes(4), assessments[0].CreatedAt);

        var currentRecommendations = await verification.Recommendations
            .Where(recommendation =>
                recommendation.PositionId == position.Id.Value &&
                (recommendation.Status == RecommendationStatus.Active ||
                 recommendation.Status == RecommendationStatus.Acknowledged))
            .ToArrayAsync();
        Assert.Single(currentRecommendations);
        Assert.Equal(T0.AddMinutes(4), currentRecommendations[0].CreatedAt);

        var stabilityStates = await verification.RecommendationStabilityStates
            .Where(state => state.PositionId == position.Id.Value)
            .ToArrayAsync();
        Assert.Empty(stabilityStates);

        var evaluationEvents = (await verification.OutboxMessages
                .Where(message =>
                    message.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
                .ToArrayAsync())
            .Where(message =>
                message.Payload.Contains(
                    position.Id.Value.ToString(),
                    StringComparison.Ordinal))
            .ToArray();
        Assert.Single(evaluationEvents);
    }

    [Fact]
    public async Task Evaluation_rejects_a_position_snapshot_changed_before_lock_without_partial_state()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        var coordinator = new BlockingPositionEvaluationCoordinator();
        var evaluation = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(3),
            context => new BlockingPositionEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                coordinator));

        try
        {
            await coordinator.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await using (var mutationContext = fixture.CreateContext())
            {
                var currentPosition = await new PositionRepository(mutationContext)
                    .GetByIdAsync(userId, position.Id);
                Assert.NotNull(currentPosition);
                var changedPosition = currentPosition!;
                changedPosition.Value.MarkUnknown(T0.AddMinutes(3));
                await new PositionRepository(mutationContext)
                    .SaveAsync(userId, changedPosition.Value, changedPosition.Version);
            }

            coordinator.Continue.TrySetResult(null);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(
                async () => await evaluation.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            coordinator.Continue.TrySetResult(null);
        }

        await using var verification = fixture.CreateContext();
        Assert.Empty(await verification.PositionAssessments
            .Where(assessment =>
                assessment.PositionId == position.Id.Value &&
                assessment.ExchangeAccountId == account.Id.Value)
            .ToArrayAsync());
        var evaluationEvents = (await verification.OutboxMessages
            .Where(message =>
                message.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
            .ToArrayAsync())
            .Where(message =>
                message.Payload.Contains(
                    position.Id.Value.ToString(),
                    StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(evaluationEvents);
    }

    [Fact]
    public async Task Evaluation_rejects_a_same_timestamp_portfolio_snapshot_changed_before_lock_without_partial_state()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        var coordinator = new BlockingPositionEvaluationCoordinator();
        var evaluation = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(3),
            context => new BlockingPositionEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                coordinator));

        try
        {
            await coordinator.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

            await using (var mutationContext = fixture.CreateContext())
            {
                var changedPortfolio = PortfolioState.Create(
                    account.Id,
                    [position],
                    new PortfolioCapitalState(2_000m, 1_600m, T0.AddMinutes(1), 2_000m),
                    T0.AddMinutes(1),
                    TimeSpan.FromMinutes(10),
                    positionsFullyReconciled: true);
                await new PortfolioStateRepository(mutationContext)
                    .SaveAsync(userId, changedPortfolio);
            }

            coordinator.Continue.TrySetResult(null);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(
                async () => await evaluation.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            coordinator.Continue.TrySetResult(null);
        }

        await using var verification = fixture.CreateContext();
        var latestPortfolio = await new PortfolioStateRepository(verification)
            .GetLatestAsync(userId, account.Id);
        Assert.NotNull(latestPortfolio);
        Assert.Equal(2_000m, latestPortfolio!.Capital.TotalEquity);
        Assert.Empty(await verification.PositionAssessments
            .Where(assessment =>
                assessment.PositionId == position.Id.Value &&
                assessment.ExchangeAccountId == account.Id.Value)
            .ToArrayAsync());
        var evaluationEvents = (await verification.OutboxMessages
                .Where(message =>
                    message.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
                .ToArrayAsync())
            .Where(message =>
                message.Payload.Contains(
                    position.Id.Value.ToString(),
                    StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(evaluationEvents);
        Assert.Empty(await verification.Recommendations
            .Where(recommendation => recommendation.PositionId == position.Id.Value)
            .ToArrayAsync());
        Assert.Empty(await verification.RecommendationStabilityStates
            .Where(state => state.PositionId == position.Id.Value)
            .ToArrayAsync());
        var persistedPosition = await new PositionRepository(verification)
            .GetByIdAsync(userId, position.Id);
        Assert.NotNull(persistedPosition);
        Assert.Equal(ConcurrencyVersion.Initial, persistedPosition!.Version);
    }

    [Fact]
    public async Task Evaluation_serializes_against_portfolio_only_sync_without_stale_commit()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        account.AdvanceObservationWatermark(
            ExchangeAccountObservationResource.Positions,
            T0.AddMinutes(1));
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        var evaluationCoordinator = new PortfolioRevalidationCoordinator();
        var evaluation = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(3),
            context => new PositionEvaluationTransaction(context),
            context => new CoordinatedPortfolioStateRepository(
                new PortfolioStateRepository(context),
                evaluationCoordinator));
        await evaluationCoordinator.Revalidated.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var syncCoordinator = new SyncLockCoordinator();
        var sync = RunSynchronizationAsync(
            account,
            new TestPrivateProvider(
                CreateOpenPositionsObservation(T0.AddMinutes(1)),
                AccountBalanceObservation.Complete(
                    new AccountBalance(
                        AccountType.Unified,
                        2_000m,
                        1_600m,
                        1_500m,
                        2_000m,
                        []),
                    T0.AddMinutes(2))),
            T0.AddMinutes(2),
            syncCoordinator);
        await syncCoordinator.LockAttempted.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await using (var beforeEvaluationCommit = fixture.CreateContext())
        {
            var visiblePortfolio = await new PortfolioStateRepository(beforeEvaluationCommit)
                .GetLatestAsync(userId, account.Id);
            Assert.NotNull(visiblePortfolio);
            Assert.Equal(1_000m, visiblePortfolio!.Capital.TotalEquity);
        }

        evaluationCoordinator.Release.TrySetResult(null);
        var evaluationResult = await evaluation.WaitAsync(TimeSpan.FromSeconds(30));
        var syncResult = await sync.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(PositionEvaluationOutcome.Succeeded, evaluationResult.Outcome);
        Assert.Equal(ExchangeAccountSyncOutcome.Synchronized, syncResult.Outcome);

        await using var verification = fixture.CreateContext();
        var persistedPosition = await new PositionRepository(verification)
            .GetByIdAsync(userId, position.Id);
        Assert.NotNull(persistedPosition);
        Assert.Equal(ConcurrencyVersion.Initial, persistedPosition!.Version);

        var persistedAssessment = await new PositionAssessmentRepository(verification)
            .GetLatestForPositionAsync(userId, position.Id);
        Assert.NotNull(persistedAssessment);
        Assert.Equal(1_000m, persistedAssessment!.Result.PortfolioRisk.TotalEquity);

        var currentRecommendation = await new RecommendationRepository(verification)
            .GetCurrentForPositionAsync(userId, position.Id);
        Assert.NotNull(currentRecommendation);
        Assert.Equal(
            persistedAssessment.Id,
            currentRecommendation!.Value.AssessmentId);
        Assert.Single(await verification.Recommendations
            .Where(recommendation =>
                recommendation.PositionId == position.Id.Value &&
                (recommendation.Status == RecommendationStatus.Active ||
                 recommendation.Status == RecommendationStatus.Acknowledged))
            .ToArrayAsync());

        var latestPortfolio = await new PortfolioStateRepository(verification)
            .GetLatestAsync(userId, account.Id);
        Assert.NotNull(latestPortfolio);
        Assert.Equal(2_000m, latestPortfolio!.Capital.TotalEquity);

        Assert.Equal(
            1,
            await verification.PositionAssessments.CountAsync(
                assessment =>
                    assessment.PositionId == position.Id.Value &&
                    assessment.ExchangeAccountId == account.Id.Value));
        var userOutboxMessages = (await verification.OutboxMessages
                .ToArrayAsync())
            .Where(message =>
                BelongsToUser(message, userId))
            .ToArray();
        Assert.Equal(
            1,
            userOutboxMessages.Count(message =>
                message.EventType == ApplicationEventTypes.PositionEvaluationUpdated));
        Assert.Equal(
            1,
            userOutboxMessages.Count(message =>
                message.EventType == ApplicationEventTypes.ExchangeAccountUpdated));
        Assert.Equal(
            1,
            userOutboxMessages.Count(message =>
                message.EventType == ApplicationEventTypes.PortfolioUpdated));
        Assert.Empty(userOutboxMessages
            .Where(message =>
                message.EventType == ApplicationEventTypes.PositionOpened ||
                message.EventType == ApplicationEventTypes.PositionChanged ||
                message.EventType == ApplicationEventTypes.PositionClosed)
            .ToArray());
    }

    [Fact]
    public async Task Evaluation_rejects_a_portfolio_only_sync_that_committed_before_lock_without_partial_state()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);
        account.AdvanceObservationWatermark(
            ExchangeAccountObservationResource.Positions,
            T0.AddMinutes(1));
        var position = CreatePosition(account.Id);
        var portfolio = PortfolioState.Create(
            account.Id,
            [position],
            new PortfolioCapitalState(1_000m, 800m, T0.AddMinutes(1), 1_000m),
            T0.AddMinutes(1),
            TimeSpan.FromMinutes(10),
            positionsFullyReconciled: true);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
            await new PositionRepository(setup)
                .SaveAsync(userId, position, expectedVersion: null);
            await new PortfolioStateRepository(setup)
                .SaveAsync(userId, portfolio);
        }

        var coordinator = new BlockingPositionEvaluationCoordinator();
        var evaluation = RunEvaluationAsync(
            userId,
            position.Id,
            T0.AddMinutes(3),
            context => new BlockingPositionEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                coordinator));

        try
        {
            await coordinator.Reached.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var syncResult = await RunSynchronizationAsync(
                account,
                new TestPrivateProvider(
                    CreateOpenPositionsObservation(T0.AddMinutes(1)),
                    AccountBalanceObservation.Complete(
                        new AccountBalance(
                            AccountType.Unified,
                            2_000m,
                            1_600m,
                            1_500m,
                            2_000m,
                            []),
                        T0.AddMinutes(2))),
                T0.AddMinutes(2),
                new SyncLockCoordinator());
            Assert.Equal(ExchangeAccountSyncOutcome.Synchronized, syncResult.Outcome);

            coordinator.Continue.TrySetResult(null);
            await Assert.ThrowsAsync<ConcurrencyConflictException>(
                async () => await evaluation.WaitAsync(TimeSpan.FromSeconds(30)));
        }
        finally
        {
            coordinator.Continue.TrySetResult(null);
        }

        await using var verification = fixture.CreateContext();
        var latestPortfolio = await new PortfolioStateRepository(verification)
            .GetLatestAsync(userId, account.Id);
        Assert.NotNull(latestPortfolio);
        Assert.Equal(2_000m, latestPortfolio!.Capital.TotalEquity);
        Assert.Empty(await verification.PositionAssessments
            .Where(assessment =>
                assessment.PositionId == position.Id.Value &&
                assessment.ExchangeAccountId == account.Id.Value)
            .ToArrayAsync());
        var userOutboxMessages = (await verification.OutboxMessages
                .ToArrayAsync())
            .Where(message =>
                BelongsToUser(message, userId))
            .ToArray();
        Assert.Empty(userOutboxMessages
            .Where(message =>
                message.EventType == ApplicationEventTypes.PositionEvaluationUpdated)
            .ToArray());
        Assert.Empty(await verification.Recommendations
            .Where(recommendation => recommendation.PositionId == position.Id.Value)
            .ToArrayAsync());
        Assert.Empty(await verification.RecommendationStabilityStates
            .Where(state => state.PositionId == position.Id.Value)
            .ToArrayAsync());
        var persistedPosition = await new PositionRepository(verification)
            .GetByIdAsync(userId, position.Id);
        Assert.NotNull(persistedPosition);
        Assert.Equal(ConcurrencyVersion.Initial, persistedPosition!.Version);
    }

    [Fact]
    public async Task Stale_sync_retries_when_position_set_grows_before_account_lock_without_deadlock_with_evaluation()
    {
        var userId = UserId.New();
        var account = CreateAccount(userId);

        await using (var setup = fixture.CreateContext())
        {
            await new ExchangeAccountRepository(setup)
                .SaveAsync(userId, account, expectedVersion: null);
        }

        var positionsObservation = CreateOpenPositionsObservation(T0.AddMinutes(1));
        var balanceObservation = AccountBalanceObservation.Complete(
            new AccountBalance(
                AccountType.Unified,
                1_000m,
                800m,
                700m,
                1_000m,
                []),
            T0.AddMinutes(1));
        var staleSyncCoordinator = new PositionSetGrowthSyncCoordinator();
        var staleSync = RunSynchronizationAsync(
            account,
            new TestPrivateProvider(positionsObservation, balanceObservation),
            T0.AddMinutes(2),
            context => new GateAfterPositionLocksSyncTransaction(
                new ExchangeAccountSyncTransaction(context),
                staleSyncCoordinator));
        await staleSyncCoordinator.PositionLocksAcquired.Task.WaitAsync(TimeSpan.FromSeconds(10));

        var freshSync = await RunSynchronizationAsync(
            account,
            new TestPrivateProvider(positionsObservation, balanceObservation),
            T0.AddMinutes(2),
            context => new ExchangeAccountSyncTransaction(context));
        Assert.Equal(ExchangeAccountSyncOutcome.Synchronized, freshSync.Outcome);

        PositionId insertedPositionId;
        await using (var insertedPositionLookup = fixture.CreateContext())
        {
            var insertedPosition = Assert.Single(
                await new PositionRepository(insertedPositionLookup)
                    .GetByExchangeAccountAsync(userId, account.Id));
            insertedPositionId = insertedPosition.Value.Id;
        }

        var evaluationCoordinator = new EvaluationAccountLockCoordinator();
        var evaluation = RunEvaluationAsync(
            userId,
            insertedPositionId,
            T0.AddMinutes(3),
            context => new BlockingAccountLockEvaluationTransaction(
                context,
                evaluationCoordinator));
        await evaluationCoordinator.PositionLocked.Task.WaitAsync(TimeSpan.FromSeconds(10));

        staleSyncCoordinator.ReleaseAccountLock.TrySetResult(null);
        evaluationCoordinator.ReleaseAccountLock.TrySetResult(null);

        var staleSyncResult = await staleSync.WaitAsync(TimeSpan.FromSeconds(30));
        var evaluationResult = await evaluation.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(ExchangeAccountSyncOutcome.AlreadyApplied, staleSyncResult.Outcome);
        Assert.Equal(PositionEvaluationOutcome.Succeeded, evaluationResult.Outcome);

        await using var verification = fixture.CreateContext();
        Assert.Single(
            await verification.PortfolioStates
                .Where(state => state.ExchangeAccountId == account.Id.Value)
                .ToArrayAsync());
        Assert.Single(
            await verification.PositionAssessments
                .Where(assessment =>
                    assessment.PositionId == insertedPositionId.Value &&
                    assessment.ExchangeAccountId == account.Id.Value)
                .ToArrayAsync());
        var userOutboxMessages = (await verification.OutboxMessages.ToArrayAsync())
            .Where(message =>
                BelongsToUser(message, userId))
            .ToArray();
        Assert.Single(
            userOutboxMessages,
            message => message.EventType == ApplicationEventTypes.PositionOpened);
        Assert.Single(
            userOutboxMessages,
            message => message.EventType == ApplicationEventTypes.ExchangeAccountUpdated);
        Assert.Single(
            userOutboxMessages,
            message => message.EventType == ApplicationEventTypes.PortfolioUpdated);
        Assert.Single(
            userOutboxMessages,
            message => message.EventType == ApplicationEventTypes.PositionEvaluationUpdated);
    }

    private async Task<PositionEvaluationResult> RunEvaluationAsync(
        UserId userId,
        PositionId positionId,
        Barrier transactionBoundary)
    {
        return await RunEvaluationAsync(
            userId,
            positionId,
            T0.AddMinutes(3),
            context => new CoordinatedPositionEvaluationTransaction(
                new PositionEvaluationTransaction(context),
                transactionBoundary));
    }

    private async Task<PositionEvaluationResult> RunEvaluationAsync(
        UserId userId,
        PositionId positionId,
        DateTimeOffset asOf,
        Func<TradeSystemDbContext, IPositionEvaluationTransaction> transactionFactory,
        Func<TradeSystemDbContext, IPortfolioStateRepository>? portfolioRepositoryFactory = null,
        PositionMonitoringMarketEvidence? monitoringEvidence = null)
    {
        await using var context = fixture.CreateContext();
        await Task.Yield();
        var service = CreateEvaluationService(context, asOf, transactionFactory, portfolioRepositoryFactory,
            monitoringEvidence: monitoringEvidence);
        return await service.EvaluateAsync(userId, positionId);
    }

    private static PositionEvaluationService CreateEvaluationService(
        TradeSystemDbContext context,
        DateTimeOffset asOf,
        Func<TradeSystemDbContext, IPositionEvaluationTransaction> transactionFactory,
        Func<TradeSystemDbContext, IPortfolioStateRepository>? portfolioRepositoryFactory = null,
        IPositionAssessmentService? assessmentService = null,
        PositionMonitoringMarketEvidence? monitoringEvidence = null)
    {
        var market = CreateMarketSnapshot(asOf.AddMinutes(-1)) with { MarketMonitoringEvidence = monitoringEvidence };
        var policyProvider = new FixedPolicyProvider();
        var positionAssessmentRepository = new PositionAssessmentRepository(context);
        var recommendationRepository = new RecommendationRepository(context);
        var stabilityRepository = new RecommendationStabilityStateRepository(context);
        var portfolioRepository = portfolioRepositoryFactory?.Invoke(context)
            ?? new PortfolioStateRepository(context);
        var recommendationService = new RecommendationService(
            policyProvider,
            new Intelligence.TradeSystem.Domain.Recommendations.RecommendationPolicy(),
            new RecommendationStabilityPolicy(),
            recommendationRepository,
            stabilityRepository,
            new RecommendationPublicationTransaction(
                context,
                recommendationRepository,
                stabilityRepository),
            positionAssessmentRepository);
        var evaluationTransaction = transactionFactory(context);
        return new PositionEvaluationService(
            new PositionRepository(context),
            new ExchangeAccountRepository(context),
            portfolioRepository,
            positionAssessmentRepository,
            recommendationRepository,
            new FixedMarketSnapshotService(market),
            policyProvider,
            assessmentService ?? new PositionAssessmentService(),
            recommendationService,
            evaluationTransaction,
            new PositionAssessmentComparisonStore(context, positionAssessmentRepository),
            new ApplicationEventOutbox(context),
            new PositionEvaluationPolicySettings(
                PositionAssessmentRules.Default,
                new PortfolioRiskPolicySettings(0m, 200m, 100m)),
            new FixedTimeProvider(asOf));
    }

    private async Task<ExchangeAccountSyncResult> RunSynchronizationAsync(
        ExchangeAccount account,
        TestPrivateProvider provider,
        DateTimeOffset synchronizedAt,
        SyncLockCoordinator coordinator)
    {
        return await RunSynchronizationAsync(
            account,
            provider,
            synchronizedAt,
            context => new SignalingSyncTransaction(
                new ExchangeAccountSyncTransaction(context),
                coordinator));
    }

    private async Task<ExchangeAccountSyncResult> RunSynchronizationAsync(
        ExchangeAccount account,
        TestPrivateProvider provider,
        DateTimeOffset synchronizedAt,
        Func<TradeSystemDbContext, IExchangeAccountSyncTransaction> transactionFactory)
    {
        await using var context = fixture.CreateContext();
        var service = new ExchangeAccountSyncService(
            new ExchangeAccountRepository(context),
            new TestCredentialStore(),
            new TestPrivateProviderFactory(provider),
            new PositionRepository(context),
            new PortfolioStateRepository(context),
            transactionFactory(context),
            new ApplicationEventOutbox(context),
            new ExchangeRestOrderingEvidenceStore(context),
            new WalletObservationCursorStore(context),
            new FixedTimeProvider(synchronizedAt));

        return await service.SynchronizeAsync(account.UserId, account.Id);
    }

    private static ExchangeAccount CreateAccount(UserId userId) =>
        ExchangeAccount.Create(
            ExchangeAccountId.New(),
            userId,
            ExchangeId.Bybit,
            ExchangeAccountProviderIdentity.From("provider-account"),
            "Основной",
            ExchangeAccountConnectionStatus.Connected,
            ExchangeAccountCapabilities.ReadBalance |
            ExchangeAccountCapabilities.ReadPositions,
            lastSyncedAt: T0);

    private static Position CreatePosition(ExchangeAccountId accountId) =>
        Position.Create(
            ExchangePositionKey.Create(
                accountId,
                InstrumentId.From("BTCUSDT"),
                PositionSide.Long,
                0),
            MarketCategory.Linear,
            SettlementAsset.From("USDT"),
            1m,
            T0,
            T0,
            averageEntryPrice: 100m,
            positionValue: 100m,
            leverage: 2m,
            markPrice: 105m,
            breakEvenPrice: 100m,
            liquidationPrice: 50m,
            unrealizedPnl: 5m,
            stopLoss: 95m);

    private static OpenPositionsObservation CreateOpenPositionsObservation(
        DateTimeOffset observedAt) =>
        OpenPositionsObservation.Complete(
            MarketCategory.Linear,
            symbol: null,
            observedAt,
            [
                new OpenPosition(
                    "BTCUSDT",
                    MarketCategory.Linear,
                    PositionSide.Long,
                    PositionStatus.Normal,
                    1m,
                    100m,
                    100m,
                    2m,
                    100m,
                    105m,
                    null,
                    5m,
                    null,
                    95m,
                    null,
                    1,
                    null,
                    null,
                    null,
                    0,
                    SettlementAsset.From("USDT")),
            ]);

    private static MarketSnapshot CreateMarketSnapshot(DateTimeOffset capturedAt)
    {
        var timeframe = new TimeframeAnalysisSnapshot
        {
            Timeframe = "4h",
            LastCandleOpenTimeUtc = capturedAt.AddMinutes(-1),
            LastCandle = new CandleSnapshot
            {
                OpenTimeUtc = capturedAt.AddMinutes(-1),
                Open = 105m,
                High = 107m,
                Low = 103m,
                Close = 105m,
                Volume = 100m,
                Turnover = 10_500m,
            },
            Rsi14 = 50m,
            Rsi14IsReliable = true,
            Atr14 = 2m,
            AtrIsReliable = true,
            VolumeRatio = 1m,
            VolumeRatioIsReliable = true,
            Trend = MarketTrend.Bullish,
            TrendStrengthScore = 0.8m,
            Support1 = 100m,
            Support1Strength = 0.7m,
            Resistance1 = 110m,
            Resistance1Strength = 0.7m,
        };

        return new MarketSnapshot
        {
            Exchange = "Bybit",
            Symbol = "BTCUSDT",
            Category = "Linear",
            CapturedAtUtc = capturedAt,
            Price = new PriceSnapshot { LastPrice = 105m, MarkPrice = 105m },
            Derivatives = new(),
            OrderBook = new() { CapturedAtUtc = capturedAt },
            TradeFlow = new() { WindowEndUtc = capturedAt },
            M15 = timeframe with { Timeframe = "15m" },
            H1 = timeframe with { Timeframe = "1h" },
            H4 = timeframe,
            D1 = timeframe with { Timeframe = "1d" },
            Sentiment = new(),
        };
    }

    private static bool BelongsToUser(
        OutboxMessageEntity message,
        UserId userId)
    {
        var applicationEvent = ApplicationEventSerializer.Deserialize(
            message.EventType,
            message.SchemaVersion,
            message.Payload);
        return applicationEvent switch
        {
            ExchangeAccountUpdatedEventV1 accountEvent => accountEvent.UserId == userId.Value,
            ExchangeAccountSyncDegradedEventV1 degradedEvent => degradedEvent.UserId == userId.Value,
            PortfolioUpdatedEventV1 portfolioEvent => portfolioEvent.UserId == userId.Value,
            PositionOpenedEventV1 positionOpenedEvent => positionOpenedEvent.UserId == userId.Value,
            PositionChangedEventV1 positionChangedEvent => positionChangedEvent.UserId == userId.Value,
            PositionClosedEventV1 positionClosedEvent => positionClosedEvent.UserId == userId.Value,
            PositionEvaluationUpdatedEventV1 evaluationEvent => evaluationEvent.UserId == userId.Value,
            PositionMonitoringRecordedEventV1 monitoringEvent => monitoringEvent.UserId == userId.Value,
            _ => false,
        };
    }

    private sealed class CoordinatedPositionEvaluationTransaction(
        IPositionEvaluationTransaction inner,
        Barrier barrier) : IPositionEvaluationTransaction
    {
        public async Task ExecuteAsync(
            UserId userId,
            PositionId positionId,
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default,
            bool classifyCommitFailure = false)
        {
            await Task.Yield();
            barrier.SignalAndWait(cancellationToken);
            await inner.ExecuteAsync(
                userId,
                positionId,
                operation,
                cancellationToken, classifyCommitFailure);
        }
    }

    private sealed class BlockingPositionEvaluationCoordinator
    {
        public TaskCompletionSource<object?> Reached { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<object?> Continue { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class BlockingPositionEvaluationTransaction(
        IPositionEvaluationTransaction inner,
        BlockingPositionEvaluationCoordinator coordinator) : IPositionEvaluationTransaction
    {
        public async Task ExecuteAsync(
            UserId userId,
            PositionId positionId,
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default,
            bool classifyCommitFailure = false)
        {
            coordinator.Reached.TrySetResult(null);
            await coordinator.Continue.Task.WaitAsync(cancellationToken);
            await inner.ExecuteAsync(
                userId,
                positionId,
                operation,
                cancellationToken, classifyCommitFailure);
        }
    }

    private sealed class PortfolioRevalidationCoordinator
    {
        public TaskCompletionSource<object?> Revalidated { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<object?> Release { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class CoordinatedPortfolioStateRepository(
        IPortfolioStateRepository inner,
        PortfolioRevalidationCoordinator coordinator)
        : IPortfolioStateRepository
    {
        private int readCount;

        public async Task<PortfolioState?> GetLatestAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default)
        {
            var result = await inner.GetLatestAsync(
                userId,
                exchangeAccountId,
                cancellationToken);
            if (Interlocked.Increment(ref readCount) == 2)
            {
                coordinator.Revalidated.TrySetResult(null);
                await coordinator.Release.Task.WaitAsync(cancellationToken);
            }

            return result;
        }

        public Task SaveAsync(
            UserId userId,
            PortfolioState state,
            CancellationToken cancellationToken = default) =>
            inner.SaveAsync(userId, state, cancellationToken);
    }

    private sealed class SyncLockCoordinator
    {
        public TaskCompletionSource<object?> LockAttempted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class PositionSetGrowthSyncCoordinator
    {
        public TaskCompletionSource<object?> PositionLocksAcquired { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<object?> ReleaseAccountLock { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class EvaluationAccountLockCoordinator
    {
        public TaskCompletionSource<object?> PositionLocked { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<object?> ReleaseAccountLock { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class SignalingSyncTransaction(
        IExchangeAccountSyncTransaction inner,
        SyncLockCoordinator coordinator)
        : IExchangeAccountSyncTransaction
    {
        public Task LockPositionsAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default)
        {
            coordinator.LockAttempted.TrySetResult(null);
            return inner.LockPositionsAsync(
                userId,
                exchangeAccountId,
                cancellationToken);
        }

        public Task LockAccountAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default)
        {
            coordinator.LockAttempted.TrySetResult(null);
            return inner.LockAccountAsync(
                userId,
                exchangeAccountId,
                cancellationToken);
        }

        public Task ExecuteAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default) =>
            inner.ExecuteAsync(operation, cancellationToken);
    }

    private sealed class GateAfterPositionLocksSyncTransaction(
        IExchangeAccountSyncTransaction inner,
        PositionSetGrowthSyncCoordinator coordinator)
        : IExchangeAccountSyncTransaction
    {
        public async Task LockPositionsAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default)
        {
            await inner.LockPositionsAsync(
                userId,
                exchangeAccountId,
                cancellationToken);
            coordinator.PositionLocksAcquired.TrySetResult(null);
            await coordinator.ReleaseAccountLock.Task.WaitAsync(cancellationToken);
        }

        public Task LockAccountAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default) =>
            inner.LockAccountAsync(
                userId,
                exchangeAccountId,
                cancellationToken);

        public Task ExecuteAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default) =>
            inner.ExecuteAsync(operation, cancellationToken);
    }

    private sealed class BlockingAccountLockEvaluationTransaction(
        TradeSystemDbContext dbContext,
        EvaluationAccountLockCoordinator coordinator)
        : IPositionEvaluationTransaction
    {
        public async Task ExecuteAsync(
            UserId userId,
            PositionId positionId,
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default,
            bool classifyCommitFailure = false)
        {
            ArgumentNullException.ThrowIfNull(operation);

            if (dbContext.Database.CurrentTransaction is not null)
            {
                await RecommendationPositionLock.LockAsync(
                    dbContext,
                    userId,
                    positionId,
                    cancellationToken);
                coordinator.PositionLocked.TrySetResult(null);
                await coordinator.ReleaseAccountLock.Task.WaitAsync(cancellationToken);
                await ExchangeAccountSerializationLock.LockForPositionAsync(
                    dbContext,
                    userId,
                    positionId,
                    cancellationToken);
                await operation(cancellationToken);
                return;
            }

            await using var transaction =
                await dbContext.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                await RecommendationPositionLock.LockAsync(
                    dbContext,
                    userId,
                    positionId,
                    cancellationToken);
                coordinator.PositionLocked.TrySetResult(null);
                await coordinator.ReleaseAccountLock.Task.WaitAsync(cancellationToken);
                await ExchangeAccountSerializationLock.LockForPositionAsync(
                    dbContext,
                    userId,
                    positionId,
                    cancellationToken);
                await operation(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                }
                finally
                {
                    dbContext.ChangeTracker.Clear();
                }

                throw;
            }
        }
    }

    private sealed class TestCredentialStore : IExchangeAccountCredentialStore
    {
        private static readonly ExchangeAccountCredential Credential =
            new(
                new ExchangeAccountCredentialSecret("integration-key", "integration-secret"),
                ConcurrencyVersion.Initial);

        public Task<ExchangeAccountCredential?> GetAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ExchangeAccountCredential?>(Credential);

        public Task<ExchangeAccountCredentialMetadata?> GetMetadataAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<ExchangeAccountCredentialMetadata?>(null);

        public Task<ConcurrencyVersion> CreateAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            ExchangeAccountCredentialSecret secret,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ConcurrencyVersion> RotateAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            ConcurrencyVersion expectedVersion,
            ExchangeAccountCredentialSecret replacement,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task RevokeAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            ConcurrencyVersion expectedVersion,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ConcurrencyVersion> ReprotectAsync(
            UserId userId,
            ExchangeAccountId exchangeAccountId,
            ConcurrencyVersion expectedVersion,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class TestPrivateProviderFactory(TestPrivateProvider provider)
        : IPrivateAccountProviderFactory
    {
        public IPrivateAccountProviderLease Create(
            ExchangeId exchange,
            ExchangeAccountCredential credentials) =>
            new TestPrivateProviderLease(provider);
    }

    private sealed class TestPrivateProviderLease(TestPrivateProvider provider)
        : IPrivateAccountProviderLease
    {
        public IPrivateAccountProvider Provider => provider;

        public void Dispose()
        {
        }
    }

    private sealed class TestPrivateProvider(
        OpenPositionsObservation positions,
        AccountBalanceObservation balance)
        : IPrivateAccountProvider
    {
        public Task<ApiKeyAccessMetadataObservation> GetApiKeyAccessMetadataAsync(
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AccountBalanceObservation> GetWalletBalanceAsync(
            AccountType accountType,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(balance);

        public Task<OpenPositionsObservation> GetOpenPositionsAsync(
            MarketCategory category,
            string? symbol = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(positions);
    }

    private sealed class InvertedLogicalTimeCoordinator
    {
        public TaskCompletionSource<object?> EarlierReached { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource<object?> LaterCompleted { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class InvertedLogicalTimeEvaluationTransaction(
        IPositionEvaluationTransaction inner,
        InvertedLogicalTimeCoordinator coordinator,
        bool isEarlier) : IPositionEvaluationTransaction
    {
        public async Task ExecuteAsync(
            UserId userId,
            PositionId positionId,
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken = default,
            bool classifyCommitFailure = false)
        {
            if (isEarlier)
            {
                coordinator.EarlierReached.TrySetResult(null);
                await coordinator.LaterCompleted.Task.WaitAsync(cancellationToken);
                await inner.ExecuteAsync(
                    userId,
                    positionId,
                    operation,
                    cancellationToken, classifyCommitFailure);
                return;
            }

            try
            {
                await inner.ExecuteAsync(
                    userId,
                    positionId,
                    operation,
                    cancellationToken, classifyCommitFailure);
                coordinator.LaterCompleted.TrySetResult(null);
            }
            catch (Exception exception)
            {
                coordinator.LaterCompleted.TrySetException(exception);
                throw;
            }
        }
    }

    private sealed class FixedMarketSnapshotService(MarketSnapshot snapshot)
        : IMarketSnapshotService
    {
        public Task<MarketSnapshot> BuildSnapshotAsync(
            ExchangeId exchangeId,
            string symbol,
            MarketCategory category,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(snapshot);
    }

    private sealed class FixedPolicyProvider : IRecommendationPolicyDefinitionProvider
    {
        public ValueTask<PolicyDefinition> GetAsync(
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(PolicyDefinition.Default);
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
