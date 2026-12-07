using Intelligence.TradeSystem.Application.Concurrency;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;

namespace Intelligence.TradeSystem.Application.Evaluations;

public interface IPositionEvaluationSchedulePreflight : IPositionEvaluationScheduleCommit
{
    Task<bool> StartAsync(
        UserId userId,
        Versioned<Position> position,
        Versioned<ExchangeAccount> account,
        VersionedPortfolioState? portfolio,
        bool portfolioMatchesPosition,
        CancellationToken cancellationToken);
}
