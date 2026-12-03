using Intelligence.TradeSystem.Domain;

namespace Intelligence.TradeSystem.Application.Market.Positions;

public interface IInstrumentPricePrecisionReader
{
    InstrumentPricePrecision Read(ExchangeId exchange, MarketCategory category, string symbol);
}

public readonly record struct InstrumentPricePrecision
{
    private InstrumentPricePrecision(int? decimals, bool isPending)
    {
        Decimals = decimals;
        IsPending = isPending;
    }

    public int? Decimals { get; }

    public bool IsPending { get; }

    public static InstrumentPricePrecision Pending => new(null, true);

    public static InstrumentPricePrecision Unavailable => default;

    public static InstrumentPricePrecision Available(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(decimals, 28);
        return new InstrumentPricePrecision(decimals, false);
    }
}
