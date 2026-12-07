using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Microsoft.EntityFrameworkCore;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

internal sealed partial class PositionEvaluationSignalStore
{
    internal async Task<Guid?> ReadMarketPageAsync(Guid? cursor, CancellationToken ct)
    {
        var page = await (from p in db.Positions.AsNoTracking()
                          join a in db.ExchangeAccounts on p.ExchangeAccountId equals a.Id
                          where p.TrackingState == PositionTrackingState.Active && p.MarketCategory == MarketCategory.Linear &&
                                (p.SettlementAsset == "USDT" || p.SettlementAsset == "USDC") &&
                                a.ExchangeId == ExchangeId.Bybit && a.ConnectionStatus != ExchangeAccountConnectionStatus.Disabled &&
                                (cursor == null || p.Id.CompareTo(cursor.Value) > 0)
                          orderby p.Id
                          select new { Position = p, a.UserId })
            .Take(settings.DiscoveryBatchSize).ToArrayAsync(ct);
        if (page.Length == 0)
            return null;

        var prices = (await marketPrices.GetAsync(ExchangeId.Bybit, MarketCategory.Linear,
                page.Select(x => InstrumentId.From(x.Position.InstrumentId)).Distinct().ToArray(), ct))
            .ToDictionary(x => x.Symbol);
        var observations = new List<MarketWork>();
        foreach (var row in page)
        {
            var entity = row.Position;
            var instrument = InstrumentId.From(entity.InstrumentId);
            if (!prices.TryGetValue(instrument, out var price))
                continue;

            var input = new PositionEvaluationMarketInput(PositionId.FromGuid(entity.Id),
                ExchangeAccountId.FromGuid(entity.ExchangeAccountId), instrument, entity.PositionSide,
                entity.MarketCategory, SettlementAsset.From(entity.SettlementAsset), entity.TrackingState,
                entity.Size, entity.LiquidationPrice);
            var latest = await assessments.GetLatestForPositionAsync(
                UserId.FromGuid(row.UserId), input.PositionId, ct);
            observations.Add(new(row.UserId, entity.Version, input, price, latest));
        }

        if (observations.Count > 0)
        {
            await InTransactionAsync(async (tx, now) =>
            {
                var qualified = observations.Select(work => new
                {
                    Work = work,
                    Zones = PositionEvaluationTriggers.GetMarketZones(work.Input, work.Price, work.Assessment,
                        policies.AssessmentRules, settings.AdverseMoveAtrMultiplier, now),
                }).Where(x => x.Zones.Liquidation.HasValue || x.Zones.AdverseMove.HasValue).ToArray();

                await EnsureSchedulesAsync(tx,
                    qualified.Select(x => new PositionKey(x.Work.UserId, x.Work.Input.PositionId.Value)).ToArray(), now, ct);

                foreach (var candidate in qualified)
                {
                    var work = candidate.Work;
                    var id = work.Input.PositionId.Value;
                    if (await LockScheduleAsync(tx, work.UserId, id, ct) is null ||
                        !await db.Positions.AnyAsync(p => p.Id == id && p.Version == work.Version, ct))
                    {
                        continue;
                    }

                    var signal = await GetSignalAsync(id, ct);
                    signal.Liquidation.Observe(candidate.Zones.Liquidation, work.Price.ObservedAt, now);
                    signal.AdverseMove.Observe(candidate.Zones.AdverseMove, work.Price.ObservedAt, now);
                }

                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
        }

        return page[^1].Position.Id;
    }

    private sealed record MarketWork(
        Guid UserId, long Version, PositionEvaluationMarketInput Input,
        Intelligence.TradeSystem.Application.Realtime.State.MarketMarkPrice Price,
        Intelligence.TradeSystem.Domain.Assessments.PositionAssessment? Assessment);
}
