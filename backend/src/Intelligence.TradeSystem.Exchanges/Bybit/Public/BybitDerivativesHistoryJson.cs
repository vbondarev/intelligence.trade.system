using System.Globalization;
using System.Text.Json;

namespace Intelligence.TradeSystem.Exchanges.Bybit.Public;

internal static class BybitDerivativesHistoryJson
{
    public static HashSet<long> ReadConfirmedZeroTimestamps(string? json, string timestampProperty, string valueProperty)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("result", out var result) ||
                result.ValueKind != JsonValueKind.Object ||
                !result.TryGetProperty("list", out var list) ||
                list.ValueKind != JsonValueKind.Array)
                return [];

            var zeroByTimestamp = new Dictionary<long, bool>();
            foreach (var item in list.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty(timestampProperty, out var timestamp) ||
                    !TryReadTimestamp(timestamp, out var milliseconds))
                    continue;

                var isZero = item.TryGetProperty(valueProperty, out var value) && IsExplicitZero(value);
                zeroByTimestamp[milliseconds] = isZero && zeroByTimestamp.GetValueOrDefault(milliseconds, true);
            }

            return zeroByTimestamp.Where(entry => entry.Value).Select(entry => entry.Key).ToHashSet();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool TryReadTimestamp(JsonElement value, out long result)
    {
        if (value.ValueKind == JsonValueKind.Number)
            return value.TryGetInt64(out result);

        result = default;
        return value.ValueKind == JsonValueKind.String &&
            long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static bool IsExplicitZero(JsonElement value)
    {
        var text = value.ValueKind switch
        {
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.String => value.GetString(),
            _ => null,
        };
        if (!decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || number != 0m)
            return false;

        // Decimal округляет слишком малое ненулевое число до нуля.
        var mantissa = text.AsSpan();
        var exponent = mantissa.IndexOfAny('e', 'E');
        if (exponent >= 0)
            mantissa = mantissa[..exponent];

        return mantissa.IndexOfAnyInRange('1', '9') < 0;
    }
}
