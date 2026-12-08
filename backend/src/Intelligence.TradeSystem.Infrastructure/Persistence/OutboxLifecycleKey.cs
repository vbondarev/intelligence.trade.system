using Intelligence.TradeSystem.Application.Events;

namespace Intelligence.TradeSystem.Infrastructure.Persistence;

public readonly record struct OutboxLifecycleKey(Guid UserId, Guid PositionId, int Sequence)
{
    public static OutboxLifecycleKey? From(IApplicationEvent applicationEvent) =>
        applicationEvent switch
        {
            PositionOpenedEventV1 value => new(value.UserId, value.PositionId, value.PositionChangeSequence),
            PositionChangedEventV1 value => new(value.UserId, value.PositionId, value.PositionChangeSequence),
            PositionClosedEventV1 value => new(value.UserId, value.PositionId, value.PositionChangeSequence),
            _ => null,
        };
}
