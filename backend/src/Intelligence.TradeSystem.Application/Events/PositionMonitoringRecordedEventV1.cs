using Intelligence.TradeSystem.Application.Evaluations;

namespace Intelligence.TradeSystem.Application.Events;

public sealed record PositionMonitoringRecordedEventV1(
    Guid EventId,
    DateTimeOffset OccurredAt,
    Guid UserId,
    Guid PositionId,
    Guid AssessmentId,
    Guid PreviousAssessmentId,
    IReadOnlyList<PositionMonitoringChange> Changes) : IApplicationEvent
{
    public string EventType => ApplicationEventTypes.PositionMonitoringRecorded;

    public int SchemaVersion => ApplicationEventSchemaVersions.V1;
}
