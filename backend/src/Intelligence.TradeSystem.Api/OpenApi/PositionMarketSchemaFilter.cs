using System.Text.Json.Nodes;
using Intelligence.TradeSystem.Api.Contracts.V1.Positions.Market;
using Intelligence.TradeSystem.Api.Serialization;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Intelligence.TradeSystem.Api.OpenApi;

internal sealed class PositionMarketSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(PositionMarketResponse) && schema.Properties is { } properties)
        {
            if (properties.TryGetValue("instrumentPriceDecimals", out var scale) && scale is OpenApiSchema scaleSchema)
            {
                scaleSchema.Description = "Точность цены инструмента Bybit для отображения.";
                scaleSchema.Minimum = "0";
                scaleSchema.Maximum = "28";
            }

            if (properties.TryGetValue("instrumentPricePrecisionPending", out var pending) && pending is OpenApiSchema pendingSchema)
            {
                pendingSchema.Description = "Значение true присутствует только пока выполняется принятая загрузка точности.";
            }

            if (properties.TryGetValue("lastPriceText", out var price) && price is OpenApiSchema priceSchema)
            {
                priceSchema.Description = "Точная последняя цена в десятичной записи с точкой и без экспоненты.";
            }
        }

        if (context.Type != typeof(PositionCandlesResponse) ||
            schema.Properties is null ||
            !schema.Properties.TryGetValue("interval", out var intervalSchema) ||
            intervalSchema is not OpenApiSchema concreteIntervalSchema)
        {
            return;
        }

        concreteIntervalSchema.Type = JsonSchemaType.String;
        concreteIntervalSchema.Enum ??= [];
        concreteIntervalSchema.Enum.Clear();
        foreach (var value in CandleIntervalV1Codec.AllWireValues)
        {
            concreteIntervalSchema.Enum.Add(JsonValue.Create(value)!);
        }
    }
}
