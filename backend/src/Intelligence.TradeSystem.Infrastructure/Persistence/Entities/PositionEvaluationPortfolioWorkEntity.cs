using Intelligence.TradeSystem.Domain.Decisions;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

internal sealed class PositionEvaluationPortfolioWorkEntity
{
    public Guid ExchangeAccountId { get; set; }
    public long DirtyVersion { get; set; }
    public long HandledVersion { get; set; }
    public long? ReadingVersion { get; set; }
    public DateTimeOffset? LastServedAt { get; set; }
    public DateTimeOffset? UpperAt { get; set; }
    public long? UpperId { get; set; }
    public DateTimeOffset? CheckpointAt { get; set; }
    public long? CheckpointId { get; set; }
    public RiskIncreaseDecision? CheckpointDecision { get; set; }
    public DateTimeOffset? TransitionAt { get; set; }
    public long? TransitionId { get; set; }
    public Guid? PositionCursor { get; set; }
}
