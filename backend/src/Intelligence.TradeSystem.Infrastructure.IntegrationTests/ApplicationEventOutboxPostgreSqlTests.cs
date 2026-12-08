using System.Data.Common;
using Intelligence.TradeSystem.Api.Realtime.V1;
using Intelligence.TradeSystem.Infrastructure.Evaluation.Scheduling;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Infrastructure;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

[Collection("PostgreSql-A")]
public sealed class ApplicationEventOutboxPostgreSqlTests(PostgreSqlFixture fixture)
{
    internal static readonly DateTimeOffset CreatedAt = new(2026, 9, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(10);
    private const int MaxAttempts = 3;

    [Fact]
    public async Task Event_survives_context_restart_and_claim_is_exclusive_until_lease_expiry()
    {
        var applicationEvent = AccountEvent();
        await ResetAndWriteAsync(applicationEvent);
        await using var first = fixture.CreateContext();
        await using var second = fixture.CreateContext();
        var competed = await Task.WhenAll(
            new ApplicationEventOutbox(first).ClaimAsync(10, "a", Lease),
            new ApplicationEventOutbox(second).ClaimAsync(10, "b", Lease));
        var taken = Assert.Single(competed.SelectMany(claims => claims));
        Assert.Equal(applicationEvent.EventId, taken.EventId);

        await ExpireAsync(taken.EventId);
        var reclaimed = await ClaimOneAsync("c");
        Assert.NotEqual(taken.ClaimToken, reclaimed.ClaimToken);

        Assert.Equal(OutboxDeliveryOutcome.ClaimLost, await FinishAsync(taken, null));
        Assert.Equal(OutboxDeliveryOutcome.ClaimLost, await FinishAsync(taken, OutboxFailureCategory.HandlerFailed));
        Assert.Equal(OutboxDeliveryOutcome.ClaimLost, await FinishAsync(taken, OutboxFailureCategory.HandlerFailed, 1));
        Assert.Equal(OutboxDeliveryOutcome.RetryScheduled,
            await FinishAsync(reclaimed, OutboxFailureCategory.HandlerFailed));
        await using var checkRetry = fixture.CreateContext();
        var waiting = await checkRetry.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(1, waiting.AttemptCount);
        Assert.Equal(waiting.LastFailureAt + Retry, waiting.NextAttemptAt);
        Assert.Null(waiting.ClaimToken);
        await SetDueAsync(taken.EventId);
        Assert.Equal(OutboxDeliveryOutcome.Processed, await FinishAsync(await ClaimOneAsync(), null));
        var done = await checkRetry.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(1, done.AttemptCount);
        Assert.NotNull(done.ProcessedAt);
        Assert.Null(done.TerminalFailedAt);
    }

    [Theory]
    [InlineData(null, MaxAttempts)]
    [InlineData(OutboxFailureCategory.HandlerFailed, MaxAttempts)]
    [InlineData(OutboxFailureCategory.HandlerFailed, 1)]
    public async Task Lease_expiring_while_waiting_for_unchanged_row_rejects_every_outcome(
        OutboxFailureCategory? failure, int limit)
    {
        var applicationEvent = AccountEvent();
        await ResetAndWriteAsync(applicationEvent);
        var claim = await ClaimOneAsync(duration: TimeSpan.FromSeconds(3));
        await using var blocking = fixture.CreateContext();
        await using var transaction = await blocking.Database.BeginTransactionAsync();
        await ApplicationEventOutbox.LockMessageAsync(blocking, claim.EventId, CancellationToken.None);
        Assert.True(await ApplicationEventOutbox.ReadDatabaseNowAsync(blocking, CancellationToken.None) < claim.ClaimExpiresAt);

        var pendingFinish = FinishAsync(claim, failure, limit);
        await blocking.Database.ExecuteSqlRawAsync("SELECT pg_sleep(3.1)");
        Assert.False(pendingFinish.IsCompleted);
        await transaction.CommitAsync();

        Assert.Equal(OutboxDeliveryOutcome.ClaimLost, await pendingFinish);
        await using var read = fixture.CreateContext();
        var unchanged = await read.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Null(unchanged.ProcessedAt);
        Assert.Null(unchanged.TerminalFailedAt);
        Assert.Equal(0, unchanged.AttemptCount);
    }

    [Theory]
    [InlineData(3, OutboxFailureCategory.HandlerFailed)]
    [InlineData(3, OutboxFailureCategory.HandlerTimeout)]
    [InlineData(2, OutboxFailureCategory.NoHandlers)]
    [InlineData(2, OutboxFailureCategory.ContractInvalid)]
    public async Task Exhausted_budget_is_terminal_without_another_automatic_pickup(
        int budget, OutboxFailureCategory category)
    {
        var applicationEvent = AccountEvent();
        await ResetAndWriteAsync(applicationEvent);

        for (var index = 0; index < budget; index++)
        {
            var claim = await ClaimOneAsync();
            var delay = ApplicationEventOutboxDispatcherWorker.CalculateRetryDelay(Retry, claim.AttemptCount);
            await using var db = fixture.CreateContext();
            var outcome = await new ApplicationEventOutbox(db).FinishAsync(claim, category, budget, delay);
            var stored = await db.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.Equal(index + 1, stored.AttemptCount);
            if (index + 1 < budget)
            {
                Assert.Equal(OutboxDeliveryOutcome.RetryScheduled, outcome);
                Assert.Equal(stored.LastFailureAt + delay, stored.NextAttemptAt);
                await SetDueAsync(claim.EventId);
            }
            else
            {
                Assert.Equal(OutboxDeliveryOutcome.TerminalFailure, outcome);
                Assert.Equal(category, stored.LastFailureCategory);
                Assert.NotNull(stored.TerminalFailedAt);
                Assert.Null(stored.ProcessedAt);
            }
        }

        await SetDueAsync(applicationEvent.EventId);
        await using var restarted = fixture.CreateContext();
        Assert.Empty(await new ApplicationEventOutbox(restarted).ClaimAsync(10, "restart", Lease));
    }

    [Fact]
    public async Task Exhausted_lowered_limit_does_not_count_a_fictitious_failure()
    {
        var applicationEvent = AccountEvent();
        await ResetAndWriteAsync(applicationEvent);
        var first = await ClaimOneAsync();
        Assert.Equal(OutboxDeliveryOutcome.RetryScheduled,
            await FinishAsync(first, OutboxFailureCategory.HandlerFailed));
        await SetDueAsync(applicationEvent.EventId);
        var second = await ClaimOneAsync();
        Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
            await FinishAsync(second, OutboxFailureCategory.BudgetExhausted, 1));
        await using var db = fixture.CreateContext();
        var row = await db.OutboxMessages.SingleAsync();
        Assert.Equal(1, row.AttemptCount);
        Assert.Equal(OutboxFailureCategory.HandlerFailed, row.LastFailureCategory);
    }

