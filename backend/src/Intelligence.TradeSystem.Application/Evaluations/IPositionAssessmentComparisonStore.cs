using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.Application.Evaluations;

public sealed record StoredPositionAssessmentComparison(
    PositionAssessmentId? PreviousAssessmentId,
    PositionAssessmentComparison Comparison,
    PositionMonitoringMarketEvidence? MonitoringEvidence = null,
    DateTimeOffset? MonitoringOccurredAt = null,
    PositionMonitoringChangesDocument? MonitoringChanges = null);

public sealed record PositionAssessmentComparisonBaseline(
    PositionAssessment Assessment,
    DateTimeOffset LatestCreatedAt,
    AssessmentComparisonRules? Rules,
    PublishedRecommendationState? Recommendation,
    AssessmentMarketEvidence? MarketEvidence = null,
    PositionMonitoringMarketEvidence? MonitoringEvidence = null);

public interface IPositionAssessmentComparisonStore
{
    Task<StoredPositionAssessmentComparison?> GetAsync(
        UserId userId,
        PositionId positionId,
        PositionAssessmentId assessmentId,
        CancellationToken cancellationToken = default);

    Task<PositionAssessmentComparisonBaseline?> GetBaselineAsync(
        UserId userId,
        PositionId positionId,
        CancellationToken cancellationToken);

    Task SaveAsync(
        UserId userId,
        PositionId positionId,
        PositionAssessmentId assessmentId,
        StoredPositionAssessmentComparison comparison,
        CancellationToken cancellationToken);
}