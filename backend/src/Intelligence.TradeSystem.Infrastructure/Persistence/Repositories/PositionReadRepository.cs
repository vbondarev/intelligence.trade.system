using Intelligence.TradeSystem.Application.Portfolio.Read;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;

public sealed class PositionReadRepository(TradeSystemDbContext dbContext) : IPositionReadStore
{
    public Task<PositionReadCounts?> GetCountsByAccountAsync(
        UserId userId,
        ExchangeAccountId exchangeAccountId,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        if (exchangeAccountId == default)
        {
            throw new ArgumentException("ExchangeAccountId must be initialized.", nameof(exchangeAccountId));
        }

        var currentStates = PositionReadQuery.CurrentTrackingStates;
        return dbContext.ExchangeAccounts
            .AsNoTracking()
            .Where(account => account.Id == exchangeAccountId.Value && account.UserId == userId.Value)
            .Select(account => new PositionReadCounts(
                dbContext.Positions.Count(position =>
                    position.ExchangeAccountId == account.Id && currentStates.Contains(position.TrackingState)),
                dbContext.Positions.Count(position =>
                    position.ExchangeAccountId == account.Id && position.TrackingState == PositionTrackingState.Closed)))
            .SingleOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<PositionMarketValuationInput>> GetMarketValuationInputsByAccountAsync(
        UserId userId,
        ExchangeAccountId exchangeAccountId,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        if (exchangeAccountId == default)
        {
            throw new ArgumentException("ExchangeAccountId must be initialized.", nameof(exchangeAccountId));
        }

        var rows = await dbContext.Positions
            .AsNoTracking()
            .Where(position =>
                position.ExchangeAccountId == exchangeAccountId.Value
                && position.TrackingState != PositionTrackingState.Closed)
            .Join(
                dbContext.ExchangeAccounts
                    .AsNoTracking()
                    .Where(account => account.UserId == userId.Value),
                position => position.ExchangeAccountId,
                account => account.Id,
                (position, account) => new
                {
                    position.Id,
                    account.ExchangeId,
                    position.MarketCategory,
                    position.InstrumentId,
                    position.SettlementAsset,
                    position.TrackingState,
                    position.Size,
                })
            .ToArrayAsync(cancellationToken)
            .ConfigureAwait(false);

        return rows
            .Select(row => new PositionMarketValuationInput(
                PositionId.FromGuid(row.Id),
                row.ExchangeId,
                row.MarketCategory,
                row.InstrumentId,
                SettlementAsset.From(row.SettlementAsset),
                row.TrackingState,
                row.Size))
            .ToArray();
    }

    public async Task<PositionReadPage> ListAsync(
        UserId userId,
        PositionReadQuery query,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);
        ArgumentNullException.ThrowIfNull(query);

        PositionReadRow[] rows;
        if (query.Cursor is not null && query.ExchangeAccountId is null)
        {
            var ownedAccountIds = await FindOwnedAccountIdsAsync(
                    userId,
                    cancellationToken)
                .ConfigureAwait(false);

            if (ownedAccountIds.Length == 0)
            {
                return EmptyPage();
            }

            var accountRows = new List<PositionReadRow>(
                ownedAccountIds.Length * (query.PageSize + 1));
            if (ownedAccountIds.Length > 1)
            {
                foreach (var accountId in ownedAccountIds)
                {
                    accountRows.AddRange(
                        await SelectListRows(
                                ApplyListFilters(
                                        CreatePositionQuery(userId, query, accountId),
                                        query)
                                    .OrderByDescending(position => position.FirstDetectedAt)
                                    .ThenByDescending(position => position.Id))
                            .Take(query.PageSize + 1)
                            .ToArrayAsync(cancellationToken)
                            .ConfigureAwait(false));
                }
            }
            else
            {
                accountRows.AddRange(
                    await SelectListRows(
                            ApplyListFilters(
                                    CreatePositionQuery(userId, query, ownedAccountIds[0]),
                                    query)
                                .OrderByDescending(position => position.FirstDetectedAt)
                                .ThenByDescending(position => position.Id))
                        .Take(query.PageSize + 1)
                        .ToArrayAsync(cancellationToken)
                        .ConfigureAwait(false));
            }

            rows = accountRows
                .OrderByDescending(row => row.FirstDetectedAt)
                .ThenByDescending(row => row.Id)
                .Take(query.PageSize + 1)
                .ToArray();
        }
        else
        {
            rows = await SelectListRows(
                    ApplyListFilters(
                            CreatePositionQuery(
                                userId,
                                query,
                                query.ExchangeAccountId?.Value),
                            query)
                        .OrderByDescending(position => position.FirstDetectedAt)
                        .ThenByDescending(position => position.Id))
                .Take(query.PageSize + 1)
                .ToArrayAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        var hasMore = rows.Length > query.PageSize;
        var pageRows = hasMore ? rows[..query.PageSize] : rows;
        var items = pageRows
            .Select(row => new PositionReadListItem(
                PositionId.FromGuid(row.Id),
                ExchangeAccountId.FromGuid(row.ExchangeAccountId),
                row.InstrumentId,
                SettlementAsset.From(row.SettlementAsset),
                row.PositionSide,
                row.TrackingState,
                row.Size,
                row.AverageEntryPrice,
                row.MarkPrice,
                row.PositionValue,
                row.UnrealizedPnl,
                row.Leverage,
                row.LiquidationPrice,
                row.FirstDetectedAt,
                row.LastObservedAt,
                row.ClosedAt)
            {
                ExchangeId = row.ExchangeId,
                MarketCategory = row.MarketCategory,
            })
            .ToArray();

        PositionReadCursor? nextCursor = hasMore && items.Length > 0
            ? new PositionReadCursor(items[^1].FirstDetectedAt, items[^1].Id)
            : null;

        return new PositionReadPage(items, nextCursor, hasMore);
    }

    private IQueryable<PositionEntity> CreatePositionQuery(
        UserId userId,
        PositionReadQuery query,
        Guid? exchangeAccountId) =>
        dbContext.Positions
            .AsNoTracking()
            .Where(position =>
                dbContext.ExchangeAccounts.Any(account =>
                    account.Id == position.ExchangeAccountId &&
                    account.UserId == userId.Value))
            .Where(position => exchangeAccountId == null ||
                position.ExchangeAccountId == exchangeAccountId.Value);

    private static IQueryable<PositionEntity> ApplyListFilters(
        IQueryable<PositionEntity> positions,
        PositionReadQuery query)
    {
        positions = positions.Where(position =>
            query.TrackingStates.Contains(position.TrackingState));

        if (query.Symbol is { } symbol)
        {
            var normalizedSymbol = symbol.ToLowerInvariant();
#pragma warning disable CA1304, CA1311, CA1862
            positions = positions.Where(position =>
                position.InstrumentId.ToLower() == normalizedSymbol);
#pragma warning restore CA1304, CA1311, CA1862
        }

        if (query.Side is { } side)
        {
            positions = positions.Where(position => position.PositionSide == side);
        }

        if (query.Cursor is { } cursor)
        {
            var beforeCursor = positions.Where(position =>
                position.FirstDetectedAt < cursor.FirstDetectedAt);
            var atCursorTimestamp = positions.Where(position =>
                position.FirstDetectedAt == cursor.FirstDetectedAt &&
                position.Id.CompareTo(cursor.PositionId.Value) < 0);
            positions = beforeCursor.Concat(atCursorTimestamp);
        }

        return positions;
    }

    private Task<Guid[]> FindOwnedAccountIdsAsync(
        UserId userId,
        CancellationToken cancellationToken) =>
        dbContext.ExchangeAccounts
            .AsNoTracking()
            .Where(account => account.UserId == userId.Value)
            .Select(account => account.Id)
            .ToArrayAsync(cancellationToken);

    private static PositionReadPage EmptyPage() =>
        new([], null, false);

    public async Task<PositionReadDetail?> GetByIdAsync(
        UserId userId,
        PositionId positionId,
        CancellationToken cancellationToken = default)
    {
        EnsureUserId(userId);

        var row = await dbContext.Positions
            .AsNoTracking()
            .Where(position => position.Id == positionId.Value)
            .Join(
                dbContext.ExchangeAccounts
                    .AsNoTracking()
                    .Where(account => account.UserId == userId.Value),
                position => position.ExchangeAccountId,
                account => account.Id,
                (position, account) => new
                {
                    position.Id,
                    position.ExchangeAccountId,
                    account.ExchangeId,
                    position.InstrumentId,
                    position.SettlementAsset,
                    position.PositionSide,
                    position.TrackingState,
                    position.Size,
                    position.AverageEntryPrice,
                    position.MarkPrice,
                    position.PositionValue,
                    position.UnrealizedPnl,
                    position.Leverage,
                    position.LiquidationPrice,
                    position.FirstDetectedAt,
                    position.LastObservedAt,
                    position.ClosedAt,
                    position.MarketCategory,
                    position.DisplayEntryPrice,
                    position.BreakEvenPrice,
                    position.TakeProfit,
                    position.StopLoss,
                    position.TrailingStop,
                })
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

        if (row is null)
        {
            return null;
        }

        var listItem = new PositionReadListItem(
            PositionId.FromGuid(row.Id),
            ExchangeAccountId.FromGuid(row.ExchangeAccountId),
            row.InstrumentId,
            SettlementAsset.From(row.SettlementAsset),
            row.PositionSide,
            row.TrackingState,
            row.Size,
            row.AverageEntryPrice,
            row.MarkPrice,
            row.PositionValue,
            row.UnrealizedPnl,
            row.Leverage,
            row.LiquidationPrice,
            row.FirstDetectedAt,
            row.LastObservedAt,
            row.ClosedAt)
        {
            ExchangeId = row.ExchangeId,
            MarketCategory = row.MarketCategory,
        };

        return new PositionReadDetail(
            listItem,
            row.MarketCategory,
            row.BreakEvenPrice,
            row.TakeProfit,
            row.StopLoss,
            row.TrailingStop)
        {
            DisplayEntryPrice = row.DisplayEntryPrice,
        };
    }

    private static void EnsureUserId(UserId userId)
    {
        if (userId == default)
        {
            throw new ArgumentException("UserId must be initialized.", nameof(userId));
        }
    }

    private IQueryable<PositionReadRow> SelectListRows(
        IQueryable<PositionEntity> positions) =>
        positions.Join(
            dbContext.ExchangeAccounts.AsNoTracking(),
            position => position.ExchangeAccountId,
            account => account.Id,
            (position, account) => new PositionReadRow(
                position.Id,
                position.ExchangeAccountId,
                account.ExchangeId,
                position.InstrumentId,
                position.SettlementAsset,
                position.PositionSide,
                position.TrackingState,
                position.Size,
                position.AverageEntryPrice,
                position.MarkPrice,
                position.PositionValue,
                position.UnrealizedPnl,
                position.Leverage,
                position.LiquidationPrice,
                position.FirstDetectedAt,
                position.LastObservedAt,
                position.ClosedAt,
                position.MarketCategory));

    private sealed record PositionReadRow(
        Guid Id,
        Guid ExchangeAccountId,
        ExchangeId ExchangeId,
        string InstrumentId,
        string SettlementAsset,
        PositionSide PositionSide,
        PositionTrackingState TrackingState,
        decimal Size,
        decimal? AverageEntryPrice,
        decimal? MarkPrice,
        decimal? PositionValue,
        decimal? UnrealizedPnl,
        decimal? Leverage,
        decimal? LiquidationPrice,
        DateTimeOffset FirstDetectedAt,
        DateTimeOffset LastObservedAt,
        DateTimeOffset? ClosedAt,
        MarketCategory MarketCategory);
}
