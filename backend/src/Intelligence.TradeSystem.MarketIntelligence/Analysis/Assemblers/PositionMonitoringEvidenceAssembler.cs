using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;

namespace Intelligence.TradeSystem.MarketIntelligence.Analysis.Assemblers;

public static class PositionMonitoringEvidenceAssembler
{
    private const int RuleVersion = 1;
    private static readonly TimeSpan MaximumOpenInterestAge = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan BaselineTolerance = TimeSpan.FromMinutes(5);

    public static PositionMonitoringMarketEvidence? Assemble(
        ExchangeId exchangeId,
        MarketCategory category,
        string symbol,
        DateTimeOffset capturedAt,
        Ticker ticker,
        IReadOnlyList<OpenInterestEntry> openInterestEntries,
        IReadOnlyList<FundingRateEntry> fundingEntries)
    {
        if (exchangeId != ExchangeId.Bybit || category is not (MarketCategory.Linear or MarketCategory.Inverse))
            return null;

        var openInterest = AssembleOpenInterest(Normalize(openInterestEntries
            .Where(entry => IsSameInstrument(entry.Category, entry.Symbol, category, symbol))
            .Select(entry => new Sample(entry.Timestamp, entry.OpenInterest, entry.IsZeroConfirmed)), capturedAt), capturedAt);

        var funding = IsSameInstrument(ticker.Category, ticker.Symbol, category, symbol)
            ? AssembleFunding(Normalize(fundingEntries
                .Where(entry => IsSameInstrument(entry.Category, entry.Symbol, category, symbol))
                .Select(entry => new Sample(entry.Timestamp, entry.FundingRate, entry.IsZeroConfirmed)), capturedAt),
                capturedAt, ticker.NextFundingTimeUtc)
            : null;

        return openInterest is null && funding is null
            ? null
            : new PositionMonitoringMarketEvidence(exchangeId, category, symbol, RuleVersion, openInterest, funding);
    }

    private static PositionMonitoringOpenInterestEvidence? AssembleOpenInterest(
        IReadOnlyList<Observation> samples,
        DateTimeOffset capturedAt)
    {
        if (samples.Count == 0)
            return null;

        var latest = samples[^1];
        if (latest.Value is null or < 0m || capturedAt - latest.Timestamp > MaximumOpenInterestAge)
            return null;

        var target = latest.Timestamp - TimeSpan.FromHours(1);
        var baseline = samples
            .Where(sample => sample.Timestamp < latest.Timestamp && sample.Value is > 0m)
            .Where(sample => (sample.Timestamp - target).Duration() <= BaselineTolerance)
            .OrderBy(sample => (sample.Timestamp - target).Duration())
            .FirstOrDefault();
        if (baseline.Value is not { } baselineValue)
            return null;

        decimal change;
        try
        {
            change = Math.Round((latest.Value.Value - baselineValue) / baselineValue * 100m, 4);
        }
        catch (OverflowException)
        {
            return null;
        }

        var state = change switch
        {
            > AnalysisThresholds.OpenInterestTrendThresholdPct => "rising",
            < -AnalysisThresholds.OpenInterestTrendThresholdPct => "falling",
            _ => "neutral",
        };
        return new PositionMonitoringOpenInterestEvidence(
            latest.Timestamp, change, baseline.Timestamp, baselineValue, latest.Value.Value, state);
    }

    private static PositionMonitoringFundingEvidence? AssembleFunding(
        IReadOnlyList<Observation> samples,
        DateTimeOffset capturedAt,
        DateTimeOffset? nextFundingTime)
    {
        if (samples.Count < 3 || nextFundingTime is not { } next || next <= capturedAt)
            return null;

        var latest = samples[^1];
        var preceding = samples[^2];
        var period = latest.Timestamp - preceding.Timestamp;
        if (latest.Value is not { } latestValue || preceding.Value is null || samples[^3].Value is null ||
            period <= TimeSpan.Zero || period.Ticks % TimeSpan.TicksPerMinute != 0 ||
            preceding.Timestamp - samples[^3].Timestamp != period || next - latest.Timestamp != period)
            return null;

        // Цепочка начинается после последнего пропуска, смены периода или недостоверного значения.
        List<PositionMonitoringFundingPoint> history = [new(latest.Timestamp, latestValue)];
        for (var index = samples.Count - 2; index >= 0; index--)
        {
            var sample = samples[index];
            if (sample.Value is not { } value || history[^1].ObservedAt - sample.Timestamp != period)
                break;

            history.Add(new PositionMonitoringFundingPoint(sample.Timestamp, value));
        }

        history.Reverse();
        var state = latestValue switch
        {
            > AnalysisThresholds.FundingExtremeThreshold => "positiveExtreme",
            < -AnalysisThresholds.FundingExtremeThreshold => "negativeExtreme",
            _ => "neutral",
        };
        return new PositionMonitoringFundingEvidence(latest.Timestamp, latestValue, (int)period.TotalMinutes, state, history);
    }

    private static Observation[] Normalize(IEnumerable<Sample> samples, DateTimeOffset capturedAt) =>
        samples.Where(sample => sample.Timestamp != default && sample.Timestamp <= capturedAt)
            .GroupBy(sample => sample.Timestamp.ToUniversalTime())
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var value = group.First().Value;
                var isValid = group.All(sample => sample.Value == value)
                    && (value != 0m || group.Any(sample => sample.IsZeroConfirmed));
                return new Observation(group.Key, isValid ? value : null);
            })
            .ToArray();

    private static bool IsSameInstrument(
        MarketCategory actualCategory,
        string actualSymbol,
        MarketCategory expectedCategory,
        string expectedSymbol) =>
        actualCategory == expectedCategory && string.Equals(actualSymbol, expectedSymbol, StringComparison.OrdinalIgnoreCase);

    private readonly record struct Sample(DateTimeOffset Timestamp, decimal Value, bool IsZeroConfirmed);
    private readonly record struct Observation(DateTimeOffset Timestamp, decimal? Value);
}
