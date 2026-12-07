namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

internal sealed class PositionAssessmentComparisonEntity
{
    public Guid AssessmentId { get; set; }
    public Guid PositionId { get; set; }
    public Guid? PreviousAssessmentId { get; set; }
    public int SchemaVersion { get; set; }
    public string ResultJson { get; set; } = null!;
}