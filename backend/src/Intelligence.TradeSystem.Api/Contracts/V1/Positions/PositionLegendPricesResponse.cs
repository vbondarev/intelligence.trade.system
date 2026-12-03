namespace Intelligence.TradeSystem.Api.Contracts.V1.Positions;

/// <summary>Точные десятичные значения для сопоставления уровней позиции с биржей.</summary>
public sealed record PositionLegendPricesResponse(
    string? Entry,
    string EntrySource,
    string? BreakEven,
    string? StopLoss,
    string? TakeProfit,
    string? Liquidation);
