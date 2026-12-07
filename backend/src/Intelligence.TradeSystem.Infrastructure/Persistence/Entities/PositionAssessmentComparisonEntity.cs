namespace Intelligence.TradeSystem.Infrastructure.Persistence.Entities;

internal sealed class PositionAssessmentComparisonEntity
{
    public Guid AssessmentId { get; set; }
    public Guid PositionId { get; set; }
    public Guid? PreviousAssessmentId { get; set; }
    public int SchemaVersion { get; set; }
    public string ResultJson { get; set; } = null!;
    public string? MonitoringEvidenceJson { get; set; }
    public DateTimeOffset? MonitoringOccurredAt { get; set; }
    public string? MonitoringChangesJson { get; set; }
}