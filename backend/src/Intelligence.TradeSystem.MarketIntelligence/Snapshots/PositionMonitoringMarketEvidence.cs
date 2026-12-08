using Intelligence.TradeSystem.Domain;

namespace Intelligence.TradeSystem.MarketIntelligence.Snapshots;

public sealed record PositionMonitoringMarketEvidence(
    ExchangeId ExchangeId,
    MarketCategory Category,
    string Symbol,
    int RuleVersion,
    PositionMonitoringOpenInterestEvidence? OpenInterest,
    PositionMonitoringFundingEvidence? Funding);

public sealed record PositionMonitoringOpenInterestEvidence(
    DateTimeOffset ObservedAt,
    decimal Value,
    DateTimeOffset BaselineObservedAt,
    decimal BaselineOpenInterest,
    decimal OpenInterest,
    string State);

public sealed record PositionMonitoringFundingEvidence(
    DateTimeOffset ObservedAt,
    decimal Value,
    int PeriodMinutes,
    string State,
    IReadOnlyList<PositionMonitoringFundingPoint> History);

public sealed record PositionMonitoringFundingPoint(DateTimeOffset ObservedAt, decimal Value);
