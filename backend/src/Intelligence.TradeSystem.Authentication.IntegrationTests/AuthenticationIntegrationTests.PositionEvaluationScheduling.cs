using System.Net;
using System.Net.Http.Headers;
using Intelligence.TradeSystem.Api.Realtime.V1;
using Intelligence.TradeSystem.Application.Evaluations;
using Intelligence.TradeSystem.Application.Market;
using Intelligence.TradeSystem.Application.Time;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Portfolio;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Intelligence.TradeSystem.MarketIntelligence.Snapshots;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests
{
    [Fact]
    public Task Scheduled_evaluation_updates_rest_and_delivers_outbox_event_only_to_owner() =>
        Fixture.WithIsolatedBusinessDatabaseAsync(async connectionString =>
        {
            var now = TimestampCanonicalizer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
            var clock = new ControlledScheduleClock(now);
            var options = new DbContextOptionsBuilder<TradeSystemDbContext>().UseNpgsql(connectionString).Options;
            var position = await SeedScheduledPositionAsync(options, now);
            var tokenA = await IssueAccessTokenAsync();
            var tokenB = await IssueAccessTokenAsync(SecondUsername, SecondPassword);

            using var root = new AuthenticationIntegrationFixture.ApiWebApplicationFactory(identityFactory, connectionString);
            using var host = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PositionEvaluationScheduling:Enabled"] = "true",
                    ["PositionEvaluationScheduling:PollInterval"] = "00:00:01",
                    ["ApplicationEventOutboxDispatcher:Enabled"] = "true",
                    ["ApplicationEventOutboxDispatcher:PollingInterval"] = "00:00:01",
                }).Build();
                services.AddPositionEvaluationScheduling(configuration);
                services.AddApplicationEventOutboxDispatcher(configuration);
                services.Replace(ServiceDescriptor.Singleton<PositionEvaluationScheduleClock>(clock));
                services.RemoveAll<IMarketSnapshotService>();
                services.AddScoped<IMarketSnapshotService>(_ => new ScheduleTestMarket(now));
                services.AddSingleton<SignalRRegistrationLifetimeManager>();
                services.AddSingleton<HubLifetimeManager<UpdatesHub>>(
                    provider => provider.GetRequiredService<SignalRRegistrationLifetimeManager>());
            }));

            using var owner = host.CreateClient();
            owner.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA.AccessToken);
            using var other = host.CreateClient();
            other.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenB.AccessToken);
            var resource = $"/api/v1/positions/{position.Id.Value}/evaluation";
            using var before = await owner.GetAsync(resource);
            Assert.Equal(HttpStatusCode.NoContent, before.StatusCode);

            var registration = host.Services.GetRequiredService<SignalRRegistrationLifetimeManager>();
            await using var ownerConnection = CreateUpdatesConnection(tokenA.AccessToken, testServer: host.Server);
            await using var otherConnection = CreateUpdatesConnection(tokenB.AccessToken, testServer: host.Server);
            var ownerEvent = new TaskCompletionSource<PositionUpdatedMessageV1>(TaskCreationOptions.RunContinuationsAsynchronously);
            var otherEvent = new TaskCompletionSource<PositionUpdatedMessageV1>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var ownerSubscription = ownerConnection.On<PositionUpdatedMessageV1>(
                RealtimeEventNames.EvaluationUpdated, message =>
                {
                    if (message.PositionId == position.Id.Value)
                        ownerEvent.TrySetResult(message);
                });
            using var otherSubscription = otherConnection.On<PositionUpdatedMessageV1>(
                RealtimeEventNames.EvaluationUpdated, message =>
                {
                    if (message.PositionId == position.Id.Value)
                        otherEvent.TrySetResult(message);
                });
            await ownerConnection.StartAsync().WaitAsync(SignalRTimeout);
            await otherConnection.StartAsync().WaitAsync(SignalRTimeout);
            await WaitForSignalRRegistrationAsync(ownerConnection, registration, SignalRTimeout);
            await WaitForSignalRRegistrationAsync(otherConnection, registration, SignalRTimeout);

            await using var verification = new TradeSystemDbContext(options);
            using (var deadline = new CancellationTokenSource(SignalRTimeout))
            {
                while (!await verification.PositionEvaluationSchedules.AnyAsync(deadline.Token))
                    await Task.Delay(50, deadline.Token);
            }

            var schedule = await verification.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(now.AddMinutes(5), schedule.NextCheckAt);
            Assert.Null(schedule.LastSucceededAt);
            Assert.Null(schedule.LastCheckedAt);
            Assert.False(ownerEvent.Task.IsCompleted);

            clock.Set(schedule.NextCheckAt);
            Assert.Equal(position.Id.Value, (await ownerEvent.Task.WaitAsync(SignalRTimeout)).PositionId);
            using var after = await owner.GetAsync(resource);
            Assert.Equal(HttpStatusCode.OK, after.StatusCode);
            using var isolated = await other.GetAsync(resource);
            Assert.Equal(HttpStatusCode.NotFound, isolated.StatusCode);
            Assert.NotSame(otherEvent.Task, await Task.WhenAny(otherEvent.Task, Task.Delay(500)));

            var completed = await verification.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(schedule.NextCheckAt, completed.LastCheckedAt);
            Assert.Equal(completed.LastCheckedAt, completed.LastSucceededAt);
            Assert.Equal(schedule.NextCheckAt.AddMinutes(5), completed.NextCheckAt);
            Assert.Null(completed.LeaseToken);
        });

    [Fact]
    public Task Worker_retries_temporary_failures_and_recovers_abandoned_leases_after_restart() =>
        Fixture.WithIsolatedBusinessDatabaseAsync(async connectionString =>
        {
            var now = TimestampCanonicalizer.ToUtcMicroseconds(DateTimeOffset.UtcNow);
            var clock = new ControlledScheduleClock(now);
            var options = new DbContextOptionsBuilder<TradeSystemDbContext>().UseNpgsql(connectionString).Options;
            var position = await SeedScheduledPositionAsync(options, now);
            var owner = UserId.FromGuid(userId);
            var marketCalls = 0;
            var failNextMarket = false;
            var market = new ScheduleTestMarket(now, async token =>
            {
                var call = Interlocked.Increment(ref marketCalls);
                if (call == 2 || failNextMarket)
                {
                    failNextMarket = false;
                    throw new MarketDataUnavailableException("Test fixture");
                }
                if (call == 3 || call == 4)
                    await Task.Delay(Timeout.InfiniteTimeSpan, token);
            });
            using var root = new AuthenticationIntegrationFixture.ApiWebApplicationFactory(identityFactory, connectionString);
            using var host = root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["PositionEvaluationScheduling:MaxChecksPerSweep"] = "1",
                    ["PositionEvaluationScheduling:Interval"] = "00:00:30",
                    ["PositionEvaluationScheduling:AttemptTimeout"] = "00:00:05",
                    ["PositionEvaluationScheduling:LeaseDuration"] = "00:00:10",
                }).Build();
                services.AddPositionEvaluationScheduling(configuration);
                services.Replace(ServiceDescriptor.Singleton<PositionEvaluationScheduleClock>(clock));
                services.RemoveAll<IMarketSnapshotService>();
                services.AddScoped<IMarketSnapshotService>(_ => market);
            }));

            await using var db = new TradeSystemDbContext(options);
            await using (var scope = host.Services.CreateAsyncScope())
            {
                // Проверяем, что ручной сценарий сохраняет результат, не создавая расписание.
                var service = scope.ServiceProvider.GetRequiredService<PositionEvaluationService>();
                Assert.Equal(PositionEvaluationOutcome.Succeeded, (await service.EvaluateAsync(owner, position.Id)).Outcome);
                Assert.Empty(await db.PositionEvaluationSchedules.ToArrayAsync());
                Interlocked.Exchange(ref marketCalls, 0);
            }
            var recommendations = db.Recommendations.Where(r => r.PositionId == position.Id.Value && r.ContinuationContextJson != null);
            var recommendation = await recommendations.AsNoTracking().SingleAsync();
            clock.Set(recommendation.CreatedAt);
            var worker = host.Services.GetServices<IHostedService>().OfType<PositionEvaluationScheduleWorker>().Single();
            await worker.SweepAsync(default);
            var schedule = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(recommendation.CreatedAt.AddSeconds(30), schedule.NextCheckAt);
            Assert.Null(schedule.LastCheckedAt);
            Assert.Equal(0, marketCalls);

            // Проверяем две рекомендации с датой по разные стороны от срока.
            var early = recommendation.CreatedAt.AddSeconds(1);
            Assert.True(early < schedule.NextCheckAt);
            Assert.True(recommendation.ValidUntil > schedule.NextCheckAt);
            Assert.Equal(1, await recommendations.ExecuteUpdateAsync(update => update.SetProperty(r => r.NextEvaluationAt, early)));
            clock.Set(early);
            await worker.SweepAsync(default);
            Assert.Equal(0, marketCalls);
            Assert.Equal(1, await recommendations.ExecuteUpdateAsync(
                update => update.SetProperty(r => r.NextEvaluationAt, recommendation.ValidUntil)));

            clock.Set(schedule.NextCheckAt);
            await worker.SweepAsync(default);
            var success = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(schedule.NextCheckAt, success.LastSucceededAt);
            Assert.Equal(1, marketCalls);
            var assessmentsAfterSuccess = await db.PositionAssessments.CountAsync();
            var outboxAfterSuccess = await db.OutboxMessages.CountAsync();

            clock.Set(success.NextCheckAt);
            await worker.SweepAsync(default);
            var failure = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(success.NextCheckAt, failure.LastCheckedAt);
            Assert.Equal(success.LastSucceededAt, failure.LastSucceededAt);

            clock.Set(failure.NextCheckAt);
            await worker.SweepAsync(default);
            var timeout = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(failure.NextCheckAt, timeout.LastCheckedAt);
            Assert.Equal(success.LastSucceededAt, timeout.LastSucceededAt);
            Assert.Null(timeout.LeaseToken);
            Assert.Equal(assessmentsAfterSuccess, await db.PositionAssessments.CountAsync());
            Assert.Equal(outboxAfterSuccess, await db.OutboxMessages.CountAsync());

            clock.Set(timeout.NextCheckAt);
            using var stopping = new CancellationTokenSource();
            var interrupted = worker.SweepAsync(stopping.Token);
            using (var deadline = new CancellationTokenSource(SignalRTimeout))
            {
                while (Volatile.Read(ref marketCalls) < 4)
                    await Task.Delay(10, deadline.Token);
            }
            await stopping.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => interrupted);
            var abandoned = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(timeout.LastCheckedAt, abandoned.LastCheckedAt);
            Assert.NotNull(abandoned.LeaseUntil);

            var restartedWorker = ActivatorUtilities.CreateInstance<PositionEvaluationScheduleWorker>(host.Services);
            using (restartedWorker)
            {
                clock.Set(abandoned.LeaseUntil!.Value);
                await restartedWorker.SweepAsync(default);
            }
            var recovered = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
            Assert.Equal(abandoned.LeaseUntil, recovered.LastSucceededAt);
            Assert.Null(recovered.LeaseToken);
            Assert.Equal(assessmentsAfterSuccess + 1, await db.PositionAssessments.CountAsync());

            var lastSuccess = recovered.LastSucceededAt;
            var callsAfterRecovery = marketCalls;
            foreach (var trackingState in new[] { PositionTrackingState.Stale, PositionTrackingState.Unknown })
            {
                await db.Positions.Where(p => p.Id == position.Id.Value).ExecuteUpdateAsync(
                    update => update.SetProperty(p => p.TrackingState, trackingState));
                clock.Set(recovered.NextCheckAt);
                await worker.SweepAsync(default);
                recovered = await db.PositionEvaluationSchedules.AsNoTracking().SingleAsync();
                Assert.Equal(lastSuccess, recovered.LastSucceededAt);
                Assert.Equal(callsAfterRecovery, marketCalls);
                Assert.Equal(recovered.LastCheckedAt?.AddSeconds(30), recovered.NextCheckAt);
            }

            await db.Positions.Where(p => p.Id == position.Id.Value).ExecuteUpdateAsync(
                update => update.SetProperty(p => p.TrackingState, PositionTrackingState.Active));
            await worker.SweepAsync(default);
            Assert.Equal(callsAfterRecovery, marketCalls);

            var accountId = position.ExchangePositionKey.ExchangeAccountId.Value;
            await db.ExchangeAccounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(
                update => update.SetProperty(a => a.ConnectionStatus, ExchangeAccountConnectionStatus.Disabled));
            clock.Set(recovered.NextCheckAt);
            await worker.SweepAsync(default);
            Assert.Equal(callsAfterRecovery, marketCalls);
            await db.ExchangeAccounts.Where(a => a.Id == accountId).ExecuteUpdateAsync(
                update => update.SetProperty(a => a.ConnectionStatus, ExchangeAccountConnectionStatus.Unavailable));
            await worker.SweepAsync(default);
            Assert.Equal(callsAfterRecovery + 1, marketCalls);

            var second = await SeedScheduledPositionAsync(options, now, secondUserId);
            // Пройти до конца страницы и вернуться к началу, в том числе если UUID новой позиции меньше курсора.
            await worker.SweepAsync(default);
            await worker.SweepAsync(default);
            var pair = await db.PositionEvaluationSchedules.AsNoTracking().ToArrayAsync();
            Assert.Equal(2, pair.Length);
            var secondSchedule = Assert.Single(pair, row => row.PositionId == second.Id.Value);
            Assert.Null(secondSchedule.LastSucceededAt);
            clock.Set(pair.Max(row => row.NextCheckAt));
            var callsBeforeSweep = marketCalls;
            await worker.SweepAsync(default);
            Assert.Equal(callsBeforeSweep + 1, marketCalls);
            await worker.SweepAsync(default);
            Assert.Equal(callsBeforeSweep + 2, marketCalls);

            pair = await db.PositionEvaluationSchedules.AsNoTracking().ToArrayAsync();
            var next = pair.Max(row => row.NextCheckAt);
            clock.Set(next);
            failNextMarket = true;
            using var multiCheckWorker = new PositionEvaluationScheduleWorker(
                host.Services.GetRequiredService<IServiceScopeFactory>(),
                Options.Create(new PositionEvaluationScheduleOptions { MaxChecksPerSweep = 2 }),
                TimeProvider.System, NullLogger<PositionEvaluationScheduleWorker>.Instance);
            await multiCheckWorker.SweepAsync(default);
            Assert.Equal(callsBeforeSweep + 4, marketCalls);
            pair = await db.PositionEvaluationSchedules.AsNoTracking().ToArrayAsync();
            Assert.All(pair, row => Assert.Equal(next, row.LastCheckedAt));
            Assert.Single(pair, row => row.LastSucceededAt == next);
        });

    private async Task<Position> SeedScheduledPositionAsync(
        DbContextOptions<TradeSystemDbContext> options, DateTimeOffset now, Guid? ownerId = null)
    {
        var owner = UserId.FromGuid(ownerId ?? userId);
        var account = CreateBusinessAccount(owner.Value);
        var position = Position.Create(
            ExchangePositionKey.Create(account.Id, InstrumentId.From("BTCUSDT"), PositionSide.Long, 0),
            MarketCategory.Linear, SettlementAsset.From("USDT"), 1m, now, now,
            averageEntryPrice: 100m, positionValue: 100m, leverage: 2m, markPrice: 105m,
            liquidationPrice: 50m, stopLoss: 95m);
        var portfolio = PortfolioState.Create(
            account.Id, [position], new PortfolioCapitalState(1_000m, 800m, now, 1_000m),
            now, TimeSpan.FromMinutes(10), positionsFullyReconciled: true);

        await using var db = new TradeSystemDbContext(options);
        await db.Database.MigrateAsync();
        await new ExchangeAccountRepository(db).SaveAsync(owner, account, expectedVersion: null);
        await new PositionRepository(db).SaveAsync(owner, position, expectedVersion: null);
        await new PortfolioStateRepository(db).SaveAsync(owner, portfolio);
        return position;
    }

    private sealed class ControlledScheduleClock(DateTimeOffset initial) : PositionEvaluationScheduleClock
    {
        private long ticks = initial.UtcTicks;

        public void Set(DateTimeOffset now) => Interlocked.Exchange(ref ticks, now.UtcTicks);

        internal override Task<DateTimeOffset> GetUtcNowAsync(
            NpgsqlTransaction transaction, CancellationToken cancellationToken) =>
            Task.FromResult(new DateTimeOffset(Interlocked.Read(ref ticks), TimeSpan.Zero));
    }

    private sealed class ScheduleTestMarket(
        DateTimeOffset capturedAt, Func<CancellationToken, Task>? beforeSnapshot = null) : IMarketSnapshotService
    {
        public async Task<MarketSnapshot> BuildSnapshotAsync(
            ExchangeId exchangeId, string symbol, MarketCategory category, CancellationToken cancellationToken = default)
        {
            if (beforeSnapshot is not null)
                await beforeSnapshot(cancellationToken);

            var timeframe = new TimeframeAnalysisSnapshot
            {
                Timeframe = "4h",
                LastCandleOpenTimeUtc = capturedAt.AddMinutes(-1),
                LastCandle = new CandleSnapshot
                {
                    OpenTimeUtc = capturedAt.AddMinutes(-1),
                    Open = 105m,
                    High = 107m,
                    Low = 103m,
                    Close = 105m,
                    Volume = 100m,
                    Turnover = 10_500m,
                },
                Atr14 = 2m,
                AtrIsReliable = true,
                Trend = MarketTrend.Bullish,
                TrendStrengthScore = 0.8m,
            };

            return new MarketSnapshot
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
            };
        }
    }
}
