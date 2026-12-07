using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain.Identity;

namespace Intelligence.TradeSystem.Api.Realtime.V1;

internal sealed class PositionMonitoringRecordedEventHandler(IPositionAssessmentComparisonStore comparisons)
    : IApplicationEventHandler<PositionMonitoringRecordedEventV1>
{
    public async Task HandleAsync(
        PositionMonitoringRecordedEventV1 applicationEvent, CancellationToken cancellationToken = default)
    {
        var comparison = await comparisons.GetAsync(
            UserId.FromGuid(applicationEvent.UserId),
            PositionId.FromGuid(applicationEvent.PositionId),
            PositionAssessmentId.FromGuid(applicationEvent.AssessmentId),
            cancellationToken);
        if (comparison is null || comparison.PreviousAssessmentId?.Value != applicationEvent.PreviousAssessmentId ||
            comparison.MonitoringOccurredAt != applicationEvent.OccurredAt ||
            comparison.MonitoringChanges is not { } stored ||
            !stored.Changes.SequenceEqual(applicationEvent.Changes))
        {
            throw new InvalidOperationException("Событие сопровождения не совпадает с сохранённым сравнением оценки.");
        }
    }
}
