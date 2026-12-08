using System.Security.Cryptography;
using System.Text.Json;
using Intelligence.TradeSystem.Application;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Portfolio;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Entities;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Intelligence.TradeSystem.Realtime.E2eDriver;

internal sealed class PositionMonitoringScenario(string connection, Guid userId, Guid accountId, Guid positionId)
{
    private static readonly JsonSerializerOptions ResponseOptions = new(JsonSerializerDefaults.Web);
    private readonly string providerId = "h04-test-" + accountId.ToString("N");

    public async Task RunAsync(string? phase, Guid[] eventIds)
    {
        if (phase is not ("baseline" or "transition" or "recovery" or "closed" or "wait-processed" or "cleanup"))
            throw new InvalidOperationException("Неизвестная фаза H-04.");

        var capturedAt = TimestampCanonicalizer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
        await using var provider = CreateProvider(phase, capturedAt);
        await using var scope = provider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<TradeSystemDbContext>();

        if (phase == "baseline") await db.Database.MigrateAsync();
        if (phase == "cleanup")
        {
            await Cleanup(db, eventIds);
            return;
        }
        if (phase == "wait-processed")
        {
            await EnsureFixture(db);
            await WaitForEvents(db, eventIds);
            return;
        }

        var outbox = services.GetRequiredService<CaptureOutbox>();
        if (phase == "closed")
        {
            var position = await EnsureFixture(db);
            await using var transaction = await db.Database.BeginTransactionAsync();
            var before = Snapshot(position);
            if (position.TrackingState != PositionTrackingState.Active)
                throw new InvalidOperationException("Позиция H-04 уже не открыта.");

            var sequence = 1 + await db.PositionChanges.Where(row => row.PositionId == positionId).MaxAsync(row => row.Sequence);
            position.TrackingState = PositionTrackingState.Closed;
            position.Size = 0m;
            position.PositionValue = 0m;
            position.UnrealizedPnl = 0m;
            position.LastObservedAt = capturedAt;
            position.ClosedAt = capturedAt;
            position.Version += 1;
            var after = Snapshot(position);
            db.PositionChanges.Add(Change(position, sequence, PositionChangeKind.Closed, PositionChangeCause.ExchangeObservation, before, after));
            await outbox.AddAsync(new PositionClosedEventV1(
                Guid.NewGuid(), capturedAt, userId, accountId, ExchangeId.Bybit, positionId, sequence,
                position.InstrumentId, position.MarketCategory, position.PositionSide, position.PositionIdx,
                position.FirstDetectedAt, position.LastObservedAt, position.ClosedAt, PositionChangeKind.Closed,
                PositionChangeCause.ExchangeObservation, position.TrackingState, before, after));
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
            await WriteResult(null, outbox);
            return;
        }

        if (phase == "baseline")
            await SeedPosition(db, services, outbox, capturedAt);
        else
            await EnsureFixture(db);

        var evaluator = services.GetRequiredService<PositionEvaluationService>();
        var result = await evaluator.EvaluateAsync(UserId.FromGuid(userId), PositionId.FromGuid(positionId));
        if (result.Outcome != PositionEvaluationOutcome.Succeeded || result.Snapshot is null)
            throw new InvalidOperationException($"Оценка H-04 не сохранена: {result.Outcome} ({result.NotEvaluableReason}).");

        await WriteResult(result.Snapshot.Assessment.Id.Value, outbox);
    }

