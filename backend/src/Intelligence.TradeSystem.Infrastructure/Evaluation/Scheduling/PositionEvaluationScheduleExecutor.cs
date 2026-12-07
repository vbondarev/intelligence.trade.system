using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;

internal sealed class PositionEvaluationScheduleExecutor(
    PositionEvaluationService evaluationService,
    PositionEvaluationScheduleStore store,
    PositionEvaluationSignalStore signals,
    IOptions<PositionEvaluationScheduleOptions> options)
{
    internal Task<ScheduledPositionEvaluationResult> EvaluateAsync(
        PositionEvaluationLease lease, TimeSpan interval, CancellationToken cancellationToken)
    {
        var commit = store.Bind(lease, interval);
        if (options.Value.EarlyTriggersEnabled)
            commit = new SignalPreflight(commit, signals, lease);

        return evaluationService.EvaluateScheduledAsync(lease.UserId, lease.PositionId, commit, cancellationToken);
    }

    private sealed class SignalPreflight(
        IPositionEvaluationScheduleCommit commit, PositionEvaluationSignalStore signals, PositionEvaluationLease lease)
        : IPositionEvaluationSchedulePreflight
    {
        public async Task<bool> StartAsync(
            UserId userId, Versioned<Position> position, Versioned<ExchangeAccount> account,
            VersionedPortfolioState? portfolio, bool portfolioMatchesPosition, CancellationToken cancellationToken)
        {
            if (userId != lease.UserId || position.Value.Id != lease.PositionId)
                throw new InvalidOperationException("The preflight input is outside the owned schedule.");

            lease.Started = await signals.StartAsync(lease, position, account, portfolio, portfolioMatchesPosition, cancellationToken);
            return lease.Started;
        }

        public Task<bool> LockOwnedLeaseAsync(UserId userId, PositionId positionId, CancellationToken cancellationToken) =>
            commit.LockOwnedLeaseAsync(userId, positionId, cancellationToken);

        public Task CompleteSuccessAsync(CancellationToken cancellationToken) => commit.CompleteSuccessAsync(cancellationToken);
    }
}
