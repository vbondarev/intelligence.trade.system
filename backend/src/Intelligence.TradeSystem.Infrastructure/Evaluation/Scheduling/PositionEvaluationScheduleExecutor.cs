using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Infrastructure.Persistence;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal sealed class PositionEvaluationScheduleExecutor(
    PositionEvaluationService evaluationService,
    PositionEvaluationScheduleStore store)
{
    internal Task<ScheduledPositionEvaluationResult> EvaluateAsync(
        PositionEvaluationLease lease, TimeSpan interval, CancellationToken cancellationToken) =>
        evaluationService.EvaluateScheduledAsync(
            lease.UserId, lease.PositionId, store.Bind(lease, interval), cancellationToken);
}
