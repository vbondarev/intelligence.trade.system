using System.ComponentModel.DataAnnotations;

namespace Intelligence.TradeSystem.Api.Contracts.V1.Portfolio;

public sealed record PositionCountsResponse(
    [property: Required, Range(0, int.MaxValue)] int CurrentPositionCount,
    [property: Required, Range(0, int.MaxValue)] int ClosedPositionCount);
