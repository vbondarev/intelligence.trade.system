using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;

namespace Intelligence.TradeSystem.Application.Portfolio;

public sealed record VersionedPortfolioState(PortfolioState State, long? Id);

public interface IPortfolioStateRepository
{
    Task<PortfolioState?> GetLatestAsync(
        UserId userId,
        ExchangeAccountId exchangeAccountId,
        CancellationToken cancellationToken = default);

    async Task<VersionedPortfolioState?> GetLatestVersionedAsync(
        UserId userId, ExchangeAccountId exchangeAccountId, CancellationToken cancellationToken = default)
    {
        var state = await GetLatestAsync(userId, exchangeAccountId, cancellationToken);
        return state is null ? null : new(state, null);
    }

    Task SaveAsync(
        UserId userId,
        PortfolioState state,
        CancellationToken cancellationToken = default);
}
