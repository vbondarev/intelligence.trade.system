using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Realtime.State;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;
using Xunit;

namespace Intelligence.TradeSystem.Application.Tests.Evaluations;

public sealed class PositionEvaluationTriggersTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("Size", true)]
    [InlineData("Entry", true)]
    [InlineData("Leverage", true)]
    [InlineData("Liquidation", true)]
    [InlineData("TakeProfit", true)]
    [InlineData("StopLoss", true)]
    [InlineData("TrailingStop", true)]
    [InlineData("BreakEven", false)]
    [InlineData("MarkPrice", false)]
    [InlineData("Pnl", false)]
    [InlineData("Same", false)]
    public void Lifecycle_filter_uses_only_agreed_fields(string field, bool expected)
    {
        var before = new PositionStateEventPayloadV1(1m, 100m, 100m, 2m, 100m, 101m, 50m, 0m, 150m, 80m, 5m);
        var after = field switch
        {
            "Size" => before with { Size = 2m },
            "Entry" => before with { AverageEntryPrice = 120m },
            "Leverage" => before with { Leverage = 1m },
            "Liquidation" => before with { LiquidationPrice = 40m },
            "TakeProfit" => before with { TakeProfit = null },
            "StopLoss" => before with { StopLoss = null },
            "TrailingStop" => before with { TrailingStop = null },
            "BreakEven" => before with { BreakEvenPrice = 110m },
            "MarkPrice" => before with { MarkPrice = 110m },
            "Pnl" => before with { UnrealizedPnl = 10m },
            _ => before,
        };
        var change = new PositionChangedEventV1(Guid.NewGuid(), Now, Guid.NewGuid(), Guid.NewGuid(),
            ExchangeId.Bybit, Guid.NewGuid(), 2, "BTCUSDT", MarketCategory.Linear, PositionSide.Long, 0,
            Now, Now, null, PositionChangeKind.Updated, default, PositionTrackingState.Active, before, after);

        Assert.Equal(expected, PositionEvaluationTriggers.IsLifecycleTrigger(change));
        Assert.True(PositionEvaluationTriggers.IsLifecycleTrigger(change with
        {
            PositionChangeKind = PositionChangeKind.Increased,
            PositionChangeCause = PositionChangeCause.ObservationRestored,
        }));
        Assert.False(PositionEvaluationTriggers.IsLifecycleTrigger(change with
        {
            TrackingStateAfter = PositionTrackingState.Unknown,
        }));
    }

    [Theory]
    [InlineData(PositionSide.Long, 51, 0, true)]
    [InlineData(PositionSide.Long, 80, 0, false)]
    [InlineData(PositionSide.Short, 49, 0, true)]
    [InlineData(PositionSide.Short, 40, 0, false)]
    [InlineData(PositionSide.Long, 51, 5, null)]
    [InlineData(PositionSide.Long, 51, -1, null)]
    [InlineData(PositionSide.Long, 49, 0, null)]
    public void Liquidation_zones_share_threshold_and_check_side_and_freshness(
        PositionSide side, int priceValue, int ageSeconds, bool? expected)
    {
        var input = new PositionEvaluationMarketInput(PositionId.New(), ExchangeAccountId.New(),
            InstrumentId.From("BTCUSDT"), side, MarketCategory.Linear, SettlementAsset.From("USDT"),
            PositionTrackingState.Active, 1m, 50m);
        var price = new MarketMarkPrice
        {
            Exchange = ExchangeId.Bybit,
            Category = MarketCategory.Linear,
            Symbol = input.Instrument,
            MarkPrice = priceValue,
            ObservedAt = Now.AddSeconds(-ageSeconds),
            ReceivedAt = Now,
            Source = MarketMarkPriceSource.PublicTicker,
        };

        var zones = PositionEvaluationTriggers.GetMarketZones(input, price, null, PositionAssessmentRules.Default, 1m, Now);
        Assert.Equal(expected, zones.Liquidation);
        Assert.Null(zones.AdverseMove);
        Assert.Null(PositionEvaluationTriggers.GetMarketZones(input with { Category = MarketCategory.Inverse },
            price, null, PositionAssessmentRules.Default, 1m, Now).Liquidation);
    }
}