    private ServiceProvider CreateProvider(string phase, DateTimeOffset capturedAt)
    {
        var fixtureRoot = Path.Combine(AppContext.BaseDirectory, "fixture");
        var configuration = new ConfigurationBuilder()
            .SetBasePath(fixtureRoot)
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:TradeSystem"] = connection,
                ["CredentialProtection:ActiveKeyId"] = "e2e",
                ["CredentialProtection:Keys:e2e"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        services.RemoveAll<IMarketSnapshotService>();
        services.AddSingleton<IMarketSnapshotService>(new FixtureMarket(phase, capturedAt));
        services.AddInfrastructure(configuration, fixtureRoot);
        services.RemoveAll<IApplicationEventOutbox>();
        services.AddScoped<CaptureOutbox>();
        services.AddScoped<IApplicationEventOutbox>(provider => provider.GetRequiredService<CaptureOutbox>());
        return services.BuildServiceProvider();
    }

    private async Task SeedPosition(TradeSystemDbContext db, IServiceProvider services, CaptureOutbox outbox, DateTimeOffset now)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        if (await db.ExchangeAccounts.AnyAsync(row => row.Id == accountId)
            || await db.Positions.AnyAsync(row => row.Id == positionId))
            throw new InvalidOperationException("Данные fixture H-04 уже существуют.");

        db.ExchangeAccounts.Add(new ExchangeAccountEntity
        {
            Id = accountId,
            UserId = userId,
            ExchangeId = ExchangeId.Bybit,
            ProviderAccountId = providerId,
            DisplayName = "H-04 fixture",
            ConnectionStatus = ExchangeAccountConnectionStatus.Unknown,
            Capabilities = ExchangeAccountCapabilities.None,
            Version = 1,
        });

        var position = new PositionEntity
        {
            Id = positionId,
            ExchangeAccountId = accountId,
            InstrumentId = "BTCUSDT",
            MarketCategory = MarketCategory.Linear,
            PositionSide = PositionSide.Long,
            PositionIdx = 0,
            SettlementAsset = "USDT",
            FirstDetectedAt = now,
            LastObservedAt = now,
            TrackingState = PositionTrackingState.Active,
            Size = 1m,
            AverageEntryPrice = 100m,
            MarkPrice = 105m,
            PositionValue = 105m,
            Leverage = 2m,
            UnrealizedPnl = 5m,
            LiquidationPrice = 50m,
            StopLoss = 95m,
            Version = 1,
        };
        db.Positions.Add(position);
        var after = Snapshot(position);
        db.PositionChanges.Add(Change(position, 1, PositionChangeKind.New, PositionChangeCause.InitialObservation, null, after));
        await outbox.AddAsync(new PositionOpenedEventV1(
            Guid.NewGuid(), now, userId, accountId, ExchangeId.Bybit, positionId, 1,
            position.InstrumentId, position.MarketCategory, position.PositionSide, position.PositionIdx,
            now, now, null, PositionChangeKind.New, PositionChangeCause.InitialObservation, position.TrackingState, null, after));
        await db.SaveChangesAsync();

        var owner = UserId.FromGuid(userId);
        var positionStore = services.GetRequiredService<IPositionRepository>();
        var saved = await positionStore.GetByIdAsync(owner, PositionId.FromGuid(positionId))
            ?? throw new InvalidOperationException("Позиция fixture H-04 недоступна при построении портфеля.");
        var portfolio = PortfolioState.Create(
            ExchangeAccountId.FromGuid(accountId), [saved.Value], new PortfolioCapitalState(1000m, 800m, now, 1000m),
            now, TimeSpan.FromMinutes(10));
        await services.GetRequiredService<IPortfolioStateRepository>().SaveAsync(owner, portfolio);
        await transaction.CommitAsync();
    }

    private async Task<PositionEntity> EnsureFixture(TradeSystemDbContext db)
    {
        var validOwner = await db.ExchangeAccounts.AsNoTracking().AnyAsync(
            account => account.Id == accountId && account.UserId == userId && account.ProviderAccountId == providerId);
        if (!validOwner) throw new InvalidOperationException("Тестовый аккаунт H-04 не принадлежит заданному пользователю.");

        return await db.Positions.SingleOrDefaultAsync(row => row.Id == positionId && row.ExchangeAccountId == accountId)
            ?? throw new InvalidOperationException("Позиция H-04 не принадлежит тестовому аккаунту.");
    }

