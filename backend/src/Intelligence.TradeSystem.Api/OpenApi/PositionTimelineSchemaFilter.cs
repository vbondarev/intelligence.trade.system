using Intelligence.TradeSystem.Api.Contracts.V1.Positions;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Intelligence.TradeSystem.Api.OpenApi;

internal sealed class PositionTimelineSchemaFilter : ISchemaFilter
{
    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(PositionTimelineItemResponse))
        {
            MakeNullableObjectReference(schema, "positionChange");
            MakeNullableObjectReference(schema, "evaluation");
            MakeNullableObjectReference(schema, "recommendation");
            DescribeProperty(
                schema,
                "monitoring",
                "Присутствует только у записи с type=monitoring при явном выборе этого типа.");
        }
        else if (context.Type == typeof(PositionTimelinePositionChangeResponse))
        {
            MakeNullableObjectReference(schema, "before");
        }
        else if (context.Type == typeof(PositionTimelineRecommendationResponse))
        {
            MakeNullableStringEnumReference(schema, "priority");
        }
        else if (context.Type == typeof(PositionTimelineMonitoringResponse) &&
                 schema.Properties?.TryGetValue("changes", out var changes) == true &&
                 changes is OpenApiSchema changesSchema)
        {
            changesSchema.MinItems = 1;
        }
        else if (context.Type == typeof(PositionTimelineMonitoringValueResponse))
        {
            DescribeProperty(schema, "value", "Изменение открытого интереса в процентах за час или ставка funding в долях.");
            DescribeProperty(schema, "observedAt", "Время рыночного наблюдения.");
            DescribeProperty(schema, "periodMinutes", "Период начисления funding в минутах.");
        }
    }

    private static void DescribeProperty(IOpenApiSchema schema, string name, string description)
    {
        if (schema.Properties?.TryGetValue(name, out var property) != true)
            return;

        if (property is OpenApiSchema schemaProperty)
        {
            schemaProperty.Description = description;
        }
        else if (property is OpenApiSchemaReference reference)
        {
            schema.Properties[name] = new OpenApiSchema
            {
                Description = description,
                AllOf = [reference],
            };
        }
    }

    private static void MakeNullableObjectReference(
        IOpenApiSchema schema,
        string propertyName) =>
        MakeNullableReference(schema, propertyName, JsonSchemaType.Object);

    private static void MakeNullableStringEnumReference(
        IOpenApiSchema schema,
        string propertyName) =>
        MakeNullableReference(schema, propertyName, JsonSchemaType.String);

    private static void MakeNullableReference(
        IOpenApiSchema schema,
        string propertyName,
        JsonSchemaType referencedType)
    {
        if (schema.Properties is null ||
            !schema.Properties.TryGetValue(propertyName, out var property) ||
            property is not OpenApiSchemaReference reference)
        {
            return;
        }

        schema.Properties[propertyName] = new OpenApiSchema
        {
            Type = referencedType | JsonSchemaType.Null,
            AllOf = [reference],
        };
    }
}
