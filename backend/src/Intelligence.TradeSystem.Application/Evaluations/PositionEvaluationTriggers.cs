using Intelligence.TradeSystem.Application.Assessments;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Realtime.State;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;

namespace Intelligence.TradeSystem.Application.Evaluations;

public readonly record struct PositionEvaluationMarketInput(
    PositionId PositionId, ExchangeAccountId AccountId, InstrumentId Instrument,
    PositionSide Side, MarketCategory Category, SettlementAsset Settlement,
    PositionTrackingState Tracking, decimal Size, decimal? LiquidationPrice)
{
    public static PositionEvaluationMarketInput From(Position position) =>
        new(position.Id, position.ExchangePositionKey.ExchangeAccountId, position.ExchangePositionKey.InstrumentId,
            position.ExchangePositionKey.PositionSide, position.MarketCategory, position.SettlementAsset,
            position.TrackingState, position.Size, position.LiquidationPrice);
}

public static class PositionEvaluationTriggers
{
    public static bool IsLifecycleTrigger(PositionChangedEventV1 change)
    {
        if (change.TrackingStateAfter != PositionTrackingState.Active)
            return false;
        if (change.PositionChangeCause == PositionChangeCause.ObservationRestored)
            return true;

        var before = change.Before;
        var after = change.After;
        return before is not null &&
            (before.Size != after.Size || before.AverageEntryPrice != after.AverageEntryPrice ||
             before.Leverage != after.Leverage || before.LiquidationPrice != after.LiquidationPrice ||
             before.TakeProfit != after.TakeProfit || before.StopLoss != after.StopLoss ||
             before.TrailingStop != after.TrailingStop);
    }

    public static (bool? Liquidation, bool? AdverseMove) GetMarketZones(
        PositionEvaluationMarketInput position, MarketMarkPrice? price, PositionAssessment? latestAssessment,
        PositionAssessmentRules rules, decimal atrMultiplier, DateTimeOffset asOf)
    {
        if (price is null || price.Symbol != position.Instrument || price.Category != position.Category ||
            position.Tracking != PositionTrackingState.Active ||
            position.Side is not (PositionSide.Long or PositionSide.Short) ||
            MarketValuationProjection.Project(price.Exchange, position.Category,
                position.Settlement, position.Size, position.Tracking, price, asOf)
                .FreshnessStatus != MarketValuationFreshnessStatus.Fresh)
        {
            return (null, null);
        }

        var liquidation = PositionAssessmentFeatureCalculator.BuildLiquidation(
            position.LiquidationPrice, price.MarkPrice, position.Side, rules).State;
        return (liquidation switch
        {
            AssessmentLiquidationState.Near => true,
            AssessmentLiquidationState.Far => false,
            _ => null,
        }, IsAdverseMove(position, price.MarkPrice, latestAssessment, atrMultiplier, asOf));
    }

    private static bool? IsAdverseMove(
        PositionEvaluationMarketInput position, decimal price, PositionAssessment? assessment, decimal multiplier, DateTimeOffset asOf)
    {
        if (assessment is null || !assessment.IsValidAt(asOf) || assessment.PositionId != position.PositionId ||
            assessment.InputVersions.ExchangeAccountId != position.AccountId ||
            assessment.InputVersions.InstrumentId != position.Instrument ||
            assessment.Result.PositionSide != position.Side ||
            assessment.Result.CurrentPrice is not > 0m ||
            assessment.Result.Volatility is not { IsReliable: true, IsFallback: false, Atr14: > 0m })
        {
            return null;
        }

        var reference = assessment.Result.CurrentPrice.Value;
        var distance = position.Side == PositionSide.Long ? reference - price : price - reference;
        return distance >= assessment.Result.Volatility.Atr14!.Value * multiplier;
    }
}
