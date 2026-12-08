using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.MarketIntelligence.Analysis.Assemblers;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.MarketIntelligence.Tests.Analysis.Assemblers;

public sealed class PositionMonitoringEvidenceAssemblerTests
{
    private static readonly DateTimeOffset Latest = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private const string Symbol = "BTCUSDT";

    [Theory]
    [InlineData(101, 1, "neutral")]
    [InlineData(99, -1, "neutral")]
    [InlineData(102, 2, "rising")]
    [InlineData(98, -2, "falling")]
    [InlineData(0, -100, "falling")]
    public void Open_interest_uses_rounded_hourly_change_with_inclusive_neutral_edges(
        int volume, int change, string state)
    {
        var evidence = Assemble(openInterest:
            [Oi(Latest, volume) with { IsZeroConfirmed = volume == 0 }, Oi(Latest.AddHours(-1), 100m)]);

        var actual = Assert.IsType<PositionMonitoringOpenInterestEvidence>(evidence?.OpenInterest);
        Assert.Equal((decimal)change, actual.Value);
        Assert.Equal(state, actual.State);
        Assert.Equal(Latest, actual.ObservedAt);
        Assert.Equal(Latest.AddHours(-1), actual.BaselineObservedAt);
    }

    [Fact]
    public void Open_interest_chooses_earlier_tie_within_tolerance_and_ignores_future_and_wrong_instrument()
    {
        var evidence = Assemble(openInterest:
            [
                Oi(Latest.AddMinutes(-55), 105m),
                Oi(Latest.AddMinutes(1), 200m),
                Oi(Latest, 102m),
                Oi(Latest.AddMinutes(-65), 100m),
                Oi(Latest, 0m) with { Symbol = "ETHUSDT" },
                Oi(Latest, 102m),
            ], capturedAt: Latest);

        Assert.Equal(Latest.AddMinutes(-65), evidence?.OpenInterest?.BaselineObservedAt);
        Assert.Equal("rising", evidence?.OpenInterest?.State);
    }

    [Theory]
    [InlineData(-66, 5, 100, 100, false)]
    [InlineData(-60, 16, 100, 100, false)]
    [InlineData(-60, 15, 0, 100, false)]
    [InlineData(-60, 15, 100, 0, false)]
    [InlineData(-60, 15, 100, -1, false)]
    [InlineData(-60, 15, 100, 100, true)]
    public void Open_interest_rejects_missing_or_stale_samples(
        int baselineOffset, int age, int baseline, int current, bool available)
    {
        var evidence = Assemble(openInterest: [Oi(Latest, current), Oi(Latest.AddMinutes(baselineOffset), baseline)],
            capturedAt: Latest.AddMinutes(age));

        Assert.Equal(available, evidence?.OpenInterest is not null);
    }

    [Fact]
    public void Open_interest_does_not_fall_back_when_latest_timestamp_conflicts()
    {
        var evidence = Assemble(openInterest:
            [Oi(Latest.AddMinutes(-5), 120m), Oi(Latest.AddHours(-1), 100m), Oi(Latest, 105m), Oi(Latest, 120m)]);

        Assert.Null(evidence);
    }

    [Theory]
    [InlineData("0.001", "neutral")]
    [InlineData("-0.001", "neutral")]
    [InlineData("0.0011", "positiveExtreme")]
    [InlineData("-0.0011", "negativeExtreme")]
    public void Funding_requires_schedule_confirmation_and_keeps_contiguous_history(string rateText, string state)
    {
        var rate = decimal.Parse(rateText, System.Globalization.CultureInfo.InvariantCulture);
        var evidence = Assemble(funding:
            [Funding(Latest, rate), Funding(Latest.AddHours(-8), -0.0005m),
                Funding(Latest.AddHours(-16), 0.0001m), Funding(Latest.AddHours(-30), 0.0005m)]);

        var actual = Assert.IsType<PositionMonitoringFundingEvidence>(evidence?.Funding);
        Assert.Equal(480, actual.PeriodMinutes);
        Assert.Equal(state, actual.State);
        Assert.Equal(rate, actual.Value);
        Assert.Equal([Latest.AddHours(-16), Latest.AddHours(-8), Latest],
            actual.History.Select(point => point.ObservedAt));
    }

    [Theory]
    [InlineData(null, null, false)]
    [InlineData(0, null, false)]
    [InlineData(4, null, false)]
    [InlineData(8, 0, false)]
    [InlineData(8, 1, false)]
    [InlineData(8, 2, false)]
    [InlineData(8, null, true)]
    public void Funding_skips_unknown_period_and_unconfirmed_zero_without_removing_open_interest(
        int? nextFundingHours, int? unconfirmedPoint, bool fundingAvailable)
    {
        var evidence = Assert.IsType<PositionMonitoringMarketEvidence>(Assemble(
            openInterest: [Oi(Latest, 102m), Oi(Latest.AddHours(-1), 100m)],
            funding: Enumerable.Range(0, 3)
                .Select(index => Funding(Latest.AddHours(-index * 8), index == unconfirmedPoint ? 0m : 0.0011m))
                .ToArray(),
            nextFundingHours: nextFundingHours));

        Assert.NotNull(evidence.OpenInterest);
        Assert.Equal(fundingAvailable, evidence.Funding is not null);
    }

    [Fact]
    public void Funding_accepts_explicit_zero_and_ignores_unsettled_future_sample()
    {
        var evidence = Assemble(funding:
            [Funding(Latest.AddHours(8), 0.002m),
                Funding(Latest, 0m) with { IsZeroConfirmed = true },
                Funding(Latest.AddHours(-8), 0.001m), Funding(Latest.AddHours(-16), 0.001m)]);

        Assert.Equal("neutral", evidence?.Funding?.State);
        Assert.Equal(Latest, evidence?.Funding?.ObservedAt);
    }

    private static PositionMonitoringMarketEvidence? Assemble(
        IReadOnlyList<OpenInterestEntry>? openInterest = null,
        IReadOnlyList<FundingRateEntry>? funding = null,
        DateTimeOffset? capturedAt = null,
        int? nextFundingHours = 8) =>
        PositionMonitoringEvidenceAssembler.Assemble(
            ExchangeId.Bybit,
            MarketCategory.Linear,
            Symbol,
            capturedAt ?? Latest.AddMinutes(1),
            new Ticker(Symbol, MarketCategory.Linear, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)
            {
                NextFundingTimeUtc = nextFundingHours.HasValue ? Latest.AddHours(nextFundingHours.Value) : null,
            },
            openInterest ?? [],
            funding ?? []);

    private static OpenInterestEntry Oi(DateTimeOffset time, decimal volume) =>
        new(Symbol, MarketCategory.Linear, time, volume);

    private static FundingRateEntry Funding(DateTimeOffset time, decimal rate) =>
        new(Symbol, MarketCategory.Linear, time, rate);
}