    [Fact]
    public async Task Terminal_predecessor_holds_only_its_position_and_recovery_releases_the_successor()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var position = Guid.NewGuid();
        var first = Lifecycle(owner, account, position, 1);
        var second = Lifecycle(owner, account, position, 3);
        var independent = Lifecycle(owner, account, Guid.NewGuid(), 1);
        var isolated = AccountEvent();
        await ResetAndWriteAsync(first, second, independent, isolated);
        await using (var setup = fixture.CreateContext())
        {
            await SeedScopeAsync(setup, owner, account, position);
            setup.PositionChanges.AddRange(Change(first), Change(second));
            await setup.SaveChangesAsync();
            await setup.OutboxMessages.Where(row => row.EventId == first.EventId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.CreatedAt, CreatedAt.AddDays(-1)));
        }

        var firstClaim = await ClaimOneAsync("position");
        Assert.Equal(first.EventId, firstClaim.EventId);
        var otherA = await ClaimOneAsync("other-a");
        var otherB = await ClaimOneAsync("other-b");
        Assert.Equal(new[] { independent.EventId, isolated.EventId }.Order(),
            new[] { otherA.EventId, otherB.EventId }.Order());
        await using var operationsDb = fixture.CreateContext();
        await using var services = CreateHandlers();
        var operations = new OutboxOperations(operationsDb, services);
        var read = new ApplicationEventOutbox(operationsDb);
        Assert.Empty(await read.ClaimAsync(10, "cannot-pass-lease", Lease));

        Assert.Equal(OutboxDeliveryOutcome.RetryScheduled,
            await FinishAsync(firstClaim, OutboxFailureCategory.HandlerFailed));
        Assert.Empty(await read.ClaimAsync(10, "cannot-pass-retry", Lease));
        await SetDueAsync(first.EventId);
        var leasedAgain = await ClaimOneAsync();
        Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
            await FinishAsync(leasedAgain, OutboxFailureCategory.HandlerFailed, 2));
        Assert.Empty(await read.ClaimAsync(10, "cannot-pass-terminal", Lease));
        Assert.Equal(new OutboxStateCounts(1, 1, 0), await read.ReadStateCountsAsync());
        var visible = await operations.ReadAsync(null, 0, CancellationToken.None);
        Assert.Equal("terminal_failure", Assert.Single(visible, entry => entry.EventId == first.EventId).State);
        var held = Assert.Single(visible, entry => entry.EventId == second.EventId);
        Assert.Equal("held", held.State);
        Assert.Equal(first.EventId, held.HoldingEventId);
        Assert.DoesNotContain("after", System.Text.Json.JsonSerializer.Serialize(visible), StringComparison.OrdinalIgnoreCase);

        var operation = Guid.NewGuid();
        Assert.Equal(OutboxRecoveryResult.UnverifiedEvent,
            await operations.RequeueAsync(first.EventId, Guid.NewGuid(), 0, Guid.NewGuid(), CancellationToken.None));
        Assert.Equal(OutboxRecoveryResult.Requeued,
            await operations.RequeueAsync(first.EventId, owner, 0, operation, CancellationToken.None));
        var recovered = await ClaimOneAsync("recovery");
        Assert.Equal(first.EventId, recovered.EventId);
        Assert.Equal(1, recovered.DeliveryGeneration);
        Assert.Equal(0, recovered.AttemptCount);
        Assert.Equal(firstClaim.Payload, recovered.Payload);
        Assert.Equal(OutboxDeliveryOutcome.Processed, await FinishAsync(recovered, null));
        Assert.Equal(second.EventId, (await ClaimOneAsync("released")).EventId);
        Assert.Equal(OutboxRecoveryResult.AlreadyRequeued,
            await operations.RequeueAsync(first.EventId, owner, 0, operation, CancellationToken.None));
        Assert.Equal(OutboxRecoveryResult.OperationConflict,
            await operations.RequeueAsync(first.EventId, Guid.NewGuid(), 0, operation, CancellationToken.None));
        var audit = await operationsDb.OutboxRecoveries.AsNoTracking().SingleAsync();
        Assert.Equal(first.EventId, audit.EventId);
        Assert.Equal(2, audit.PreviousAttemptCount);
        Assert.Equal(owner, audit.UserId);
        Assert.False(string.IsNullOrEmpty(audit.DatabasePrincipal));
    }

    [Fact]
    public async Task Corrupt_payload_with_trusted_key_keeps_the_successor_held()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var position = Guid.NewGuid();
        var first = Lifecycle(owner, account, position, 1);
        var later = Lifecycle(owner, account, position, 2);
        await ResetAndWriteAsync(first, later);
        await using var db = fixture.CreateContext();
        await db.OutboxMessages.Where(row => row.EventId == first.EventId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.Payload, "{\"secret\":\"test-marker\"}"));
        var services = new ServiceCollection();
        services.AddDbContext<TradeSystemDbContext>(options => options.UseNpgsql(fixture.ConnectionString));
        services.AddScoped<IOutboxMessageStore, ApplicationEventOutbox>();
        await using var provider = services.BuildServiceProvider();
        var worker = CreateWorker(provider, budget: 1);
        await worker.DispatchOneAsync(await ClaimOneAsync(), CancellationToken.None);

        var operations = new OutboxOperations(db, provider);
        var hold = Assert.Single(await operations.ReadAsync(later.EventId, 0, CancellationToken.None));
        Assert.Equal(first.EventId, hold.HoldingEventId);
        var failed = Assert.Single(await operations.ReadAsync(first.EventId, 0, CancellationToken.None));
        Assert.Equal(nameof(OutboxFailureCategory.ContractInvalid), failed.FailureCategory);
        Assert.DoesNotContain("test-marker", System.Text.Json.JsonSerializer.Serialize(failed), StringComparison.Ordinal);
        Assert.Empty(await new ApplicationEventOutbox(db).ClaimAsync(10, "blocked", Lease));
    }

    [Fact]
    public async Task Concurrent_recovery_and_exact_replay_create_one_record_even_after_new_terminal_failure()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account);
        await ResetAndWriteAsync(applicationEvent);
        await using var setup = fixture.CreateContext();
        await SeedScopeAsync(setup, owner, account, Guid.NewGuid());
        Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
            await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerFailed, 1));

        await using var left = fixture.CreateContext();
        await using var right = fixture.CreateContext();
        await using var services = CreateHandlers();
        var first = new OutboxOperations(left, services);
        var second = new OutboxOperations(right, services);
        var operation = Guid.NewGuid();
        var results = await Task.WhenAll(
            first.RequeueAsync(applicationEvent.EventId, owner, 0, operation, CancellationToken.None),
            second.RequeueAsync(applicationEvent.EventId, owner, 0, operation, CancellationToken.None));
        Assert.Contains(OutboxRecoveryResult.Requeued, results);
        Assert.Contains(OutboxRecoveryResult.AlreadyRequeued, results);
        Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
            await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerTimeout, 1));
        Assert.Equal(OutboxRecoveryResult.AlreadyRequeued,
            await first.RequeueAsync(applicationEvent.EventId, owner, 0, operation, CancellationToken.None));
        Assert.Equal(OutboxRecoveryResult.StateChanged,
            await second.RequeueAsync(applicationEvent.EventId, owner, 0, Guid.NewGuid(), CancellationToken.None));
        Assert.Single(await setup.OutboxRecoveries.AsNoTracking().ToListAsync());
        await using var noHandlers = new ServiceCollection().BuildServiceProvider();
        Assert.Equal(OutboxRecoveryResult.UnverifiedEvent,
            await new OutboxOperations(setup, noHandlers)
                .RequeueAsync(applicationEvent.EventId, owner, 1, Guid.NewGuid(), CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Lost_commit_response_after_handler_is_resolved_from_postgresql(bool committed)
    {
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, Guid.NewGuid(), Guid.NewGuid());
        await ResetAndWriteAsync(applicationEvent);
        var claim = await ClaimOneAsync();
        var services = new ServiceCollection();
        services.AddDbContext<TradeSystemDbContext>(options => options.UseNpgsql(fixture.ConnectionString)
            .AddInterceptors(new LoseCommitResponse(committed)));
        services.AddScoped<IOutboxMessageStore, ApplicationEventOutbox>();
        var observed = new EventsSeen<ExchangeAccountUpdatedEventV1>();
        services.AddSingleton<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>>(observed);
        await using var provider = services.BuildServiceProvider();

        await CreateWorker(provider).DispatchOneAsync(claim, CancellationToken.None);

        await using var verification = fixture.CreateContext();
        var row = await verification.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(committed, row.ProcessedAt.HasValue);
        Assert.Equal(0, row.AttemptCount);
        Assert.Equal(applicationEvent.EventId, Assert.Single(observed.EventIds));
        if (!committed)
        {
            await ExpireAsync(claim.EventId);
            var reclaimed = await ClaimOneAsync();
            Assert.Equal(applicationEvent.EventId, reclaimed.EventId);
        }
    }

    [Fact]
    public async Task Recovery_uses_current_api_handler_registrations_for_all_persisted_types()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var position = Guid.NewGuid();
        var opened = ApplicationEventOutboxDispatcherTests.CreateOpenedEvent() with
        { UserId = owner, ExchangeAccountId = account, PositionId = position };
        var changed = Lifecycle(owner, account, position, 2);
        var closed = ApplicationEventOutboxDispatcherTests.CreateClosedEvent(position) with
        { UserId = owner, ExchangeAccountId = account };
        IApplicationEvent[] events =
        [
            opened, changed, closed,
            new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account),
            new ExchangeAccountSyncDegradedEventV1(Guid.NewGuid(), CreatedAt, owner, account,
                ExchangeId.Bybit, "positions_partial", null),
            new PortfolioUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account),
            new PositionEvaluationUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, position),
            new PositionMonitoringRecordedEventV1(Guid.NewGuid(), CreatedAt, owner, position,
                Guid.NewGuid(), Guid.NewGuid(), [new("funding", new("neutral"), new("positiveExtreme"))]),
        ];
        await ResetAndWriteAsync(events);
        await using var db = fixture.CreateContext();
        await SeedScopeAsync(db, owner, account, position);
        db.PositionChanges.AddRange(
            new()
            {
                PositionId = position, Sequence = 1, OccurredAt = opened.OccurredAt, Kind = opened.PositionChangeKind,
                Cause = opened.PositionChangeCause, TrackingStateAfter = PositionTrackingState.Active, AfterSize = 1m,
            },
            Change(changed),
            new()
            {
                PositionId = position, Sequence = 3, OccurredAt = closed.OccurredAt, Kind = closed.PositionChangeKind,
                Cause = closed.PositionChangeCause, TrackingStateAfter = PositionTrackingState.Closed, AfterSize = 0m,
            });
        await db.SaveChangesAsync();
        await db.OutboxMessages.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.TerminalFailedAt, CreatedAt));

        await using var provider = CreateProductionRegistrations().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var operations = new OutboxOperations(db, scope.ServiceProvider);

        foreach (var value in events)
        {
            Assert.Equal(OutboxRecoveryResult.Requeued, await operations.RequeueAsync(
                value.EventId, owner, 0, Guid.NewGuid(), CancellationToken.None));
        }

        Assert.Equal(events.Length, await db.OutboxRecoveries.CountAsync());
        Assert.All(await db.OutboxMessages.AsNoTracking().ToListAsync(), row => Assert.Equal(1, row.DeliveryGeneration));
    }

    [Fact]
    public async Task Recovery_without_audit_write_privilege_rolls_back_the_transition()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account);
        await ResetAndWriteAsync(applicationEvent);
        await using var admin = fixture.CreateContext();
        await SeedScopeAsync(admin, owner, account, Guid.NewGuid());
        await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerFailed, 1);
        await admin.Database.ExecuteSqlRawAsync("""
            CREATE ROLE outbox_without_journal NOLOGIN;
            GRANT SELECT, UPDATE ON outbox_messages TO outbox_without_journal;
            GRANT SELECT ON outbox_recoveries, exchange_accounts TO outbox_without_journal
            """);
        try
        {
            await using var restricted = fixture.CreateContext();
            await restricted.Database.OpenConnectionAsync();
            await restricted.Database.ExecuteSqlRawAsync("SET ROLE outbox_without_journal");
            await using var handlers = CreateHandlers();
            try
            {
                var error = await Assert.ThrowsAsync<DbUpdateException>(() =>
                    new OutboxOperations(restricted, handlers).RequeueAsync(
                        applicationEvent.EventId, owner, 0, Guid.NewGuid(), CancellationToken.None));
                Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                    Assert.IsType<PostgresException>(error.InnerException).SqlState);
            }
            finally
            {
                await restricted.Database.ExecuteSqlRawAsync("RESET ROLE");
                await restricted.Database.CloseConnectionAsync();
            }

            var unchanged = await admin.OutboxMessages.AsNoTracking().SingleAsync();
            Assert.NotNull(unchanged.TerminalFailedAt);
            Assert.Equal(0, unchanged.DeliveryGeneration);
            Assert.Empty(await admin.OutboxRecoveries.AsNoTracking().ToListAsync());
        }
        finally
        {
            await admin.Database.ExecuteSqlRawAsync("DROP OWNED BY outbox_without_journal; DROP ROLE outbox_without_journal");
        }
    }

    [Fact]
    public async Task Partial_handler_success_is_idempotent_when_the_same_position_event_is_retried()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var position = Guid.NewGuid();
        var lifecycle = Lifecycle(owner, account, position, 2);
        await ResetAndWriteAsync(lifecycle);
        await using var db = fixture.CreateContext();
        await SeedScopeAsync(db, owner, account, position);
        db.PositionChanges.Add(Change(lifecycle));
        await db.SaveChangesAsync();
        var appendedHandler = new FailOnceWhenCalled();
        var registrations = CreateProductionRegistrations();
        registrations.AddSingleton<IApplicationEventHandler<PositionChangedEventV1>>(appendedHandler);
        await using var services = registrations.BuildServiceProvider();
        var worker = CreateWorker(services);

        await worker.DispatchOneAsync(await ClaimOneAsync(), CancellationToken.None);
        var signal = await db.PositionEvaluationSignals.AsNoTracking().SingleAsync(row => row.PositionId == position);
        Assert.Equal(2, signal.LifecycleSeen);
        Assert.NotNull(signal.LifecycleRequestedAt);
        Assert.NotNull((await db.OutboxMessages.AsNoTracking().SingleAsync()).LastFailureAt);

        await SetDueAsync(lifecycle.EventId);
        await worker.DispatchOneAsync(await ClaimOneAsync(), CancellationToken.None);

        var afterRetry = await db.PositionEvaluationSignals.AsNoTracking().SingleAsync(row => row.PositionId == position);
        Assert.Equal(signal.LifecycleSeen, afterRetry.LifecycleSeen);
        Assert.Equal(signal.LifecycleRequestedAt, afterRetry.LifecycleRequestedAt);
        Assert.Equal(new[] { lifecycle.EventId, lifecycle.EventId }, appendedHandler.Deliveries);
        Assert.NotNull((await db.OutboxMessages.AsNoTracking().SingleAsync()).ProcessedAt);
    }

    [Fact]
    public async Task Terminal_lifecycle_delivery_does_not_prevent_position_reserve_from_being_claimed()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var position = Guid.NewGuid();
        var lifecycle = Lifecycle(owner, account, position, 1);
        await ResetAndWriteAsync(lifecycle);
        await using var db = fixture.CreateContext();
        await SeedScopeAsync(db, owner, account, position);
        db.PositionChanges.Add(Change(lifecycle));
        db.PositionEvaluationSchedules.Add(new() { PositionId = position, NextCheckAt = DateTimeOffset.UnixEpoch });
        await db.SaveChangesAsync();

        await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerFailed, 1);
        var reserve = new PositionEvaluationScheduleStore(db, new PositionEvaluationScheduleClock());
        var selected = Assert.IsType<PositionEvaluationLease>(await reserve.ClaimAsync(Lease, CancellationToken.None));

        Assert.Equal(position, selected.PositionId.Value);
        Assert.Equal(owner, selected.UserId.Value);
        Assert.False(selected.Early);
        Assert.False(await db.PositionEvaluationSignals.AnyAsync(row => row.PositionId == position));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Persisted_blank_type_spends_budget_and_cannot_be_requeued(string eventType)
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account);
        await ResetAndWriteAsync(applicationEvent);
        await using var db = fixture.CreateContext();
        await db.OutboxMessages.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.EventType, eventType));
        await using var provider = CreateProductionRegistrations().BuildServiceProvider();
        var worker = CreateWorker(provider, budget: 2);
        await worker.DispatchOneAsync(await ClaimOneAsync(), CancellationToken.None);
        await SetDueAsync(applicationEvent.EventId);
        await worker.DispatchOneAsync(await ClaimOneAsync(), CancellationToken.None);

        var row = await db.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(2, row.AttemptCount);
        Assert.Equal(OutboxFailureCategory.ContractInvalid, row.LastFailureCategory);
        Assert.NotNull(row.TerminalFailedAt);
        Assert.Empty(await new ApplicationEventOutbox(db).ClaimAsync(10, "restarted", Lease));
        Assert.Equal(OutboxRecoveryResult.UnverifiedEvent,
            await new OutboxOperations(db, provider).RequeueAsync(
                applicationEvent.EventId, owner, 0, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Stopping_worker_leaves_lease_recoverable_without_spending_the_budget()
    {
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, Guid.NewGuid(), Guid.NewGuid());
        await ResetAndWriteAsync(applicationEvent);
        await using var db = fixture.CreateContext();
        var original = await db.OutboxMessages.AsNoTracking().SingleAsync();
        var handler = new WaitForHostStop();
        var registrations = new ServiceCollection();
        registrations.AddDbContext<TradeSystemDbContext>(options => options.UseNpgsql(fixture.ConnectionString));
        registrations.AddScoped<IOutboxMessageStore, ApplicationEventOutbox>();
        registrations.AddSingleton<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>>(handler);
        await using var provider = registrations.BuildServiceProvider();
        using var worker = CreateWorker(provider);

        await worker.StartAsync(CancellationToken.None);
        try
        {
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10));
        }

        var stopped = await db.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.Equal(0, stopped.AttemptCount);
        Assert.Equal(original.NextAttemptAt, stopped.NextAttemptAt);
        Assert.NotNull(stopped.ClaimToken);
        Assert.Null(stopped.ProcessedAt);
        Assert.Null(stopped.TerminalFailedAt);
        await ExpireAsync(applicationEvent.EventId);
        var reclaimed = await ClaimOneAsync("restart");
        Assert.Equal(applicationEvent.EventId, reclaimed.EventId);
        Assert.Equal(0, reclaimed.AttemptCount);
        Assert.NotEqual(stopped.ClaimToken, reclaimed.ClaimToken);
        Assert.Equal(OutboxDeliveryOutcome.Processed, await FinishAsync(reclaimed, null));
    }

    [Theory]
    [InlineData("payload", OutboxRecoveryResult.UnverifiedEvent)]
    [InlineData("schema", OutboxRecoveryResult.UnverifiedEvent)]
    [InlineData("generation", OutboxRecoveryResult.StateChanged)]
    public async Task Recovery_rechecks_the_metadata_written_by_a_concurrent_holder_of_the_row_lock(
        string changedField, OutboxRecoveryResult outcome)
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var applicationEvent = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account);
        await ResetAndWriteAsync(applicationEvent);
        await using var editor = fixture.CreateContext();
        await SeedScopeAsync(editor, owner, account, Guid.NewGuid());
        Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
            await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerFailed, 1));

        await using var lockTransaction = await editor.Database.BeginTransactionAsync();
        var locked = Assert.IsType<Persistence.Entities.OutboxMessageEntity>(
            await ApplicationEventOutbox.LockMessageAsync(editor, applicationEvent.EventId, CancellationToken.None));
        await using var reader = fixture.CreateContext();
        await using var handlers = CreateHandlers();
        var pending = new OutboxOperations(reader, handlers).RequeueAsync(
            applicationEvent.EventId, owner, 0, Guid.NewGuid(), CancellationToken.None);

        switch (changedField)
        {
            case "payload":
                locked.Payload = ApplicationEventSerializer.Serialize(applicationEvent with { EventId = Guid.NewGuid() }).Payload;
                break;
            case "schema":
                locked.SchemaVersion = 99;
                break;
            case "generation":
                locked.DeliveryGeneration = 1;
                break;
        }

        await editor.SaveChangesAsync();
        await editor.Database.ExecuteSqlRawAsync("SELECT pg_sleep(0.15)");
        Assert.False(pending.IsCompleted);
        await lockTransaction.CommitAsync();

        Assert.Equal(outcome, await pending.WaitAsync(TimeSpan.FromSeconds(10)));
        var persisted = await reader.OutboxMessages.AsNoTracking().SingleAsync();
        Assert.NotNull(persisted.TerminalFailedAt);
        Assert.Equal(1, persisted.AttemptCount);
        Assert.Empty(await reader.OutboxRecoveries.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Concurrent_reuse_of_a_uuid_for_different_events_does_not_modify_the_second_event()
    {
        var owner = Guid.NewGuid();
        var account = Guid.NewGuid();
        var first = new ExchangeAccountUpdatedEventV1(Guid.NewGuid(), CreatedAt, owner, account);
        var second = first with { EventId = Guid.NewGuid() };
        await ResetAndWriteAsync(first, second);
        await using var check = fixture.CreateContext();
        await SeedScopeAsync(check, owner, account, Guid.NewGuid());
        for (var index = 0; index < 2; index++)
            Assert.Equal(OutboxDeliveryOutcome.TerminalFailure,
                await FinishAsync(await ClaimOneAsync(), OutboxFailureCategory.HandlerFailed, 1));

        await using var left = fixture.CreateContext();
        await using var right = fixture.CreateContext();
        await using var handlers = CreateHandlers();
        var operationId = Guid.NewGuid();
        var results = await Task.WhenAll(
            new OutboxOperations(left, handlers)
                .RequeueAsync(first.EventId, owner, 0, operationId, CancellationToken.None),
            new OutboxOperations(right, handlers)
                .RequeueAsync(second.EventId, owner, 0, operationId, CancellationToken.None));
        Assert.Contains(OutboxRecoveryResult.Requeued, results);
        Assert.Contains(OutboxRecoveryResult.OperationConflict, results);

        var reopened = Assert.Single(await check.OutboxMessages.AsNoTracking().Where(row => row.DeliveryGeneration == 1).ToListAsync());
        var retained = Assert.Single(await check.OutboxMessages.AsNoTracking().Where(row => row.DeliveryGeneration == 0).ToListAsync());
        var recorded = Assert.Single(await check.OutboxRecoveries.AsNoTracking().ToListAsync());
        Assert.Equal(reopened.EventId, recorded.EventId);
        Assert.NotNull(retained.TerminalFailedAt);
        Assert.Equal(1, retained.AttemptCount);
    }

    private sealed class WaitForHostStop : IApplicationEventHandler<ExchangeAccountUpdatedEventV1>
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task HandleAsync(ExchangeAccountUpdatedEventV1 applicationEvent, CancellationToken cancellationToken)
        {
            Started.TrySetResult();
            return Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private ServiceCollection CreateProductionRegistrations()
    {
        var config = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:TradeSystem"] = fixture.ConnectionString,
                ["CredentialProtection:ActiveKeyId"] = "local-test",
                ["CredentialProtection:Keys:local-test"] = Convert.ToBase64String(new byte[32]),
                ["PositionEvaluationScheduling:Enabled"] = "true",
                ["PositionEvaluationScheduling:EarlyTriggersEnabled"] = "true",
            }).Build();
        var services = new ServiceCollection();
        services.AddLogging().AddRealtimeV1();
        services.AddInfrastructure(config);
        services.AddPositionEvaluationScheduling(config);
        return services;
    }

    private sealed class FailOnceWhenCalled : IApplicationEventHandler<PositionChangedEventV1>
    {
        public List<Guid> Deliveries { get; } = [];

        public Task HandleAsync(PositionChangedEventV1 applicationEvent, CancellationToken cancellationToken)
        {
            Deliveries.Add(applicationEvent.EventId);
            if (Deliveries.Count == 1)
                throw new InvalidOperationException("Вторая обработка вернула ошибку.");
            return Task.CompletedTask;
        }
    }

    internal static PositionChangedEventV1 Lifecycle(Guid owner, Guid account, Guid position, int sequence) =>
        new(Guid.NewGuid(), CreatedAt.AddMinutes(sequence), owner, account, ExchangeId.Bybit, position, sequence,
            "BTCUSDT", MarketCategory.Linear, PositionSide.Long, 0, CreatedAt, CreatedAt.AddMinutes(sequence),
            null, PositionChangeKind.Increased, PositionChangeCause.ExchangeObservation, PositionTrackingState.Active,
            new(1m, 100m, 100m, 2m, 100m, null, null, 0m, null, null, null),
            new(2m, 100m, 200m, 2m, 100m, null, null, 0m, null, null, null));

    internal static async Task SeedScopeAsync(TradeSystemDbContext context, Guid owner, Guid account, Guid position)
    {
        context.ExchangeAccounts.Add(new()
        {
            Id = account, UserId = owner, ExchangeId = ExchangeId.Bybit, ProviderAccountId = account.ToString("D"),
            DisplayName = "Проверка outbox", ConnectionStatus = ExchangeAccountConnectionStatus.Connected,
            Capabilities = ExchangeAccountCapabilities.ReadPositions, Version = 1,
        });
        context.Positions.Add(new()
        {
            Id = position, ExchangeAccountId = account, InstrumentId = "BTCUSDT", PositionSide = PositionSide.Long,
            MarketCategory = MarketCategory.Linear, SettlementAsset = "USDT", Size = 2m, FirstDetectedAt = CreatedAt,
            LastObservedAt = CreatedAt, TrackingState = PositionTrackingState.Active, Version = 1,
        });
        await context.SaveChangesAsync();
    }

    internal static Persistence.Entities.PositionChangeEntity Change(PositionChangedEventV1 value) => new()
    {
        PositionId = value.PositionId, Sequence = value.PositionChangeSequence, OccurredAt = value.OccurredAt,
        Kind = value.PositionChangeKind, Cause = value.PositionChangeCause,
        TrackingStateAfter = value.TrackingStateAfter, BeforeSize = 1m, AfterSize = 2m,
    };

    private static ServiceProvider CreateHandlers() => new ServiceCollection()
        .AddSingleton<IApplicationEventHandler<PositionChangedEventV1>, EventsSeen<PositionChangedEventV1>>()
        .AddSingleton<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>, EventsSeen<ExchangeAccountUpdatedEventV1>>()
        .BuildServiceProvider();

    private static ApplicationEventOutboxDispatcherWorker CreateWorker(IServiceProvider services, int budget = 3) =>
        new(services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ApplicationEventOutboxDispatcherOptions { MaxDeliveryAttempts = budget }),
            TimeProvider.System, NullLogger<ApplicationEventOutboxDispatcherWorker>.Instance);

    private async Task ResetAndWriteAsync(params IApplicationEvent[] applicationEvents)
    {
        await using var db = fixture.CreateContext();
        await db.OutboxRecoveries.ExecuteDeleteAsync();
        await db.OutboxMessages.ExecuteDeleteAsync();
        await new ApplicationEventOutbox(db).AddRangeAsync(applicationEvents);
    }

    private async Task<OutboxMessageClaim> ClaimOneAsync(string worker = "worker", TimeSpan? duration = null)
    {
        await using var context = fixture.CreateContext();
        return Assert.Single(await new ApplicationEventOutbox(context).ClaimAsync(1, worker, duration ?? Lease));
    }

    private async Task<OutboxDeliveryOutcome> FinishAsync(
        OutboxMessageClaim claim, OutboxFailureCategory? failure, int budget = MaxAttempts)
    {
        await using var context = fixture.CreateContext();
        return await new ApplicationEventOutbox(context).FinishAsync(claim, failure, budget, Retry);
    }

    private async Task ExpireAsync(Guid eventId)
    {
        await using var db = fixture.CreateContext();
        await db.OutboxMessages.Where(row => row.EventId == eventId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ClaimExpiresAt, CreatedAt));
    }

    private async Task SetDueAsync(Guid eventId)
    {
        await using var db = fixture.CreateContext();
        await db.OutboxMessages.Where(row => row.EventId == eventId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.NextAttemptAt, CreatedAt));
    }

    private static ExchangeAccountSyncDegradedEventV1 AccountEvent() =>
        new(Guid.NewGuid(), CreatedAt, Guid.NewGuid(), Guid.NewGuid(), ExchangeId.Bybit, "positions_partial", null);

    private sealed class EventsSeen<TEvent> : IApplicationEventHandler<TEvent> where TEvent : IApplicationEvent
    {
        public List<Guid> EventIds { get; } = [];

        public Task HandleAsync(TEvent applicationEvent, CancellationToken cancellationToken)
        {
            EventIds.Add(applicationEvent.EventId);
            return Task.CompletedTask;
        }
    }

    private sealed class LoseCommitResponse(bool committed) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            committed ? ValueTask.FromResult(result) : throw new TimeoutException("Не записано.");

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default) => throw new TimeoutException("Сохранено без подтверждения.");
    }
}
