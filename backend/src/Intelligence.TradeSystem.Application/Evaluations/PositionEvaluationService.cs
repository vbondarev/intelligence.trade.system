using Intelligence.TradeSystem.Application.Accounts;
using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Application.Recommendations;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Recommendations;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.Application.Evaluations;

/// <summary>
/// Координирует ручную и фоновую оценку позиции без синхронизации с private API биржи.
/// </summary>
public sealed class PositionEvaluationService(
    IPositionRepository positionRepository,
    IExchangeAccountRepository exchangeAccountRepository,
    IPortfolioStateRepository portfolioStateRepository,
    IPositionAssessmentRepository positionAssessmentRepository,
    IRecommendationRepository recommendationRepository,
    IMarketSnapshotService marketSnapshotService,
    IRecommendationPolicyDefinitionProvider policyDefinitionProvider,
    IPositionAssessmentService positionAssessmentService,
    RecommendationService recommendationService,
    IPositionEvaluationTransaction evaluationTransaction,
    IPositionAssessmentComparisonStore comparisonStore,
    IApplicationEventOutbox applicationEventOutbox,
    PositionEvaluationPolicySettings policySettings,
    TimeProvider timeProvider)
{
    public async Task<PositionEvaluationReadResult> GetAsync(
        UserId userId,
        PositionId positionId,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        EnsurePositionId(positionId);

        var position = await positionRepository.GetByIdAsync(
            userId,
            positionId,
            cancellationToken);
        if (position is null)
            return PositionEvaluationReadResult.NotFound();

        var assessment = await positionAssessmentRepository.GetLatestForPositionAsync(
            userId,
            positionId,
            cancellationToken);
        if (assessment is null)
            return PositionEvaluationReadResult.NotEvaluated();

        var recommendation = await recommendationRepository.GetCurrentForPositionAsync(
            userId,
            positionId,
            cancellationToken);
        var currentRecommendation = recommendation is { } candidate &&
            candidate.Value.Status is RecommendationStatus.Active or RecommendationStatus.Acknowledged &&
            timeProvider.GetUtcNow() < candidate.Value.ValidUntil
            ? candidate.Value
            : null;

        return PositionEvaluationReadResult.Found(
            new PositionEvaluationSnapshot(assessment, currentRecommendation));
    }

    public async Task<PositionEvaluationResult> EvaluateAsync(
        UserId userId,
        PositionId positionId,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        EnsurePositionId(positionId);

        var position = await positionRepository.GetByIdAsync(
            userId,
            positionId,
            cancellationToken);
        if (position is null)
            return PositionEvaluationResult.NotFound();

        if (position.Value.TrackingState == PositionTrackingState.Closed)
        {
            return PositionEvaluationResult.NotEvaluable(
                PositionEvaluationNotEvaluableReason.ClosedPosition);
        }

        var account = await exchangeAccountRepository.GetByIdAsync(
            userId,
            position.Value.ExchangePositionKey.ExchangeAccountId,
            cancellationToken);
        if (account is null)
        {
            return PositionEvaluationResult.NotEvaluable(
                PositionEvaluationNotEvaluableReason.PortfolioUnavailable);
        }

        return await EvaluatePreparedAsync(userId, position, account, null, cancellationToken);
    }

    public async Task<ScheduledPositionEvaluationResult> EvaluateScheduledAsync(
        UserId userId,
        PositionId positionId,
        IPositionEvaluationScheduleCommit schedule,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        EnsurePositionId(positionId);
        ArgumentNullException.ThrowIfNull(schedule);

        var position = await positionRepository.GetByIdAsync(userId, positionId, cancellationToken);
        if (position is null || position.Value.TrackingState == PositionTrackingState.Closed)
            return new(ScheduledPositionEvaluationOutcome.Excluded);

        var account = await exchangeAccountRepository.GetByIdAsync(
            userId, position.Value.ExchangePositionKey.ExchangeAccountId, cancellationToken);
        if (account is null ||
            account.Value.ConnectionStatus == ExchangeAccountConnectionStatus.Disabled ||
            account.Value.ExchangeId != ExchangeId.Bybit ||
            position.Value.MarketCategory is not (MarketCategory.Spot or MarketCategory.Linear or MarketCategory.Inverse))
        {
            return new(ScheduledPositionEvaluationOutcome.Excluded);
        }

        if (position.Value.TrackingState is PositionTrackingState.Stale or PositionTrackingState.Unknown)
            return new(ScheduledPositionEvaluationOutcome.Deferred);

        try
        {
            var result = await EvaluatePreparedAsync(userId, position, account, schedule, cancellationToken);
            return result.Outcome == PositionEvaluationOutcome.Succeeded
                ? new(ScheduledPositionEvaluationOutcome.Succeeded)
                : new(ScheduledPositionEvaluationOutcome.Failed, result.NotEvaluableReason);
        }
        catch (EarlyReasonUnavailableException)
        {
            return new(ScheduledPositionEvaluationOutcome.Excluded);
        }
        catch (MarketDataUnavailableException)
        {
            return new(ScheduledPositionEvaluationOutcome.Failed, Failure: ScheduledPositionEvaluationFailure.MarketUnavailable);
        }
        catch (ConcurrencyConflictException)
        {
            return new(ScheduledPositionEvaluationOutcome.Failed, Failure: ScheduledPositionEvaluationFailure.ConcurrencyConflict);
        }
        catch (ScheduleLeaseLostException)
        {
            return new(ScheduledPositionEvaluationOutcome.Failed, Failure: ScheduledPositionEvaluationFailure.LeaseLost);
        }
    }

    private async Task<PositionEvaluationResult> EvaluatePreparedAsync(
        UserId userId,
        Versioned<Position> position,
        Versioned<ExchangeAccount> account,
        IPositionEvaluationScheduleCommit? schedule,
        CancellationToken cancellationToken)
    {
        var positionId = position.Value.Id;
        var preflight = schedule as IPositionEvaluationSchedulePreflight;
        var versionedPortfolio = preflight is null
            ? null
            : await portfolioStateRepository.GetLatestVersionedAsync(userId, account.Value.Id, cancellationToken);
        var portfolio = preflight is null
            ? await portfolioStateRepository.GetLatestAsync(userId, account.Value.Id, cancellationToken)
            : versionedPortfolio?.State;
        var portfolioMatches = portfolio is not null && HasConsistentPortfolioPosition(position.Value, portfolio);
        if (preflight is not null &&
            !await preflight.StartAsync(userId, position, account, versionedPortfolio, portfolioMatches, cancellationToken))
        {
            throw new EarlyReasonUnavailableException();
        }

        if (portfolio is null)
        {
            return PositionEvaluationResult.NotEvaluable(
                PositionEvaluationNotEvaluableReason.PortfolioUnavailable);
        }

        if (!portfolioMatches)
        {
            return PositionEvaluationResult.NotEvaluable(
                PositionEvaluationNotEvaluableReason.PortfolioInconsistent);
        }

        var policyDefinition = await policyDefinitionProvider.GetAsync(cancellationToken);
        var market = await marketSnapshotService.BuildSnapshotAsync(
            account.Value.ExchangeId,
            position.Value.ExchangePositionKey.InstrumentId.Value!,
            position.Value.MarketCategory,
            cancellationToken);

        var asOf = TimestampCanonicalizer.ToUtcMicroseconds(timeProvider.GetUtcNow());
        if (asOf < position.Value.LastObservedAt ||
            asOf < portfolio.CalculatedAt ||
            asOf < market.CapturedAtUtc)
        {
            return PositionEvaluationResult.NotEvaluable(
                PositionEvaluationNotEvaluableReason.TemporalInconsistency);
        }

        var portfolioQuality = ResolvePortfolioQuality(portfolio, asOf);
        var inputVersions = new PositionAssessmentInputVersions(
            position.Value.Id,
            account.Value.Id,
            position.Value.ExchangePositionKey.InstrumentId,
            position.Value.LastObservedAt,
            portfolio.CalculatedAt,
            market.CapturedAtUtc,
            policyDefinition.Identity);
        var input = new PositionAssessmentInput(
            position.Value,
            market,
            portfolio,
            policySettings.PortfolioRisk,
            inputVersions,
            AssessmentDataQuality.FreshCompleteReliable,
            portfolioQuality,
            asOf,
            policySettings.AssessmentRules,
            portfolio.IsFreshAt(asOf));
        var assessment = positionAssessmentService.Assess(input);

        PositionAssessment? persistedAssessment = null;
        Recommendation? returnedRecommendation = null;
        await evaluationTransaction.ExecuteAsync(
            userId,
            positionId,
            async persistenceCancellationToken =>
            {
                var replay = await comparisonStore.GetAsync(userId, positionId, assessment.Id, persistenceCancellationToken);
                if (replay is not null)
                {
                    var original = await ReadRepeatedAssessmentAsync(
                        userId, assessment, persistenceCancellationToken);
                    persistedAssessment = original;
                    if (replay.Comparison.ReturnedRecommendationId is { } id)
                    {
                        var stored = await recommendationRepository.GetByIdAsync(
                            userId, RecommendationId.FromGuid(id), persistenceCancellationToken);
                        if (stored is null || stored.Value.PositionId != positionId)
                            throw new ConcurrencyConflictException("The saved recommendation is not available for the repeated evaluation.");

                        returnedRecommendation = stored.Value;
                    }

                    return;
                }

                var lockedPosition = await positionRepository.GetByIdAsync(
                    userId,
                    positionId,
                    persistenceCancellationToken);
                if (lockedPosition is null || lockedPosition.Version != position.Version)
                {
                    throw new ConcurrencyConflictException(
                        "The position evaluation snapshot became stale before persistence.");
                }

                var lockedAccount = await exchangeAccountRepository.GetByIdAsync(
                    userId,
                    account.Value.Id,
                    persistenceCancellationToken);
                if (lockedAccount is null ||
                    lockedAccount.Value.ConnectionStatus == ExchangeAccountConnectionStatus.Disabled ||
                    lockedAccount.Value.ExchangeId != account.Value.ExchangeId ||
                    lockedAccount.Value.ProviderIdentity != account.Value.ProviderIdentity)
                {
                    throw new ConcurrencyConflictException(
                        "The exchange account evaluation snapshot became stale before persistence.");
                }

                var lockedVersionedPortfolio = preflight is null
                    ? null
                    : await portfolioStateRepository.GetLatestVersionedAsync(userId, account.Value.Id, persistenceCancellationToken);
                var lockedPortfolio = preflight is null
                    ? await portfolioStateRepository.GetLatestAsync(userId, account.Value.Id, persistenceCancellationToken)
                    : lockedVersionedPortfolio?.State;
                if (lockedPortfolio is null ||
                    lockedVersionedPortfolio?.Id != versionedPortfolio?.Id ||
                    !HasSameEvaluationInputs(portfolio, lockedPortfolio) ||
                    !HasConsistentPortfolioPosition(lockedPosition.Value, lockedPortfolio))
                {
                    throw new ConcurrencyConflictException(
                        "The portfolio evaluation snapshot became stale before persistence.");
                }

                if (schedule is not null &&
                    !await schedule.LockOwnedLeaseAsync(userId, positionId, persistenceCancellationToken))
                {
                    throw new ScheduleLeaseLostException();
                }

                var baseline = await comparisonStore.GetBaselineAsync(userId, positionId, persistenceCancellationToken);
                await positionAssessmentRepository.SaveAsync(
                    userId,
                    assessment,
                    persistenceCancellationToken);

                persistedAssessment = await positionAssessmentRepository.GetByIdAsync(
                    userId,
                    assessment.Id,
                    persistenceCancellationToken) ?? throw new InvalidOperationException(
                    "The persisted position assessment could not be reloaded.");

                var recommendationResult = await recommendationService.CreateAsync(
                    userId,
                    persistedAssessment,
                    policyDefinition,
                    asOf,
                    persistenceCancellationToken);

                returnedRecommendation = recommendationResult.Recommendation;
                var comparison = BuildComparison(baseline, persistedAssessment, input, recommendationResult);
                await comparisonStore.SaveAsync(userId, positionId, persistedAssessment.Id, comparison,
                    persistenceCancellationToken);

                if (comparison.MonitoringChanges is { } monitoring &&
                    comparison.PreviousAssessmentId is { } previousAssessmentId)
                {
                    await applicationEventOutbox.AddAsync(
                        new PositionMonitoringRecordedEventV1(
                            Guid.NewGuid(), persistedAssessment.CreatedAt, userId.Value, positionId.Value,
                            persistedAssessment.Id.Value, previousAssessmentId.Value, monitoring.Changes),
                        persistenceCancellationToken);
                }

                await applicationEventOutbox.AddAsync(
                    new PositionEvaluationUpdatedEventV1(
                        Guid.NewGuid(),
                        asOf,
                        userId.Value,
                        positionId.Value),
                    persistenceCancellationToken);

                if (schedule is not null)
                    await schedule.CompleteSuccessAsync(persistenceCancellationToken);
            },
            cancellationToken,
            classifyCommitFailure: schedule is not null);

        if (persistedAssessment is null)
        {
            throw new InvalidOperationException(
                "The evaluation persistence boundary completed without an evaluation result.");
        }

        return PositionEvaluationResult.Succeeded(
            new PositionEvaluationSnapshot(
                persistedAssessment,
                returnedRecommendation));
    }

    private async Task<PositionAssessment> ReadRepeatedAssessmentAsync(
        UserId userId, PositionAssessment assessment, CancellationToken cancellationToken)
    {
        var existing = await positionAssessmentRepository.GetByIdAsync(userId, assessment.Id, cancellationToken);
        if (existing is null ||
            existing.InputVersions != assessment.InputVersions ||
            existing.RuleVersion != assessment.RuleVersion ||
            existing.CreatedAt != assessment.CreatedAt ||
            existing.ValidUntil != assessment.ValidUntil ||
            existing.PortfolioRiskDecision != assessment.PortfolioRiskDecision ||
            existing.Result != assessment.Result ||
            !existing.ReasonCodes.SequenceEqual(assessment.ReasonCodes))
        {
            throw new ConcurrencyConflictException("A different evaluation already uses this assessment identity.");
        }

        return existing;
    }

    private static StoredPositionAssessmentComparison BuildComparison(
        PositionAssessmentComparisonBaseline? baseline,
        PositionAssessment assessment,
        PositionAssessmentInput input,
        RecommendationApplicationResult recommendation)
    {
        var rules = AssessmentComparisonRules.From(input.Rules);
        var marketEvidence = CaptureMarketEvidence(input, assessment);
        var returned = recommendation.Recommendation;
        var publishedState = returned is null ? baseline?.Recommendation : PublishedRecommendationState.From(returned);
        var lateEvaluation = baseline is not null &&
            (assessment.CreatedAt < baseline.LatestCreatedAt || baseline.Assessment.CreatedAt < baseline.LatestCreatedAt);
        IReadOnlyList<AssessmentFieldComparison> fields = baseline is null
            ? []
            : PositionAssessmentComparisonPolicy.Compare(
                baseline.Assessment,
                assessment,
                baseline.Rules ?? MatchHistoricalRules(baseline.Assessment, input, rules),
                rules,
                baseline.Recommendation,
                publishedState,
                recommendation.Kind == RecommendationApplicationResultKind.Published,
                lateEvaluation,
                baseline.MarketEvidence,
                marketEvidence);
        var monitoringEvidence = input.MarketSnapshot.MarketMonitoringEvidence;
        var comparableMarket = !lateEvaluation && baseline is not null &&
            assessment.InputVersions.MarketCapturedAt > baseline.Assessment.InputVersions.MarketCapturedAt;
        var monitoringChanges = PositionMonitoringChanges.Build(fields,
            comparableMarket ? baseline?.MonitoringEvidence : null, monitoringEvidence);
        return new(baseline?.Assessment.Id, new(rules, publishedState, returned?.Id.Value, fields, marketEvidence),
            monitoringEvidence,
            monitoringChanges.Count > 0 ? assessment.CreatedAt : null,
            monitoringChanges.Count > 0
                ? new(PositionMonitoringChangesDocument.CurrentSchemaVersion, monitoringChanges)
                : null);
    }

    private static AssessmentMarketEvidence CaptureMarketEvidence(PositionAssessmentInput input, PositionAssessment assessment)
    {
        if (input.MarketDataQuality != AssessmentDataQuality.FreshCompleteReliable || assessment.Result.IsLegacy)
            return new(false, false, false);

        var snapshot = input.MarketSnapshot;
        var h4 = snapshot.H4;
        var diagnostics = snapshot.IndicatorDiagnostics.Concat(h4.IndicatorDiagnostics);
        var invalidCandles = false;
        var invalidTrend = false;
        foreach (var diagnostic in diagnostics)
        {
            if (!string.Equals(diagnostic.Timeframe, h4.Timeframe, StringComparison.OrdinalIgnoreCase))
                continue;

            invalidCandles |= diagnostic.Indicator.StartsWith("kline.", StringComparison.Ordinal);
            invalidTrend |= diagnostic.Indicator is "ema20" or "ema50" or "ema200";
        }

        return new(!invalidCandles && !invalidTrend && h4.Trend != MarketTrend.Unknown,
            !invalidCandles, assessment.Result.CurrentPrice > 0m);
    }

    private static AssessmentComparisonRules? MatchHistoricalRules(
        PositionAssessment assessment, PositionAssessmentInput input, AssessmentComparisonRules rules)
    {
        if (assessment.Result.IsLegacy || assessment.RuleVersion != input.Rules.Version)
            return null;

        var expected = PositionAssessmentConfigurationIdentity.Compose(
            assessment.InputVersions.BasePolicyConfigurationIdentity,
            input.PortfolioRiskPolicySettings,
            input.Rules,
            assessment.Result.DataQuality.Market,
            assessment.Result.DataQuality.Portfolio);
        return expected == assessment.PolicyConfigurationIdentity ? rules : null;
    }

    private sealed class EarlyReasonUnavailableException : Exception;

    private sealed class ScheduleLeaseLostException : Exception;

    private static bool HasConsistentPortfolioPosition(
        Position position,
        PortfolioState portfolio)
    {
        if (portfolio.ExchangeAccountId != position.ExchangePositionKey.ExchangeAccountId)
            return false;

        var matchingPositions = portfolio.Positions
            .Where(candidate => candidate.PositionId == position.Id)
            .ToArray();
        if (matchingPositions.Length != 1)
            return false;

        var portfolioPosition = matchingPositions[0];
        return portfolioPosition.ExchangePositionKey == position.ExchangePositionKey &&
            portfolioPosition.MarketCategory == position.MarketCategory &&
            portfolioPosition.PositionSide == position.ExchangePositionKey.PositionSide &&
            portfolioPosition.TrackingState == position.TrackingState &&
            portfolioPosition.Size == position.Size &&
            portfolioPosition.PositionValue == position.PositionValue &&
            portfolioPosition.UnrealizedPnl == position.UnrealizedPnl &&
            portfolioPosition.AverageEntryPrice == position.AverageEntryPrice &&
            portfolioPosition.MarkPrice == position.MarkPrice &&
            portfolioPosition.LiquidationPrice == position.LiquidationPrice &&
            portfolioPosition.Leverage == position.Leverage &&
            portfolioPosition.LastObservedAt == position.LastObservedAt;
    }

    private static bool HasSameEvaluationInputs(
        PortfolioState expected,
        PortfolioState actual) =>
        expected.ExchangeAccountId == actual.ExchangeAccountId &&
        expected.CalculatedAt == actual.CalculatedAt &&
        expected.StaleAfter == actual.StaleAfter &&
        expected.PositionsFullyReconciled == actual.PositionsFullyReconciled &&
        expected.IsComplete == actual.IsComplete &&
        expected.IsFresh == actual.IsFresh &&
        expected.Capital == actual.Capital &&
        expected.Positions
            .OrderBy(position => position.PositionId.Value)
            .SequenceEqual(actual.Positions.OrderBy(position => position.PositionId.Value));

    private static AssessmentDataQuality ResolvePortfolioQuality(
        PortfolioState portfolio,
        DateTimeOffset asOf)
    {
        var quality = AssessmentDataQuality.FreshCompleteReliable;

        if (!portfolio.IsComplete || !portfolio.PositionsFullyReconciled)
            quality = MaxQuality(quality, AssessmentDataQuality.Partial);

        if (portfolio.Positions.Any(position =>
                position.TrackingState == PositionTrackingState.Stale) ||
            !portfolio.IsFreshAt(asOf))
        {
            quality = MaxQuality(quality, AssessmentDataQuality.Stale);
        }

        if (!portfolio.Capital.ObservedAt.HasValue ||
            portfolio.Positions.Any(position =>
                position.TrackingState == PositionTrackingState.Unknown))
        {
            quality = MaxQuality(quality, AssessmentDataQuality.Uncertain);
        }

        return quality;
    }

    private static AssessmentDataQuality MaxQuality(
        AssessmentDataQuality first,
        AssessmentDataQuality second) =>
        (AssessmentDataQuality)Math.Max((int)first, (int)second);

    private static void EnsureUserId(UserId userId)
    {
        if (userId == default)
            throw new ArgumentException("UserId must be initialized.", nameof(userId));
    }

    private static void EnsurePositionId(PositionId positionId)
    {
        if (positionId == default)
            throw new ArgumentException("PositionId must be initialized.", nameof(positionId));
    }
}
