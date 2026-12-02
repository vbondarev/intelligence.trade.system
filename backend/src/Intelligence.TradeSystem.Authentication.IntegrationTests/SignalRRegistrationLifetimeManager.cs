using System.Collections.Concurrent;
using Intelligence.TradeSystem.Api.Realtime.V1;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

internal sealed class SignalRRegistrationLifetimeManager(ILogger<DefaultHubLifetimeManager<UpdatesHub>> logger)
    : DefaultHubLifetimeManager<UpdatesHub>(logger)
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> registrations = new(StringComparer.Ordinal);
    private RegistrationHold? nextRegistrationHold;

    public Task GetRegistrationTask(string connectionId) => RegistrationFor(connectionId).Task;

    public RegistrationHold HoldNextRegistration()
    {
        var hold = new RegistrationHold();
        if (Interlocked.CompareExchange(ref nextRegistrationHold, hold, null) is not null)
            throw new InvalidOperationException("Удержание следующей регистрации уже задано.");

        return hold;
    }

    public override async Task OnConnectedAsync(HubConnectionContext connection)
    {
        var hold = Interlocked.Exchange(ref nextRegistrationHold, null);
        if (hold is not null)
        {
            hold.Entered.TrySetResult(connection.ConnectionId);
            await hold.Released.Task.WaitAsync(TimeSpan.FromSeconds(10), connection.ConnectionAborted);
        }

        await base.OnConnectedAsync(connection);
        RegistrationFor(connection.ConnectionId).TrySetResult();
    }

    private TaskCompletionSource RegistrationFor(string connectionId) =>
        registrations.GetOrAdd(connectionId, static _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    internal sealed class RegistrationHold
    {
        internal TaskCompletionSource<string> Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => Released.TrySetResult();
    }
}
