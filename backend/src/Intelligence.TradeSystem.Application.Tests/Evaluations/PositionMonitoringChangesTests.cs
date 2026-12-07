using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;

namespace Intelligence.TradeSystem.Application.Tests.Evaluations;

public sealed class PositionMonitoringChangesTests
{
    private static readonly DateTimeOffset Settlement = new(2026, 12, 8, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Confirmed_comparison_fields_keep_their_stable_contract_codes()
    {
        AssessmentFieldComparison[] changed =
        [
            Field(AssessmentComparisonField.RecommendedAction, "Watch", "Hold"),
            Field(AssessmentComparisonField.AddDecision, "DoNotAdd", "AddAllowed"),
            Field(AssessmentComparisonField.RecommendationPriority, "Normal", "Critical"),
            Field(AssessmentComparisonField.Trend, "Bullish", "Bearish"),
            Field(AssessmentComparisonField.Support, "Outside", "Near"),
            Field(AssessmentComparisonField.Resistance, "Near", "Outside"),
            Field(AssessmentComparisonField.PortfolioRisk, "Allowed", "Blocked"),
            Field(AssessmentComparisonField.Liquidation, "Far", "Near"),
        ];
        var actual = PositionMonitoringChanges.Build(changed.Reverse().ToArray(), null, null);

        Assert.Collection(actual,
            value => Assert.Equal(new("recommendedAction", new("watch"), new("hold")), value),
            value => Assert.Equal(new("addDecision", new("doNotAdd"), new("addAllowed")), value),
            value => Assert.Equal(new("recommendationPriority", new("normal"), new("critical")), value),
            value => Assert.Equal(new("trend", new("bullish"), new("bearish")), value),
            value => Assert.Equal(new("support", new("outside"), new("near")), value),
            value => Assert.Equal(new("resistance", new("near"), new("outside")), value),
            value => Assert.Equal(new("portfolioRisk", new("allowed"), new("blocked")), value),
            value => Assert.Equal(new("liquidation", new("far"), new("near")), value));

        Assert.Empty(PositionMonitoringChanges.Build(
            [changed[0] with { Status = AssessmentComparisonStatus.Unchanged },
             changed[1] with { Status = AssessmentComparisonStatus.NotComparable }], null, null));
    }

    [Theory]
    [InlineData("continuous", true)]
    [InlineData("gap", false)]
    [InlineData("changed anchor", false)]
    [InlineData("changed period", false)]
    [InlineData("repeated settlement", false)]
    [InlineData("no baseline", false)]
    public void Funding_transition_requires_continuous_new_comparable_observations(string scenario, bool publishesFunding)
    {
        var baselineAt = Settlement.AddHours(-16);
        var baselineFunding = new PositionMonitoringFundingEvidence(
            baselineAt, 0.0005m, 480, "neutral", [new(baselineAt, 0.0005m)]);
        var current = new PositionMonitoringFundingEvidence(Settlement, 0.0011m, 480, "positiveExtreme",
            [new(baselineAt, 0.0005m), new(Settlement.AddHours(-8), 0.0006m), new(Settlement, 0.0011m)]);
        current = scenario switch
        {
            "gap" => current with { History = [current.History[0], current.History[2]] },
            "changed anchor" => current with
            {
                History = [new(baselineAt, 0.0007m), current.History[1], current.History[2]],
            },
            "changed period" => current with { PeriodMinutes = 240 },
            "repeated settlement" => current with { ObservedAt = baselineAt },
            _ => current,
        };
        var previous = scenario == "no baseline" ? null : Market(baselineFunding);
        var changes = PositionMonitoringChanges.Build(
            [Field(AssessmentComparisonField.Trend, "Bullish", "Bearish")], previous, Market(current));
        Assert.Equal(new("trend", new("bullish"), new("bearish")), changes[0]);
        if (publishesFunding)
        {
            Assert.Equal(2, changes.Count);
            Assert.Equal(new("funding", new("neutral", 0.0005m, baselineAt, 480),
                new("positiveExtreme", 0.0011m, Settlement, 480)), changes[1]);
        }
        else
        {
            Assert.Single(changes);
        }
    }

    private static AssessmentFieldComparison Field(AssessmentComparisonField field, string before, string after) =>
        new(field, AssessmentComparisonStatus.Changed, before, after, null);

    private static PositionMonitoringMarketEvidence Market(PositionMonitoringFundingEvidence funding) =>
        new(ExchangeId.Bybit, MarketCategory.Linear, "BTCUSDT", 1, null, funding);
}
