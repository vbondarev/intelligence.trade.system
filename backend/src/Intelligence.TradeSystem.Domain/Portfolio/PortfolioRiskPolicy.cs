using Intelligence.TradeSystem.Domain.Decisions;

namespace Intelligence.TradeSystem.Domain.Portfolio;

/// <summary>
/// Детерминированная политика текущих портфельных ограничений.
/// Allowed означает только отсутствие запрета на уровне портфеля, а не рекомендацию сделки.
/// </summary>
public static class PortfolioRiskPolicy
{
    public static RiskIncreasePolicyResult EvaluateRiskIncrease(
        PortfolioState state,
        PortfolioRiskPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(state);
        return EvaluateRiskIncrease(state.IsComplete, state.IsFresh, state.FreeCapitalPercent,
            state.GrossExposureToEquityPercent, state.LargestPositionConcentrationPercent, settings);
    }

    public static RiskIncreasePolicyResult EvaluateRiskIncrease(
        bool isComplete,
        bool isFresh,
        decimal? freeCapitalPercent,
        decimal? grossExposureToEquityPercent,
        decimal? largestPositionConcentrationPercent,
        PortfolioRiskPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var reasons = new List<ReasonCode>();
        if (!isComplete)
            reasons.Add(ReasonCode.PortfolioDataIncomplete);
        if (!isFresh)
            reasons.Add(ReasonCode.PortfolioDataStale);
        if (freeCapitalPercent < settings.MinimumFreeCapitalPercent)
            reasons.Add(ReasonCode.InsufficientFreeCapital);
        if (grossExposureToEquityPercent > settings.MaximumGrossExposureToEquityPercent)
            reasons.Add(ReasonCode.GrossExposureLimitExceeded);
        if (largestPositionConcentrationPercent > settings.MaximumPositionConcentrationPercent)
            reasons.Add(ReasonCode.ConcentrationLimitExceeded);

        if (reasons.Count == 0)
            return RiskIncreasePolicyResult.Allowed();

        return RiskIncreasePolicyResult.Blocked(reasons);
    }
}
