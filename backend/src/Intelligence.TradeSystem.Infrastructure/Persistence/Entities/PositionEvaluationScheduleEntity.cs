namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

public sealed class PositionEvaluationScheduleEntity
{
    public Guid PositionId { get; set; }
    public DateTimeOffset NextCheckAt { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public DateTimeOffset? LastSucceededAt { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
}
