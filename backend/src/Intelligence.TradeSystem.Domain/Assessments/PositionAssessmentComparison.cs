using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Recommendations;

namespace Intelligence.TradeSystem.Domain.Assessments;

public enum AssessmentComparisonField
{
    RecommendedAction,
    AddDecision,
    RecommendationPriority,
    Trend,
    Support,
    Resistance,
    PortfolioRisk,
    Liquidation
}

public enum AssessmentComparisonStatus
{
    Unchanged,
    Changed,
    NotComparable
}

public enum AssessmentComparisonReason
{
    MissingInput,
    IncompatibleRules,
    LateEvaluation
}

public sealed record AssessmentFieldComparison(
    AssessmentComparisonField Field,
    AssessmentComparisonStatus Status,
    string? Before,
    string? After,
    AssessmentComparisonReason? Reason);

public sealed record PublishedRecommendationState(
    Guid Id,
    PositionAction Action,
    AddDecision AddDecision,
    RecommendationPriority? Priority)
{
    public static PublishedRecommendationState From(Recommendation recommendation) =>
        new(recommendation.Id.Value, recommendation.RecommendedAction, recommendation.AddDecision,
            recommendation.Priority);
}

public sealed record AssessmentComparisonRules(
    string Version,
    decimal NearbyLevelDistancePercent,
    decimal LiquidationDangerDistancePercent)
{
    public static AssessmentComparisonRules From(PositionAssessmentRules rules) =>
        new(rules.Version.Value!, rules.NearbyLevelDistancePercent, rules.LiquidationDangerDistancePercent);
}

public sealed record AssessmentMarketEvidence(bool Trend, bool Levels, bool Price);

public sealed record PositionAssessmentComparison(
    AssessmentComparisonRules Rules,
    PublishedRecommendationState? PublishedRecommendation,
    Guid? ReturnedRecommendationId,
    IReadOnlyList<AssessmentFieldComparison> Fields,
    AssessmentMarketEvidence? MarketEvidence = null);