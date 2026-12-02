using Intelligence.TradeSystem.Api.Realtime.V1;
using Intelligence.TradeSystem.Application.Events;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests
{
    private static readonly TimeSpan SignalRTimeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Realtime_mapping_waits_for_the_current_connection_even_after_another_connection_is_registered()
    {
        var token = await IssueAccessTokenAsync();
        using var root = Fixture.CreateApiFactory();
        using var host = CreateRegistrationHost(root);
        var registration = host.Services.GetRequiredService<SignalRRegistrationLifetimeManager>();
        await using var connection = CreateUpdatesConnection(token.AccessToken, testServer: host.Server);
        await using var otherConnection = CreateUpdatesConnection(token.AccessToken, testServer: host.Server);
        var hold = registration.HoldNextRegistration();
        var waitObserved = new TaskCompletionSource<(string ConnectionId, Task Readiness)>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatches = 0;
        var mapping = VerifyRealtimeEventMappingAsync(
            connection,
            host.Services,
            SignalRTimeout,
            (id, task) => waitObserved.SetResult((id, task)),
            () => Interlocked.Increment(ref dispatches));
        try
        {
            var heldId = await hold.Entered.Task.WaitAsync(SignalRTimeout);
            var observed = await waitObserved.Task.WaitAsync(SignalRTimeout);
            Assert.Equal(connection.ConnectionId, heldId);
            Assert.Equal(heldId, observed.ConnectionId);
            Assert.Same(registration.GetRegistrationTask(heldId), observed.Readiness);
            Assert.False(observed.Readiness.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref dispatches));

            await otherConnection.StartAsync().WaitAsync(SignalRTimeout);
            await WaitForSignalRRegistrationAsync(otherConnection, registration, SignalRTimeout);
            var otherId = Assert.IsType<string>(otherConnection.ConnectionId);
            var otherReadiness = registration.GetRegistrationTask(otherId);

            Assert.NotEqual(heldId, otherId);
            Assert.NotSame(observed.Readiness, otherReadiness);
            Assert.True(otherReadiness.IsCompletedSuccessfully);
            Assert.False(observed.Readiness.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref dispatches));
        }
        finally
        {
            hold.Release();
            await mapping.WaitAsync(SignalRTimeout);
        }

        Assert.Equal(7, Volatile.Read(ref dispatches));
    }

    [Fact]
    public async Task Realtime_mapping_reports_registration_timeout_before_dispatch()
    {
        var token = await IssueAccessTokenAsync();
        using var root = Fixture.CreateApiFactory();
        using var host = CreateRegistrationHost(root);
        var registration = host.Services.GetRequiredService<SignalRRegistrationLifetimeManager>();
        await using var connection = CreateUpdatesConnection(token.AccessToken, testServer: host.Server);
        var hold = registration.HoldNextRegistration();
        var dispatches = 0;
        try
        {
            var error = await Assert.ThrowsAsync<TimeoutException>(() => VerifyRealtimeEventMappingAsync(
                connection,
                host.Services,
                TimeSpan.Zero,
                onDispatch: () => Interlocked.Increment(ref dispatches)));
            var heldId = await hold.Entered.Task.WaitAsync(SignalRTimeout);
            Assert.Equal(connection.ConnectionId, heldId);
            Assert.Contains("регистрации соединения SignalR", error.Message, StringComparison.Ordinal);
            Assert.Contains(heldId, error.Message, StringComparison.Ordinal);
            Assert.Equal(0, Volatile.Read(ref dispatches));
        }
        finally
        {
            hold.Release();
        }
    }

    [Fact]
    public async Task Realtime_mapping_reports_each_missing_application_event_at_delivery_timeout()
    {
        var unresolved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        (string Name, Task Completion)[] events =
        [
            (nameof(ExchangeAccountUpdatedEventV1), unresolved.Task),
            (nameof(ExchangeAccountSyncDegradedEventV1), unresolved.Task),
            (nameof(PortfolioUpdatedEventV1), Task.CompletedTask),
        ];

        var error = await Assert.ThrowsAsync<TimeoutException>(
            () => WaitForSignalRDeliveryAsync(events, TimeSpan.Zero));
        Assert.Contains("доставки событий SignalR", error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ExchangeAccountUpdatedEventV1), error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(ExchangeAccountSyncDegradedEventV1), error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(PortfolioUpdatedEventV1), error.Message, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Intelligence.TradeSystem.Api.Program> CreateRegistrationHost(
        AuthenticationIntegrationFixture.ApiWebApplicationFactory root) =>
        root.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<SignalRRegistrationLifetimeManager>();
            services.AddSingleton<HubLifetimeManager<UpdatesHub>>(
                provider => provider.GetRequiredService<SignalRRegistrationLifetimeManager>());
        }));

    private static async Task WaitForSignalRRegistrationAsync(
        HubConnection connection,
        SignalRRegistrationLifetimeManager registration,
        TimeSpan timeout,
        Action<string, Task>? onWait = null)
    {
        var connectionId = connection.ConnectionId;
        if (string.IsNullOrEmpty(connectionId))
            throw new InvalidOperationException("SignalR не вернул ConnectionId после StartAsync.");

        var ready = registration.GetRegistrationTask(connectionId);
        onWait?.Invoke(connectionId, ready);
        try
        {
            await ready.WaitAsync(timeout);
        }
        catch (TimeoutException exception)
        {
            throw new TimeoutException($"Истекло ожидание регистрации соединения SignalR {connectionId}.", exception);
        }
    }

    private static async Task WaitForSignalRDeliveryAsync(
        (string Name, Task Completion)[] events,
        TimeSpan timeout)
    {
        var all = Task.WhenAll(events.Select(item => item.Completion));
        try
        {
            await all.WaitAsync(timeout);
        }
        catch (TimeoutException exception)
        {
            if (all.IsCompleted)
            {
                await all;
                return;
            }

            var missing = events.Where(item => !item.Completion.IsCompletedSuccessfully).Select(item => item.Name).ToArray();
            if (missing.Length == 0)
            {
                await all;
                return;
            }

            throw new TimeoutException(
                $"Не удалось дождаться доставки событий SignalR. Отсутствуют {string.Join(", ", missing)}.",
                exception);
        }
    }
}
