using System.Collections.Concurrent;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

public sealed class ApplicationEventOutboxDispatcherTests
{


    [Fact]
    public void Dispatcher_is_enabled_by_default_and_instance_id_is_bounded()
    {
        Assert.True(new ApplicationEventOutboxDispatcherOptions().Enabled);
        Assert.InRange(
            ApplicationEventOutboxDispatcherWorker.CreateInstanceId().Length,
            1,
            128);
    }

    [Fact]
    public void Explicitly_enabled_configuration_registers_the_worker()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:TradeSystem"] = "Host=localhost;Database=test",
                ["ApplicationEventOutboxDispatcher:Enabled"] = "true",
            })
            .Build();
        var services = new ServiceCollection();

        services.AddApplicationEventOutboxDispatcher(configuration);

        Assert.Contains(
            services,
            descriptor => descriptor.ServiceType == typeof(IHostedService) &&
                          descriptor.ImplementationType ==
                          typeof(ApplicationEventOutboxDispatcherWorker));
    }

    [Fact]
    public void Options_validation_accepts_defaults()
    {
        var result = new ApplicationEventOutboxDispatcherOptionsValidator().Validate(
            Options.DefaultName,
            new ApplicationEventOutboxDispatcherOptions());

        Assert.True(result.Succeeded);
    }

    [Fact]
    public void Options_validation_rejects_non_positive_values()
    {
        var result = new ApplicationEventOutboxDispatcherOptionsValidator().Validate(
            Options.DefaultName,
            new ApplicationEventOutboxDispatcherOptions
            {
                PollingInterval = TimeSpan.Zero,
                BatchSize = 0,
                MaxConcurrency = 0,
                MaxDeliveryAttempts = 0,
                ClaimDuration = TimeSpan.Zero,
                RetryBaseDelay = TimeSpan.Zero,
            });

        Assert.Equal(ValidateOptionsResult.Fail(
            [
                "ApplicationEventOutboxDispatcher:PollingInterval must be greater than zero.",
                "ApplicationEventOutboxDispatcher:BatchSize must be greater than zero.",
                "ApplicationEventOutboxDispatcher:MaxConcurrency must be greater than zero.",
                "ApplicationEventOutboxDispatcher:MaxDeliveryAttempts must be greater than zero.",
                "ApplicationEventOutboxDispatcher:ClaimDuration must be greater than zero.",
                "ApplicationEventOutboxDispatcher:RetryBaseDelay must be greater than zero.",
            ]).FailureMessage,
            result.FailureMessage);
    }

    [Fact]
    public void Options_validation_rejects_values_above_maximums()
    {
        var result = new ApplicationEventOutboxDispatcherOptionsValidator().Validate(
            Options.DefaultName,
            new ApplicationEventOutboxDispatcherOptions
            {
                PollingInterval = ApplicationEventOutboxDispatcherOptions.MaximumPollingInterval.Add(
                    TimeSpan.FromTicks(1)),
                ClaimDuration = ApplicationEventOutboxDispatcherOptions.MaximumClaimDuration.Add(
                    TimeSpan.FromTicks(1)),
                RetryBaseDelay = ApplicationEventOutboxDispatcherOptions.MaximumRetryBaseDelay.Add(
                    TimeSpan.FromTicks(1)),
            });

        Assert.Equal(ValidateOptionsResult.Fail(
            [
                "ApplicationEventOutboxDispatcher:PollingInterval must not exceed fifteen minutes.",
                "ApplicationEventOutboxDispatcher:ClaimDuration must not exceed one hour.",
                "ApplicationEventOutboxDispatcher:RetryBaseDelay must not exceed one hour.",
            ]).FailureMessage,
            result.FailureMessage);
    }

    [Fact]
    public async Task Success_dispatches_typed_event_and_marks_it_processed()
    {
        var store = new InMemoryOutboxStore();
        var received = new List<PositionOpenedEventV1>();
        var handler = new RecordingOpenedHandler(received);
        using var fixture = CreateDispatcher(store, handler);
        var applicationEvent = CreateOpenedEvent();
        var claim = CreateClaim(applicationEvent);

        await fixture.Worker.DispatchOneAsync(claim, CancellationToken.None);

        Assert.Single(received);
        Assert.Equal(applicationEvent.EventId, received[0].EventId);
        Assert.Equal(applicationEvent.PositionChangeSequence, received[0].PositionChangeSequence);
        Assert.Single(store.Processed);
        Assert.Empty(store.Retries);
    }

    [Fact]
    public async Task Handler_failure_leaves_event_pending_and_schedules_retry()
    {
        var store = new InMemoryOutboxStore();
        using var fixture = CreateDispatcher(
            store,
            new RecordingOpenedHandler([], throwOnHandle: true));

        await fixture.Worker.DispatchOneAsync(CreateClaim(CreateOpenedEvent()),
            CancellationToken.None);

        Assert.Empty(store.Processed);
        Assert.Single(store.Retries);
    }

    [Fact]
    public async Task No_handler_does_not_mark_event_processed()
    {
        var store = new InMemoryOutboxStore();
        using var fixture = CreateDispatcher(store);

        await fixture.Worker.DispatchOneAsync(CreateClaim(CreateOpenedEvent()),
            CancellationToken.None);

        Assert.Empty(store.Processed);
        Assert.Single(store.Retries);
    }

    [Theory]
    [InlineData("future.unknown", 1, "{\"eventType\":\"future.unknown\",\"schemaVersion\":1}")]
    [InlineData("position.opened", 99, "{\"eventType\":\"position.opened\",\"schemaVersion\":1}")]
    [InlineData("position.opened", 1, "{")]
    public async Task Invalid_event_contracts_remain_retriable(
        string eventType,
        int schemaVersion,
        string payload)
    {
        var store = new InMemoryOutboxStore();
        using var fixture = CreateDispatcher(store);
        var claim = CreateClaim(
            CreateOpenedEvent(),
            eventType,
            schemaVersion,
            payload);

        await fixture.Worker.DispatchOneAsync(claim, CancellationToken.None);

        Assert.Empty(store.Processed);
        Assert.Single(store.Retries);
    }

    [Fact]
    public async Task Stale_claim_cannot_mark_a_reclaimed_event_processed()
    {
        var store = new InMemoryOutboxStore { MarkProcessedResult = false };
        var received = new List<PositionOpenedEventV1>();
        using var fixture = CreateDispatcher(
            store,
            new RecordingOpenedHandler(received));

        await fixture.Worker.DispatchOneAsync(CreateClaim(CreateOpenedEvent()),
            CancellationToken.None);

        Assert.Single(received);
        Assert.Empty(store.Processed);
        Assert.Empty(store.Retries);
    }

    [Fact]
    public async Task Resource_events_are_dispatched_through_their_typed_handlers()
    {
        var store = new InMemoryOutboxStore();
        var openedEvents = new List<PositionOpenedEventV1>();
        var changedEvents = new List<PositionChangedEventV1>();
        var closedEvents = new List<PositionClosedEventV1>();
        var degradedEvents = new List<ExchangeAccountSyncDegradedEventV1>();
        var accountEvents = new List<ExchangeAccountUpdatedEventV1>();
        var portfolioEvents = new List<PortfolioUpdatedEventV1>();
        var evaluationEvents = new List<PositionEvaluationUpdatedEventV1>();
        var monitoringEvents = new List<PositionMonitoringRecordedEventV1>();
        using var fixture = CreateDispatcher(
            store,
            handler: new RecordingEventHandler<PositionOpenedEventV1>(openedEvents),
            changedHandler: new RecordingEventHandler<PositionChangedEventV1>(changedEvents),
            closedHandler: new RecordingEventHandler<PositionClosedEventV1>(closedEvents),
            degradedHandler: new RecordingEventHandler<ExchangeAccountSyncDegradedEventV1>(degradedEvents),
            accountHandler: new RecordingEventHandler<ExchangeAccountUpdatedEventV1>(accountEvents),
            portfolioHandler: new RecordingEventHandler<PortfolioUpdatedEventV1>(portfolioEvents),
            evaluationHandler: new RecordingEventHandler<PositionEvaluationUpdatedEventV1>(evaluationEvents),
            monitoringHandler: new RecordingEventHandler<PositionMonitoringRecordedEventV1>(monitoringEvents));
        var userId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var positionId = Guid.NewGuid();
        var occurredAt = OccurredAt.AddMinutes(1);
        IApplicationEvent[] events =
        [
            CreateOpenedEvent() with { UserId = userId, ExchangeAccountId = accountId, PositionId = positionId },
            CreateChangedEvent(positionId, 2) with { UserId = userId, ExchangeAccountId = accountId },
            CreateClosedEvent(positionId) with { UserId = userId, ExchangeAccountId = accountId },
            new ExchangeAccountSyncDegradedEventV1(
                Guid.NewGuid(),
                occurredAt,
                userId,
                accountId,
                ExchangeId.Bybit,
                "positions_partial",
                OccurredAt),
            new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), occurredAt, userId, accountId),
            new PortfolioUpdatedEventV1(Guid.NewGuid(), occurredAt, userId, accountId),
            new PositionEvaluationUpdatedEventV1(Guid.NewGuid(), occurredAt, userId, positionId),
            new PositionMonitoringRecordedEventV1(Guid.NewGuid(), occurredAt, userId, positionId,
                Guid.NewGuid(), Guid.NewGuid(), [new("funding", new("neutral"), new("positiveExtreme"))]),
        ];

        foreach (var applicationEvent in events)
        {
            var serialized = ApplicationEventSerializer.Serialize(applicationEvent);
            var roundTripped = ApplicationEventSerializer.Deserialize(
                serialized.EventType, serialized.SchemaVersion, serialized.Payload);
            await fixture.Worker.DispatchOneAsync(CreateClaim(roundTripped), CancellationToken.None);
        }

        Assert.Single(openedEvents);
        Assert.Single(changedEvents);
        Assert.Single(closedEvents);
        Assert.Single(degradedEvents);
        Assert.Single(accountEvents);
        Assert.Single(portfolioEvents);
        Assert.Single(evaluationEvents);
        Assert.Equal("funding", Assert.Single(Assert.Single(monitoringEvents).Changes).Kind);
        Assert.Equal(events.Select(item => item.EventId).Order(), store.Processed.Select(item => item.EventId).Order());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_commit_response_reads_outcome_without_writing_retry(bool committed)
    {
        var store = new InMemoryOutboxStore { LoseCommitResponse = true, MarkProcessedResult = committed };
        var recipients = new List<PositionOpenedEventV1>();
        using var fixture = CreateDispatcher(store, new RecordingOpenedHandler(recipients));
        var claim = CreateClaim(CreateOpenedEvent());

        await fixture.Worker.DispatchOneAsync(claim, CancellationToken.None);

        Assert.True(store.ReadPersistedResult);
        Assert.Empty(store.Retries);
        Assert.Equal(claim.EventId, Assert.Single(recipients).EventId);
        Assert.Equal(committed, !store.Processed.IsEmpty);
    }

    [Fact]
    public async Task Handler_deadline_is_a_confirmed_failure()
    {
        var store = new InMemoryOutboxStore();
        var clock = new DeadlineClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new CallbackOpenedHandler((_, token) =>
        {
            entered.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        using var fixture = CreateDispatcher(store, handler, clock: clock);

        var dispatch = fixture.Worker.DispatchOneAsync(CreateClaim(CreateOpenedEvent()), CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        clock.Expire();
        await dispatch.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(OutboxFailureCategory.HandlerTimeout, Assert.Single(store.Retries));
        Assert.Empty(store.Processed);
    }

    [Fact]
    public async Task Slow_handler_does_not_prevent_claiming_new_work_with_a_free_slot()
    {
        var store = new InMemoryOutboxStore();
        var slow = CreateOpenedEvent();
        var healthy = CreateOpenedEvent();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthyCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = new CallbackOpenedHandler((value, token) =>
        {
            if (value.EventId == slow.EventId)
            {
                entered.TrySetResult();
                return Task.Delay(Timeout.InfiniteTimeSpan, token);
            }

            healthyCalled.TrySetResult();
            return Task.CompletedTask;
        });
        using var fixture = CreateDispatcher(store, handler);
        store.Ready.Enqueue(CreateClaim(slow));
        await fixture.Worker.StartAsync(CancellationToken.None);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            store.Ready.Enqueue(CreateClaim(healthy));
            await healthyCalled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await fixture.Worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private sealed class CallbackOpenedHandler(
        Func<PositionOpenedEventV1, CancellationToken, Task> handle) : IApplicationEventHandler<PositionOpenedEventV1>
    {
        public Task HandleAsync(PositionOpenedEventV1 applicationEvent, CancellationToken cancellationToken = default) =>
            handle(applicationEvent, cancellationToken);
    }

    private sealed class DeadlineClock : TimeProvider
    {
        private ManualTimer? timer;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var created = new ManualTimer(callback, state);
            timer = created;
            return created;
        }

        public void Expire() => timer!.Fire();

        private sealed class ManualTimer(TimerCallback callback, object? state) : ITimer
        {
            public void Fire() => callback(state);
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;
            public void Dispose() { }
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task Worker_recovers_from_claim_failure_without_spending_an_attempt()
    {
        var store = new InMemoryOutboxStore(failFirstClaim: true);
        var claim = CreateClaim(CreateOpenedEvent());
        store.Ready.Enqueue(claim);
        using var fixture = CreateDispatcher(store, new RecordingOpenedHandler([]));

        await fixture.Worker.StartAsync(CancellationToken.None);
        try
        {
            await store.Finished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await fixture.Worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }

        Assert.Equal(1, store.ClaimFailures);
        Assert.Equal(claim.EventId, Assert.Single(store.Processed).EventId);
        Assert.Empty(store.Retries);
    }

    private static DispatcherFixture CreateDispatcher(
        InMemoryOutboxStore store,
        IApplicationEventHandler<PositionOpenedEventV1>? handler = null,
        IApplicationEventHandler<PositionChangedEventV1>? changedHandler = null,
        IApplicationEventHandler<PositionClosedEventV1>? closedHandler = null,
        IApplicationEventHandler<ExchangeAccountSyncDegradedEventV1>? degradedHandler = null,
        IApplicationEventHandler<ExchangeAccountUpdatedEventV1>? accountHandler = null,
        IApplicationEventHandler<PortfolioUpdatedEventV1>? portfolioHandler = null,
        IApplicationEventHandler<PositionEvaluationUpdatedEventV1>? evaluationHandler = null,
        IApplicationEventHandler<PositionMonitoringRecordedEventV1>? monitoringHandler = null,
        TimeProvider? clock = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOutboxMessageStore>(store);
        if (handler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PositionOpenedEventV1>>(handler);
        }
        if (changedHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PositionChangedEventV1>>(changedHandler);
        }
        if (closedHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PositionClosedEventV1>>(closedHandler);
        }
        if (degradedHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<ExchangeAccountSyncDegradedEventV1>>(degradedHandler);
        }
        if (accountHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>>(accountHandler);
        }
        if (portfolioHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PortfolioUpdatedEventV1>>(portfolioHandler);
        }
        if (evaluationHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PositionEvaluationUpdatedEventV1>>(evaluationHandler);
        }
        if (monitoringHandler is not null)
        {
            services.AddSingleton<IApplicationEventHandler<PositionMonitoringRecordedEventV1>>(monitoringHandler);
        }

        var provider = services.BuildServiceProvider();
        var worker = new ApplicationEventOutboxDispatcherWorker(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ApplicationEventOutboxDispatcherOptions
            {
                Enabled = true,
                MaxConcurrency = 2,
                RetryBaseDelay = TimeSpan.FromSeconds(1),
                PollingInterval = TimeSpan.FromMilliseconds(20),
            }),
            clock ?? new FixedTimeProvider(OccurredAt.AddMinutes(10)),
            NullLogger<ApplicationEventOutboxDispatcherWorker>.Instance);
        return new DispatcherFixture(provider, worker);
    }

    private static OutboxMessageClaim CreateClaim(
        PositionOpenedEventV1 applicationEvent,
        string? eventType = null,
        int? schemaVersion = null,
        string? payload = null) =>
        CreateClaimCore(
            applicationEvent,
            eventType ?? applicationEvent.EventType,
            schemaVersion ?? applicationEvent.SchemaVersion,
            applicationEvent.OccurredAt,
            payload ?? ApplicationEventSerializer.Serialize(applicationEvent).Payload);

    private static OutboxMessageClaim CreateClaim(
        PositionChangedEventV1 applicationEvent) =>
        CreateClaim((IApplicationEvent)applicationEvent);

    private static OutboxMessageClaim CreateClaim(IApplicationEvent applicationEvent) =>
        CreateClaimCore(
            applicationEvent,
            applicationEvent.EventType,
            applicationEvent.SchemaVersion,
            applicationEvent.OccurredAt,
            ApplicationEventSerializer.Serialize(applicationEvent).Payload);

    private static OutboxMessageClaim CreateClaimCore(
        IApplicationEvent applicationEvent,
        string eventType,
        int schemaVersion,
        DateTimeOffset occurredAt,
        string payload) =>
        new(
            applicationEvent.EventId,
            eventType,
            schemaVersion,
            occurredAt,
            payload,
            OccurredAt,
            0,
            "claim-owner",
            Guid.NewGuid(),
            OccurredAt,
            OccurredAt.AddMinutes(5),
            LifecycleKey: OutboxLifecycleKey.From(applicationEvent));

    internal static PositionOpenedEventV1 CreateOpenedEvent() =>
        new(
            Guid.NewGuid(),
            OccurredAt,
            Guid.NewGuid(),
            Guid.NewGuid(),
            ExchangeId.Bybit,
            Guid.NewGuid(),
            1,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            OccurredAt,
            OccurredAt,
            null,
            PositionChangeKind.New,
            PositionChangeCause.InitialObservation,
            PositionTrackingState.Active,
            null,
            new PositionStateEventPayloadV1(
                1m,
                100m,
                100m,
                2m,
                100m,
                null,
                null,
                0m,
                null,
                null,
                null));

    private static PositionChangedEventV1 CreateChangedEvent(
        Guid positionId,
        int sequence) =>
        new(
            Guid.NewGuid(),
            OccurredAt.AddMinutes(sequence),
            Guid.NewGuid(),
            Guid.NewGuid(),
            ExchangeId.Bybit,
            positionId,
            sequence,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            OccurredAt,
            OccurredAt.AddMinutes(sequence),
            null,
            PositionChangeKind.Increased,
            PositionChangeCause.ExchangeObservation,
            PositionTrackingState.Active,
            new PositionStateEventPayloadV1(
                1m,
                100m,
                100m,
                2m,
                100m,
                null,
                null,
                0m,
                null,
                null,
                null),
            new PositionStateEventPayloadV1(
                2m,
                100m,
                200m,
                2m,
                100m,
                null,
                null,
                0m,
                null,
                null,
                null));

    internal static PositionClosedEventV1 CreateClosedEvent(Guid positionId) =>
        new(
            Guid.NewGuid(),
            OccurredAt.AddMinutes(3),
            Guid.NewGuid(),
            Guid.NewGuid(),
            ExchangeId.Bybit,
            positionId,
            3,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            OccurredAt,
            OccurredAt.AddMinutes(3),
            OccurredAt.AddMinutes(3),
            PositionChangeKind.Closed,
            PositionChangeCause.MissingFromCompleteObservation,
            PositionTrackingState.Closed,
            new PositionStateEventPayloadV1(
                1m,
                100m,
                100m,
                2m,
                100m,
                null,
                null,
                0m,
                null,
                null,
                null),
            new PositionStateEventPayloadV1(
                0m,
                0m,
                0m,
                2m,
                100m,
                null,
                null,
                0m,
                null,
                null,
                null));

    private static readonly DateTimeOffset OccurredAt =
        new(2026, 9, 9, 10, 0, 0, TimeSpan.Zero);

    private sealed record DispatcherFixture(
        ServiceProvider Provider,
        ApplicationEventOutboxDispatcherWorker Worker) : IDisposable
    {
        public void Dispose() => Provider.Dispose();
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class RecordingOpenedHandler(
        List<PositionOpenedEventV1> received,
        bool throwOnHandle = false)
        : IApplicationEventHandler<PositionOpenedEventV1>
    {
        public Task HandleAsync(
            PositionOpenedEventV1 applicationEvent,
            CancellationToken cancellationToken = default)
        {
            if (throwOnHandle)
                throw new InvalidOperationException("Injected handler failure.");

            received.Add(applicationEvent);
            return Task.CompletedTask;
        }

    }

    private sealed class RecordingEventHandler<TEvent>(
        List<TEvent> received) : IApplicationEventHandler<TEvent>
        where TEvent : IApplicationEvent
    {
        public Task HandleAsync(
            TEvent applicationEvent,
            CancellationToken cancellationToken = default)
        {
            received.Add(applicationEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryOutboxStore(bool failFirstClaim = false) : IOutboxMessageStore
    {
        private int failFirstClaimPending = failFirstClaim ? 1 : 0;

        public int ClaimFailures { get; private set; }
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentQueue<OutboxMessageClaim> Processed { get; } = new();
        public ConcurrentQueue<OutboxFailureCategory> Retries { get; } = new();
        public bool MarkProcessedResult { get; set; } = true;
        public bool LoseCommitResponse { get; set; }
        public bool ReadPersistedResult { get; private set; }
        public TimeSpan LeaseLeft { get; set; } = TimeSpan.FromMinutes(3);
        public ConcurrentQueue<OutboxMessageClaim> Ready { get; } = new();

        public Task<IReadOnlyList<OutboxMessageClaim>> ClaimAsync(int batchSize, string claimedBy,
            TimeSpan claimDuration, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref failFirstClaimPending, 0) == 1)
            {
                ClaimFailures++;
                throw new InvalidOperationException("Сбой при подборе.");
            }

            var claims = new List<OutboxMessageClaim>();
            while (claims.Count < batchSize && Ready.TryDequeue(out var claim))
                claims.Add(claim);
            return Task.FromResult<IReadOnlyList<OutboxMessageClaim>>(claims);
        }

        public Task<TimeSpan> GetRemainingLeaseAsync(OutboxMessageClaim claim,
            CancellationToken cancellationToken = default) => Task.FromResult(LeaseLeft);

        public Task<OutboxDeliveryOutcome> FinishAsync(OutboxMessageClaim claim, OutboxFailureCategory? failureCategory,
            int maxAttempts, TimeSpan retryDelay, CancellationToken cancellationToken = default)
        {
            if (failureCategory is { } category)
            {
                Retries.Enqueue(category);
                return Task.FromResult(OutboxDeliveryOutcome.RetryScheduled);
            }
            if (MarkProcessedResult)
                Processed.Enqueue(claim);
            Finished.TrySetResult();
            if (LoseCommitResponse)
                throw new InvalidOperationException("Подтверждение записи потеряно.");
            return Task.FromResult(MarkProcessedResult
                ? OutboxDeliveryOutcome.Processed : OutboxDeliveryOutcome.ClaimLost);
        }

        public Task<string> ReadOutcomeAsync(OutboxMessageClaim claim, CancellationToken cancellationToken = default)
        {
            ReadPersistedResult = true;
            return Task.FromResult(Processed.IsEmpty ? "pending" : "processed");
        }

        public Task<OutboxStateCounts> ReadStateCountsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new OutboxStateCounts(0, 0, 0));
    }
}