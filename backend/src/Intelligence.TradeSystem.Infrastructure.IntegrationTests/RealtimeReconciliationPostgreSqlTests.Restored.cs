using System.Collections.Concurrent;
using Intelligence.TradeSystem.Application.Realtime.Observations;
using Intelligence.TradeSystem.Application.Realtime.State;
using Xunit;
using Checkpoint = Intelligence.TradeSystem.Infrastructure.Realtime.ExchangeRealtimeObservationSupervisor.Checkpoint;
using Phase = Intelligence.TradeSystem.Infrastructure.Realtime.ExchangeRealtimeObservationSupervisor.Phase;

namespace Intelligence.TradeSystem.Infrastructure.IntegrationTests;

public sealed partial class RealtimeReconciliationPostgreSqlTests
{
    [Theory]
    [InlineData((int)Phase.BeforeSignalCapture, false, false)]
    [InlineData((int)Phase.AfterSignalCapture, false, false)]
    [InlineData((int)Phase.BeforeSignalCapture, true, false)]
    [InlineData((int)Phase.BeforeSignalCapture, true, true)]
    public async Task Supervisor_keeps_provider_and_recovers_once_when_restored_overlaps_discovery(
        int capturePhaseValue,
        bool acknowledgeBeforeCapture,
        bool useStaleConnectedSnapshot)
    {
        var capturePhase = (Phase)capturePhaseValue;
        var (account, _) = await CreateObservedAccountAsync();
        var clock = new MutableTimeProvider(T1.AddMinutes(1));
        var rest = new TestPrivateProvider { Clock = clock, ObservedAt = clock.GetUtcNow() };
        rest.SetPosition(OpenPosition(size: 1m));
        var factory = new TrackingRealtimeProviderFactory();
        await using var services = CreateApplicationServices(account, rest, clock, realtimeProviderFactory: factory);
        var options = CreateSupervisorOptions(heartbeatInterval: TimeSpan.FromHours(1));
        var supervisor = CreateSupervisor(services, factory, clock, options);
        var checkpoints = new ConcurrentDictionary<Phase, RestoredCheckpoint>();
        using var cancellation = new CancellationTokenSource();

        RestoredCheckpoint Arm(Phase phase)
        {
            var gate = new RestoredCheckpoint();
            Assert.True(checkpoints.TryAdd(phase, gate));
            return gate;
        }

        void AdvanceClock(TimeSpan elapsed)
        {
            clock.UtcNow += elapsed;
            rest.ObservedAt = clock.GetUtcNow();
        }

        supervisor.OnCheckpoint = (checkpoint, token) =>
        {
            if ((checkpoint.AccountId is null || checkpoint.AccountId == account.Id)
                && checkpoints.TryRemove(checkpoint.Phase, out var gate))
            {
                gate.Reached.TrySetResult(checkpoint);
                return gate.Release.Task.WaitAsync(CompletionTimeout, token);
            }

            return Task.CompletedTask;
        };
        var run = supervisor.RunAsync(cancellation.Token);
        try
        {
            var provider = await factory.ReadCreatedAsync();
            await provider.Started.Task.WaitAsync(CompletionTimeout);
            var initial = await WaitForObservationStateAsync(account, state =>
                state.TransportStatus == RealtimeObservationTransportStatus.Connected && !state.RecoveryRequired);
            Assert.Equal(1, rest.FullPositionRequestCount);

            var discovery = useStaleConnectedSnapshot ? Arm(capturePhase) : null;
            if (discovery is not null)
            {
                AdvanceClock(TimeSpan.FromMinutes(7));
                await discovery.Reached.Task.WaitAsync(CompletionTimeout);
            }

            AdvanceClock(TimeSpan.FromMinutes(1));
            var lossAcknowledged = Arm(Phase.AfterWorkerAcknowledge);
            provider.Report(RealtimeTransportStatus.ConnectionLost, clock.GetUtcNow());
            var loss = await lossAcknowledged.Reached.Task.WaitAsync(CompletionTimeout);
            Assert.True(loss.SignalVersion.HasValue);
            Assert.Equal(initial.Generation, loss.Generation);
            var lossProcessed = Arm(Phase.WorkerProcessed);
            lossAcknowledged.Release.SetResult();
            await lossProcessed.Reached.Task.WaitAsync(CompletionTimeout);

            // В двух порядках с pending worker должен взять работу до публикации Restored.
            var scheduledBeforeRestored = acknowledgeBeforeCapture ? null : Arm(Phase.AfterDiscoverySchedule);
            var workerRead = acknowledgeBeforeCapture ? null : Arm(Phase.BeforeWorkerRead);
            lossProcessed.Release.SetResult();
            if (scheduledBeforeRestored is not null)
            {
                await scheduledBeforeRestored.Reached.Task.WaitAsync(CompletionTimeout);
                await workerRead!.Reached.Task.WaitAsync(CompletionTimeout);
            }

            var reconnecting = await ReadObservationStateAsync(account);
            Assert.Equal(RealtimeObservationTransportStatus.Reconnecting, reconnecting.TransportStatus);
            Assert.Equal(initial.RecoveryRequestEpoch + 1, reconnecting.RecoveryRequestEpoch);
            Assert.False(reconnecting.RecoveryRequired);
            Assert.Equal(2, rest.FullPositionRequestCount);
            Assert.Equal(1, factory.CreatedCount);
            Assert.Equal(0, provider.DisposeAttempts);

            discovery ??= Arm(capturePhase);
            scheduledBeforeRestored?.Release.SetResult();
            var captured = await discovery.Reached.Task.WaitAsync(CompletionTimeout);
            Assert.Equal(reconnecting.Generation, captured.Generation);
            if (capturePhase == Phase.AfterSignalCapture)
            {
                Assert.Equal(loss.SignalVersion, captured.SignalVersion);
            }

            var restoredAcknowledged = Arm(Phase.AfterWorkerAcknowledge);
            AdvanceClock(TimeSpan.FromMinutes(1));
            provider.Report(RealtimeTransportStatus.Restored, clock.GetUtcNow());

            var currentPass = Arm(Phase.BeforeDiscoverySchedule);
            if (workerRead is not null)
            {
                discovery.Release.SetResult();
                await currentPass.Reached.Task.WaitAsync(CompletionTimeout);
                Assert.Equal(1, factory.CreatedCount);
                Assert.Equal(0, provider.DisposeAttempts);
                workerRead.Release.SetResult();
            }

            var restoredSignal = await restoredAcknowledged.Reached.Task.WaitAsync(CompletionTimeout);
            Assert.Equal(loss.SignalVersion + 1, restoredSignal.SignalVersion);
            Assert.Equal(reconnecting.Generation, restoredSignal.Generation);
            var restoredProcessed = Arm(Phase.WorkerProcessed);
            restoredAcknowledged.Release.SetResult();
            var recoveryWork = await restoredProcessed.Reached.Task.WaitAsync(CompletionTimeout);
            Assert.Equal(reconnecting.Generation, recoveryWork.Generation);
            var after = await ReadObservationStateAsync(account);
            Assert.Equal(RealtimeObservationTransportStatus.Connected, after.TransportStatus);
            Assert.Equal(reconnecting.Generation, after.Generation);
            Assert.Equal(reconnecting.RecoveryRequestEpoch + 1, after.RecoveryRequestEpoch);
            Assert.False(after.RecoveryRequired);
            Assert.Equal(rest.ObservedAt, after.LastFullyReconciledAt);
            Assert.Equal(3, rest.FullPositionRequestCount);

            if (acknowledgeBeforeCapture)
            {
                discovery.Release.SetResult();
                await currentPass.Reached.Task.WaitAsync(CompletionTimeout);
            }

            // MarkProcessed может повторно поставить работу, если Restored пришёл после MarkDequeued.
            // Удерживаем discovery, пока worker не закончит эту работу и очередь сессии не освободится.
            if (workerRead is not null)
            {
                Assert.True(recoveryWork.HasScheduledWork);
            }

            if (recoveryWork.HasScheduledWork)
            {
                var drained = Arm(Phase.WorkerProcessed);
                restoredProcessed.Release.SetResult();
                restoredProcessed = drained;
                recoveryWork = await drained.Reached.Task.WaitAsync(CompletionTimeout);
                Assert.Equal(after.Generation, recoveryWork.Generation);
            }
            Assert.False(recoveryWork.HasScheduledWork);

            // Завершаем удержанный проход и только затем считаем два новых прохода.
            for (var pass = 0; pass < 3; pass++)
            {
                var nextPass = Arm(Phase.BeforeDiscoverySchedule);
                var scheduled = Arm(Phase.AfterDiscoverySchedule);
                var processed = Arm(Phase.WorkerProcessed);
                if (pass == 0)
                {
                    restoredProcessed.Release.SetResult();
                }
                currentPass.Release.SetResult();

                await scheduled.Reached.Task.WaitAsync(CompletionTimeout);
                var completedWork = await processed.Reached.Task.WaitAsync(CompletionTimeout);
                Assert.Equal(after.Generation, completedWork.Generation);
                Assert.False(completedWork.HasScheduledWork);
                processed.Release.SetResult();
                scheduled.Release.SetResult();
                await nextPass.Reached.Task.WaitAsync(CompletionTimeout);
                currentPass = nextPass;
            }

            var final = await ReadObservationStateAsync(account);
            Assert.Equal(after.Generation, final.Generation);
            Assert.Equal(after.RecoveryRequestEpoch, final.RecoveryRequestEpoch);
            Assert.False(final.RecoveryRequired);
            Assert.Equal(3, rest.FullPositionRequestCount);
            Assert.Equal(1, factory.CreatedCount);
            Assert.Equal(0, provider.DisposeAttempts);
        }
        finally
        {
            cancellation.Cancel();
            await run.WaitAsync(CompletionTimeout);
        }
    }

    private sealed class RestoredCheckpoint
    {
        public TaskCompletionSource<Checkpoint> Reached { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