    private async Task WaitForEvents(TradeSystemDbContext db, Guid[] eventIds)
    {
        if (eventIds.Length == 0) throw new InvalidOperationException("Для ожидания нужны точные ID событий H-04.");
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            var messages = await db.OutboxMessages.AsNoTracking().Where(row => eventIds.Contains(row.EventId)).ToListAsync();
            if (messages.Any(row => !IsFixtureEvent(row)))
                throw new InvalidOperationException("Событие outbox не принадлежит fixture H-04.");
            if (messages.Count == eventIds.Length && messages.All(row => row.ProcessedAt.HasValue)) return;
            await Task.Delay(250);
        }
        throw new TimeoutException("События outbox H-04 не обработаны.");
    }

    private async Task Cleanup(TradeSystemDbContext db, Guid[] eventIds)
    {
        if (!await db.ExchangeAccounts.AnyAsync(row => row.Id == accountId)) return;
        await EnsureFixture(db);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var messages = await db.OutboxMessages.Where(row => eventIds.Contains(row.EventId)).ToListAsync();
        if (messages.Any(row => !IsFixtureEvent(row)))
            throw new InvalidOperationException("Очистка затронула бы постороннее событие outbox.");
        db.OutboxMessages.RemoveRange(messages);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM position_assessment_comparisons WHERE position_id = {positionId}");
        await db.RecommendationStabilityStates.Where(row => row.PositionId == positionId).ExecuteDeleteAsync();

        var recommendations = db.Recommendations.Where(row => row.PositionId == positionId);
        var recommendationIds = recommendations.Select(row => row.Id);
        await db.RecommendationReasons.Where(row => recommendationIds.Contains(row.RecommendationId)).ExecuteDeleteAsync();
        await recommendations.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SupersededByRecommendationId, (Guid?)null));
        await recommendations.ExecuteDeleteAsync();

        var assessments = db.PositionAssessments.Where(row => row.PositionId == positionId && row.ExchangeAccountId == accountId);
        var assessmentIds = assessments.Select(row => row.Id);
        await db.PositionAssessmentReasons.Where(row => assessmentIds.Contains(row.PositionAssessmentId)).ExecuteDeleteAsync();
        await assessments.ExecuteDeleteAsync();

        await db.PortfolioPositionStates.Where(row => row.ExchangeAccountId == accountId && row.PositionId == positionId).ExecuteDeleteAsync();
        await db.PortfolioStates.Where(row => row.ExchangeAccountId == accountId).ExecuteDeleteAsync();
        await db.PositionChanges.Where(row => row.PositionId == positionId).ExecuteDeleteAsync();
        await db.Positions.Where(row => row.Id == positionId && row.ExchangeAccountId == accountId).ExecuteDeleteAsync();
        await db.ExchangeAccounts.Where(row => row.Id == accountId && row.UserId == userId && row.ProviderAccountId == providerId).ExecuteDeleteAsync();
        await transaction.CommitAsync();
    }

    private bool IsFixtureEvent(OutboxMessageEntity row) =>
        ApplicationEventSerializer.Deserialize(row.EventType, row.SchemaVersion, row.Payload) switch
        {
            PositionOpenedEventV1 value => value.UserId == userId && value.PositionId == positionId && value.ExchangeAccountId == accountId,
            PositionClosedEventV1 value => value.UserId == userId && value.PositionId == positionId && value.ExchangeAccountId == accountId,
            PositionEvaluationUpdatedEventV1 value => value.UserId == userId && value.PositionId == positionId,
            PositionMonitoringRecordedEventV1 value => value.UserId == userId && value.PositionId == positionId,
            _ => false,
        };

    private static async Task WriteResult(Guid? assessmentId, CaptureOutbox outbox)
    {
        var result = new
        {
            assessmentId,
            evaluationEventId = outbox.Events.OfType<PositionEvaluationUpdatedEventV1>().SingleOrDefault()?.EventId,
            eventIds = outbox.Events.Select(item => item.EventId).ToArray(),
        };
        await using var output = Console.OpenStandardOutput();
        await JsonSerializer.SerializeAsync(output, result, ResponseOptions);
    }

    private static PositionStateEventPayloadV1 Snapshot(PositionEntity p) => new(
        p.Size, p.AverageEntryPrice, p.PositionValue, p.Leverage, p.MarkPrice, p.BreakEvenPrice, p.LiquidationPrice,
        p.UnrealizedPnl, p.TakeProfit, p.StopLoss, p.TrailingStop);

    private static PositionChangeEntity Change(
        PositionEntity position, int sequence, PositionChangeKind kind, PositionChangeCause cause,
        PositionStateEventPayloadV1? before, PositionStateEventPayloadV1 after) => new()
    {
        PositionId = position.Id,
        Sequence = sequence,
        Kind = kind,
        Cause = cause,
        OccurredAt = position.LastObservedAt,
        TrackingStateAfter = position.TrackingState,
        BeforeSize = before?.Size,
        BeforeAverageEntryPrice = before?.AverageEntryPrice,
        BeforePositionValue = before?.PositionValue,
        BeforeLeverage = before?.Leverage,
        BeforeMarkPrice = before?.MarkPrice,
        BeforeBreakEvenPrice = before?.BreakEvenPrice,
        BeforeLiquidationPrice = before?.LiquidationPrice,
        BeforeUnrealizedPnl = before?.UnrealizedPnl,
        BeforeTakeProfit = before?.TakeProfit,
        BeforeStopLoss = before?.StopLoss,
        BeforeTrailingStop = before?.TrailingStop,
        AfterSize = after.Size,
        AfterAverageEntryPrice = after.AverageEntryPrice,
        AfterPositionValue = after.PositionValue,
        AfterLeverage = after.Leverage,
        AfterMarkPrice = after.MarkPrice,
        AfterBreakEvenPrice = after.BreakEvenPrice,
        AfterLiquidationPrice = after.LiquidationPrice,
        AfterUnrealizedPnl = after.UnrealizedPnl,
        AfterTakeProfit = after.TakeProfit,
        AfterStopLoss = after.StopLoss,
        AfterTrailingStop = after.TrailingStop,
    };

    private sealed class CaptureOutbox(ApplicationEventOutbox actual) : IApplicationEventOutbox
    {
        public List<IApplicationEvent> Events { get; } = [];

        public async Task AddAsync(IApplicationEvent applicationEvent, CancellationToken cancellationToken = default)
        {
            await actual.AddAsync(applicationEvent, cancellationToken);
            Events.Add(applicationEvent);
        }

        public async Task AddRangeAsync(IReadOnlyCollection<IApplicationEvent> applicationEvents, CancellationToken cancellationToken = default)
        {
            await actual.AddRangeAsync(applicationEvents, cancellationToken);
            Events.AddRange(applicationEvents);
        }
    }

    private sealed class FixtureMarket(string phase, DateTimeOffset capturedAt) : IMarketSnapshotService
    {
        public Task<MarketSnapshot> BuildSnapshotAsync(
            ExchangeId exchangeId, string symbol, MarketCategory category, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (state, change) = phase switch
            {
                "baseline" => ("neutral", 0m),
                "transition" => ("rising", 2m),
                "recovery" => ("falling", -2m),
                _ => throw new InvalidOperationException("Для этой фазы не предусмотрен рыночный снимок."),
            };

            var candleAt = capturedAt.AddMinutes(-1);
            var timeframe = new TimeframeAnalysisSnapshot
            {
                Timeframe = "4h",
                LastCandleOpenTimeUtc = candleAt,
                LastCandle = new CandleSnapshot
                {
                    OpenTimeUtc = candleAt, Open = 105m, High = 107m, Low = 103m, Close = 105m,
                    Volume = 100m, Turnover = 10500m,
                },
                Atr14 = 2m,
                AtrIsReliable = true,
                Trend = MarketTrend.Bullish,
                TrendStrengthScore = 0.8m,
            };
            return Task.FromResult(new MarketSnapshot
            {
                Exchange = exchangeId.ToString(),
                Symbol = symbol,
                Category = category.ToString(),
                CapturedAtUtc = capturedAt,
                Price = new PriceSnapshot { LastPrice = 105m, MarkPrice = 105m },
                Derivatives = new(),
                OrderBook = new() { CapturedAtUtc = capturedAt },
                TradeFlow = new() { WindowEndUtc = capturedAt },
                M15 = timeframe with { Timeframe = "15m" },
                H1 = timeframe with { Timeframe = "1h" },
                H4 = timeframe,
                D1 = timeframe with { Timeframe = "1d" },
                Sentiment = new(),
                MarketMonitoringEvidence = new PositionMonitoringMarketEvidence(
                    exchangeId, category, symbol, 1,
                    new PositionMonitoringOpenInterestEvidence(capturedAt, change, capturedAt.AddHours(-1), 100m, 100m + change, state),
                    null),
            });
        }
    }
}
