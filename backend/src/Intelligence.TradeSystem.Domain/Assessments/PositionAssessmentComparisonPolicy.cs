using Intelligence.TradeSystem.Domain.Decisions;

namespace Intelligence.TradeSystem.Domain.Assessments;

public static class PositionAssessmentComparisonPolicy
{
    public static IReadOnlyList<AssessmentFieldComparison> Compare(
        PositionAssessment previous,
        PositionAssessment current,
        AssessmentComparisonRules? previousRules,
        AssessmentComparisonRules currentRules,
        PublishedRecommendationState? previousRecommendation,
        PublishedRecommendationState? currentRecommendation,
        bool publishedRecommendation,
        bool lateEvaluation)
    {
        var before = previous.Result;
        var after = current.Result;
        var beforeRisk = before.PortfolioRisk;
        var afterRisk = after.PortfolioRisk;
        var temporal = lateEvaluation ? AssessmentComparisonReason.LateEvaluation : (AssessmentComparisonReason?)null;
        var sameRuleVersion = previous.RuleVersion == current.RuleVersion;
        var comparableLevelRules = sameRuleVersion && previousRules is not null &&
            previousRules.NearbyLevelDistancePercent == currentRules.NearbyLevelDistancePercent;
        var comparableLiquidationRules = sameRuleVersion && previousRules is not null &&
            previousRules.LiquidationDangerDistancePercent == currentRules.LiquidationDangerDistancePercent;
        var comparableRiskRules = sameRuleVersion &&
            beforeRisk.MinimumFreeCapitalPercent == afterRisk.MinimumFreeCapitalPercent &&
            beforeRisk.MaximumGrossExposureToEquityPercent == afterRisk.MaximumGrossExposureToEquityPercent &&
            beforeRisk.MaximumPositionConcentrationPercent == afterRisk.MaximumPositionConcentrationPercent;

        return
        [
            CompareField(AssessmentComparisonField.RecommendedAction, previousRecommendation?.Action,
                currentRecommendation?.Action, canChange: publishedRecommendation),
            CompareField(AssessmentComparisonField.AddDecision, previousRecommendation?.AddDecision,
                currentRecommendation?.AddDecision, canChange: publishedRecommendation),
            CompareField(AssessmentComparisonField.RecommendationPriority, previousRecommendation?.Priority,
                currentRecommendation?.Priority, canChange: publishedRecommendation),
            CompareField(AssessmentComparisonField.Trend, Trend(before), Trend(after),
                temporal, sameRuleVersion && before.Trend.Timeframe == after.Trend.Timeframe),
            CompareField(AssessmentComparisonField.Support, Level(previous, support: true), Level(current, support: true),
                temporal, comparableLevelRules),
            CompareField(AssessmentComparisonField.Resistance, Level(previous, support: false), Level(current, support: false),
                temporal, comparableLevelRules),
            CompareField(AssessmentComparisonField.PortfolioRisk, PortfolioRisk(before), PortfolioRisk(after),
                temporal, comparableRiskRules),
            CompareField(AssessmentComparisonField.Liquidation, Liquidation(before), Liquidation(after),
                temporal, comparableLiquidationRules)
        ];
    }

    private static AssessmentFieldComparison CompareField<T>(
        AssessmentComparisonField field,
        T? before,
        T? after,
        AssessmentComparisonReason? reason = null,
        bool compatibleRules = true,
        bool canChange = true)
        where T : struct, Enum
    {
        if (reason is null && (!before.HasValue || !after.HasValue))
            reason = AssessmentComparisonReason.MissingInput;
        if (reason is null && !compatibleRules)
            reason = AssessmentComparisonReason.IncompatibleRules;

        var status = reason.HasValue
            ? AssessmentComparisonStatus.NotComparable
            : canChange && !Nullable.Equals(before, after)
                ? AssessmentComparisonStatus.Changed
                : AssessmentComparisonStatus.Unchanged;
        return new(field, status, before?.ToString(), after?.ToString(), reason);
    }

    private static AssessmentTrendDirection? Trend(PositionAssessmentResult result) =>
        IsMarketComparable(result) && result.Trend.MarketTrend != AssessmentTrendDirection.Unknown &&
        string.Equals(result.Trend.Timeframe, "4h", StringComparison.OrdinalIgnoreCase)
            ? result.Trend.MarketTrend
            : null;

    private static AssessmentLevelProximity? Level(PositionAssessment assessment, bool support)
    {
        var result = assessment.Result;
        var level = support ? result.Levels.Support1 : result.Levels.Resistance1;
        if (!IsMarketComparable(result) || result.Levels.CurrentPrice is not > 0m || level is not > 0m)
            return null;

        var reason = support ? ReasonCode.SupportNearby : ReasonCode.ResistanceNearby;
        return assessment.ReasonCodes.Contains(reason) ? AssessmentLevelProximity.Near : AssessmentLevelProximity.Outside;
    }

    private static RiskIncreaseDecision? PortfolioRisk(PositionAssessmentResult result) =>
        !result.IsLegacy && result.DataQuality.Portfolio == AssessmentDataQuality.FreshCompleteReliable &&
        result.PortfolioRisk.MinimumFreeCapitalPercent.HasValue &&
        result.PortfolioRisk.MaximumGrossExposureToEquityPercent.HasValue &&
        result.PortfolioRisk.MaximumPositionConcentrationPercent.HasValue
            ? result.PortfolioRisk.PolicyDecision
            : null;

    private static AssessmentLiquidationState? Liquidation(PositionAssessmentResult result) =>
        IsMarketComparable(result) && result.CurrentPrice > 0m && result.Liquidation.LiquidationPrice > 0m &&
        result.Liquidation.State is AssessmentLiquidationState.Far or AssessmentLiquidationState.Near
            ? result.Liquidation.State
            : null;

    private static bool IsMarketComparable(PositionAssessmentResult result) =>
        !result.IsLegacy && result.DataQuality.Market == AssessmentDataQuality.FreshCompleteReliable;

    private enum AssessmentLevelProximity
    {
        Outside,
        Near
    }
}