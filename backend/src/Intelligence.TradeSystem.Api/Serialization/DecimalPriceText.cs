using System.Globalization;

namespace Intelligence.TradeSystem.Api.Serialization;

internal static class DecimalPriceText
{
    public static string? Format(decimal? price) =>
        price is > 0m
            ? price.Value.ToString("0.############################", CultureInfo.InvariantCulture)
            : null;
}
