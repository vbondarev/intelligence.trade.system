using Intelligence.TradeSystem.Domain.Identity;

namespace Intelligence.TradeSystem.Application.Evaluations;

public interface IPositionEvaluationScheduleCommit
{
    Task<bool> LockOwnedLeaseAsync(UserId userId, PositionId positionId, CancellationToken cancellationToken);
    Task CompleteSuccessAsync(CancellationToken cancellationToken);
}
