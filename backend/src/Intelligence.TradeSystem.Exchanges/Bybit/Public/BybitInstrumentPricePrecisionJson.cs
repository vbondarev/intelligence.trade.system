using System.Globalization;
using System.Text.Json;
using Bybit.Net.Enums;
using Bybit.Net.Objects.Models.V5;

namespace Intelligence.TradeSystem.Exchanges.Bybit.Public;

internal static class BybitInstrumentPricePrecisionJson
{
    public static int? Read(
        string? json,
        BybitResponse<BybitLinearInverseSymbol>? data,
        Category category,
        string symbol)
    {
        if (string.IsNullOrWhiteSpace(json) || data?.Category != category || data.List is not { Length: > 0 } instruments)
        {
            return null;
        }

        var instrument = instruments.FirstOrDefault(item => string.Equals(item.Name, symbol, StringComparison.Ordinal));
        if (instrument?.PriceFilter is not { } filter)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!TryGetProperty(document.RootElement, "result", out var result)
                || !TryGetProperty(result, "category", out var categoryValue)
                || categoryValue.ValueKind != JsonValueKind.String
                || !categoryValue.ValueEquals(category == Category.Linear ? "linear" : "inverse")
                || !TryGetProperty(result, "list", out var list)
                || list.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            JsonElement match = default;
            foreach (var element in list.EnumerateArray())
            {
                if (!TryGetProperty(element, "symbol", out var candidate)
                    || candidate.ValueKind != JsonValueKind.String
                    || !candidate.ValueEquals(symbol))
                {
                    continue;
                }

                if (match.ValueKind != JsonValueKind.Undefined)
                {
                    return null;
                }

                match = element;
            }

            if (!TryGetProperty(match, "priceScale", out var rawScale)
                || ReadScale(rawScale) is not { } scale
                || scale != instrument.PriceScale
                || !TryGetProperty(match, "priceFilter", out var rawFilter)
                || !TryGetProperty(rawFilter, "tickSize", out var rawTick)
                || !MatchesTick(rawTick, filter.TickSize, scale))
            {
                return null;
            }

            return scale;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? ReadScale(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String
            && int.TryParse(element.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var scale)
            && scale is >= 0 and <= 28)
        {
            return scale;
        }

        if (element.ValueKind == JsonValueKind.Number
            && element.TryGetDecimal(out var number)
            && number is >= 0 and <= 28
            && decimal.Truncate(number) == number)
        {
            return (int)number;
        }

        return null;
    }

    private static bool MatchesTick(JsonElement element, decimal expected, int scale)
    {
        var text = element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.GetRawText(),
            _ => null,
        };
        if (text is null
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out var tick)
            || tick <= 0
            || tick != expected)
        {
            return false;
        }

        // Проверка исходных цифр защищает от неявного округления слишком точного tickSize при чтении decimal.
        var mantissa = text.AsSpan();
        var exponent = 0;
        var exponentIndex = mantissa.IndexOfAny('e', 'E');
        if (exponentIndex >= 0)
        {
            if (!int.TryParse(mantissa[(exponentIndex + 1)..], NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out exponent))
            {
                return false;
            }

            mantissa = mantissa[..exponentIndex];
        }

        var source = NormalizeMantissa(mantissa);
        var sourceScale = source.Scale - (long)exponent;
        var converted = NormalizeMantissa(tick.ToString(CultureInfo.InvariantCulture));
        return sourceScale <= scale && sourceScale == converted.Scale && source.Digits == converted.Digits;
    }

    private static (string Digits, int Scale) NormalizeMantissa(ReadOnlySpan<char> mantissa)
    {
        var point = mantissa.IndexOf('.');
        var fractionLength = point < 0 ? 0 : mantissa.Length - point - 1;
        var digits = mantissa.ToString().Replace(".", string.Empty, StringComparison.Ordinal);
        var withoutTrailingZeros = digits.AsSpan().TrimEnd('0');
        return (withoutTrailingZeros.TrimStart('0').ToString(),
            fractionLength - (digits.Length - withoutTrailingZeros.Length));
    }

    private static bool TryGetProperty(JsonElement element, string property, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            return element.TryGetProperty(property, out value);
        }

        value = default;
        return false;
    }
}
