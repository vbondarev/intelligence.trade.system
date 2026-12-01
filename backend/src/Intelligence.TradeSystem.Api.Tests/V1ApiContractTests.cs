using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Intelligence.TradeSystem.Api.Contracts.V1.Common;
using Intelligence.TradeSystem.Api.Contracts.V1.Portfolio;
using Intelligence.TradeSystem.Api.Contracts.V1.Positions;
using Intelligence.TradeSystem.Api.Contracts.V1.Testing;
using Intelligence.TradeSystem.Api.Errors;
using Intelligence.TradeSystem.Api.Serialization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Intelligence.TradeSystem.Api.Tests;

public sealed class V1ApiContractTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public V1ApiContractTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Auth_me_is_a_protected_v1_route()
    {
        using var response = await _client.GetAsync("/api/v1/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        response.Headers.WwwAuthenticate.Should().ContainSingle();
        response.Headers.WwwAuthenticate.Single().Scheme.Should().Be("Bearer");
        response.Headers.WwwAuthenticate.Single().Parameter.Should().BeNullOrWhiteSpace();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement;
        problem.GetProperty("type").GetString()
            .Should().Be("urn:intelligence-trade:error:authentication-required");
        problem.GetProperty("title").GetString().Should().Be("Authentication required.");
        problem.GetProperty("status").GetInt32().Should().Be((int)HttpStatusCode.Unauthorized);
        problem.GetProperty("instance").GetString().Should().Be("/api/v1/auth/me");
        problem.GetProperty("code").GetString().Should().Be("authentication_required");
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        if (problem.TryGetProperty("detail", out var detail))
            detail.ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Theory]
    [InlineData("GET", "/api/v1/me/exchange-accounts")]
    [InlineData("POST", "/api/v1/me/exchange-accounts")]
    [InlineData("PATCH", "/api/v1/me/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6")]
    [InlineData("POST", "/api/v1/me/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/verify")]
    [InlineData("PUT", "/api/v1/me/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/credentials")]
    [InlineData("DELETE", "/api/v1/me/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6")]
    [InlineData("POST", "/api/v1/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/sync")]
    [InlineData("GET", "/api/v1/positions")]
    [InlineData("GET", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6")]
    [InlineData("GET", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/market")]
    [InlineData("GET", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/candles?interval=15m")]
    [InlineData("GET", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/evaluation")]
    [InlineData("POST", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/evaluation")]
    [InlineData("GET", "/api/v1/positions/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/timeline")]
    [InlineData("GET", "/api/v1/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/portfolio")]
    [InlineData("GET", "/api/v1/exchange-accounts/2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6/position-counts")]
    public async Task Exchange_account_lifecycle_operations_require_authentication(
        string method,
        string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = JsonContent.Create(
                new { displayName = "Основной", exchange = "bybit", apiKey = "key", apiSecret = "secret" });
        }

        using var response = await _client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Test_only_serialization_route_is_not_in_the_production_surface()
    {
        using var response = await _client.GetAsync("/api/v1/test-only/serialization");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task V1_mvc_boundary_applies_the_v1_json_contract()
    {
        using var client = CreateSerializationClient();
        using var response = await client.GetAsync("/api/v1/test-only/serialization");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var item = root.GetProperty("items").EnumerateArray().Single();

        root.EnumerateObject()
            .Select(property => property.Name)
            .Should()
            .Equal("items", "nextCursor", "hasMore");
        item.EnumerateObject()
            .Select(property => property.Name)
            .Should()
            .Equal("id", "state", "optionalValue", "capturedAt");
        item.GetProperty("id").GetString()
            .Should()
            .Be("2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6");
        item.GetProperty("state").GetString().Should().Be("waitingForReview");
        item.GetProperty("optionalValue").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("capturedAt").GetString()
            .Should()
            .Be("2026-09-16T17:13:04+03:00");
        root.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        root.GetProperty("hasMore").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/json")]
    [InlineData("application/vnd.intelligence-trade+json")]
    public async Task V1_mvc_boundary_keeps_the_same_contract_for_json_media_types(
        string mediaType)
    {
        using var client = CreateSerializationClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/v1/test-only/serialization");
        request.Headers.Accept.ParseAdd(mediaType);

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be(mediaType);
        var item = await ReadSerializationItemAsync(response);
        item.GetProperty("id").GetString()
            .Should()
            .Be("2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6");
        item.GetProperty("state").GetString().Should().Be("waitingForReview");
        item.GetProperty("optionalValue").ValueKind.Should().Be(JsonValueKind.Null);
        item.GetProperty("capturedAt").GetString()
            .Should()
            .Be("2026-09-16T17:13:04+03:00");
    }

    [Fact]
    public async Task V1_mvc_boundary_keeps_v1_contract_when_accept_is_unsupported()
    {
        using var client = CreateSerializationClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/api/v1/test-only/serialization");
        request.Headers.Accept.ParseAdd("text/plain");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var item = await ReadSerializationItemAsync(response);
        item.EnumerateObject()
            .Select(property => property.Name)
            .Should()
            .Equal("id", "state", "optionalValue", "capturedAt");
        item.GetProperty("state").GetString().Should().Be("waitingForReview");
        item.GetProperty("optionalValue").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task Legacy_mvc_boundary_keeps_existing_enum_wire_values()
    {
        using var client = CreateSerializationClient();
        using var response = await client.GetAsync("/test-only/legacy-serialization");

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("items").EnumerateArray().Single();

        item.GetProperty("state").GetString().Should().Be("WaitingForReview");
    }

    [Fact]
    public async Task Legacy_mvc_boundary_keeps_existing_behavior_when_accept_is_unsupported()
    {
        using var client = CreateSerializationClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            "/test-only/legacy-serialization");
        request.Headers.Accept.ParseAdd("text/plain");

        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.GetProperty("items").EnumerateArray().Single();

        item.GetProperty("state").GetString().Should().Be("WaitingForReview");
    }

    [Fact]
    public async Task V1_openapi_enum_matches_the_runtime_wire_value()
    {
        using var client = _factory
            .WithWebHostBuilder(builder =>
            {
                builder.UseEnvironment("Development");
                builder.ConfigureTestServices(services =>
                    services
                        .AddControllers()
                        .AddApplicationPart(typeof(V1SerializationTestController).Assembly));
            })
            .CreateClient();

        using var response = await client.GetAsync("/swagger/v1/swagger.json");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var stateSchema = json.RootElement
            .GetProperty("components")
            .GetProperty("schemas")
            .GetProperty("ContractState");
        var enumValues = stateSchema
            .GetProperty("enum")
            .EnumerateArray()
            .Select(value => value.GetString())
            .ToArray();

        enumValues.Should().ContainSingle("waitingForReview");
        enumValues.Should().NotContain("WaitingForReview");
    }

    [Fact]
    public async Task V1_mvc_boundary_preserves_the_existing_problem_details_contract()
    {
        using var client = CreateSerializationClient();
        using var response = await client.GetAsync(
            "/api/v1/test-only/serialization/problem");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType
            .Should()
            .Be("application/problem+json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        root.GetProperty("type").GetString()
            .Should()
            .Be("urn:intelligence-trade:error:validation-failed");
        root.GetProperty("title").GetString().Should().Be("Request validation failed.");
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status400BadRequest);
        root.GetProperty("detail").GetString().Should().Be("Test validation problem.");
        root.GetProperty("instance").GetString()
            .Should()
            .Be("/api/v1/test-only/serialization/problem");
        root.GetProperty("code").GetString().Should().Be("validation_failed");
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Pre_v1_exchange_accounts_routes_are_removed_after_v1_migration()
    {
        using var legacyResponse = await _client.PostAsJsonAsync(
            "/api/exchange-accounts/bybit",
            new
            {
                apiKey = "api-key",
                apiSecret = "api-secret",
            });
        using var formerV1ListResponse = await _client.GetAsync("/api/v1/exchange-accounts");
        using var v1ListResponse = await _client.GetAsync("/api/v1/me/exchange-accounts");
        using var v1ConnectResponse = await _client.PostAsJsonAsync(
            "/api/v1/me/exchange-accounts/bybit",
            new
            {
                apiKey = "api-key",
                apiSecret = "api-secret",
            });

        legacyResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        formerV1ListResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        v1ListResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        v1ConnectResponse.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
    }

    [Fact]
    public async Task Public_market_analysis_remains_outside_v1()
    {
        using var legacySnapshotResponse = await _client.PostAsync("/api/market-analysis/snapshot", content: null);
        using var legacyLlmResponse = await _client.PostAsync("/api/market-analysis/BTCUSDT/llm-payload", content: null);
        using var v1SnapshotResponse = await _client.PostAsync("/api/v1/market-analysis/snapshot", content: null);
        using var v1LlmResponse = await _client.GetAsync("/api/v1/market-analysis/BTCUSDT/llm-payload");

        legacySnapshotResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        legacyLlmResponse.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        v1SnapshotResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        v1LlmResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Problem_details_uses_the_stable_error_contract()
    {
        using var response = await _client.PostAsync("/api/market-analysis/snapshot", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType?.MediaType
            .Should()
            .Be("application/problem+json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;

        root.EnumerateObject()
            .Select(property => property.Name)
            .Should()
            .Contain(["type", "title", "status", "detail", "instance", "code", "traceId"]);
        root.GetProperty("type").GetString()
            .Should()
            .Be("urn:intelligence-trade:error:validation-failed");
        root.GetProperty("title").GetString().Should().Be("Request validation failed.");
        root.GetProperty("status").GetInt32().Should().Be(StatusCodes.Status400BadRequest);
        root.GetProperty("detail").GetString().Should().Be("Snapshot request body is required.");
        root.GetProperty("instance").GetString().Should().Be("/api/market-analysis/snapshot");
        root.GetProperty("code").GetString().Should().Be("validation_failed");
        root.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void V1_json_contract_preserves_nullable_cursor_and_uses_camel_case_values()
    {
        var page = new CursorPage<ContractState>(
            [ContractState.WaitingForReview],
            NextCursor: null,
            HasMore: false);

        using var pageJson = JsonDocument.Parse(
            JsonSerializer.Serialize(page, V1JsonSerializerOptions.Default));
        var pageElement = pageJson.RootElement;

        pageElement.EnumerateObject()
            .Select(property => property.Name)
            .Should()
            .Equal("items", "nextCursor", "hasMore");
        pageElement.GetProperty("items")[0].GetString().Should().Be("waitingForReview");
        pageElement.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        pageElement.GetProperty("hasMore").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public void V1_json_contract_serializes_guid_and_offset_timestamp_as_strings()
    {
        var userId = Guid.Parse("2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6");
        var capturedAt = new DateTimeOffset(
            2026,
            9,
            16,
            17,
            13,
            4,
            TimeSpan.FromHours(3));
        var payload = new V1SerializationProbe(userId, capturedAt);

        var serialize = JsonSerializer.Serialize(payload, V1JsonSerializerOptions.Default);
        using var json = JsonDocument.Parse(serialize);
        var root = json.RootElement;

        root.GetProperty("userId").ValueKind.Should().Be(JsonValueKind.String);
        root.GetProperty("userId").GetString().Should().Be(userId.ToString("D"));
        root.GetProperty("userId").GetGuid().Should().Be(userId);
        root.GetProperty("capturedAt").ValueKind.Should().Be(JsonValueKind.String);
        DateTimeOffset.Parse(
                root.GetProperty("capturedAt").GetString()!,
                CultureInfo.InvariantCulture)
            .Offset.Should()
            .Be(TimeSpan.FromHours(3));
    }

    [Fact]
    public void V1_portfolio_contract_serializes_exposures_per_settlement_asset_without_cross_asset_total()
    {
        var response = new PortfolioResponse(
            Guid.NewGuid(),
            DateTimeOffset.UnixEpoch,
            new PortfolioCapitalResponse(1000m, 800m, 900m, DateTimeOffset.UnixEpoch),
            null,
            null,
            null,
            null,
            -12.5m,
            null,
            null,
            null,
            null,
            null,
            null,
            true,
            true,
            true,
            3,
            [
                new PortfolioExposureResponse("USDC", 50m, 50m, 0m),
                new PortfolioExposureResponse("USDT", null, 100m, null),
            ])
        {
            FactualFreshness = new(
                FactualFreshnessStatusV1.Fresh,
                DateTimeOffset.UnixEpoch),
            ValuationFreshness = new(
                MarketValuationFreshnessStatusV1.Partial,
                DateTimeOffset.UnixEpoch),
        };

        using var json = JsonDocument.Parse(
            JsonSerializer.Serialize(response, V1JsonSerializerOptions.Default));
        var root = json.RootElement;

        root.GetProperty("totalUnrealizedPnl").GetDecimal().Should().Be(-12.5m);
        root.GetProperty("currentPositionCount").GetInt32().Should().Be(3);
        root.GetProperty("factualFreshness").GetProperty("status").GetString().Should().Be("fresh");
        root.GetProperty("factualFreshness").GetProperty("lastFullyReconciledAt")
            .GetDateTimeOffset().Should().Be(DateTimeOffset.UnixEpoch);
        root.GetProperty("valuationFreshness").GetProperty("status").GetString().Should().Be("partial");
        root.GetProperty("valuationFreshness").GetProperty("calculatedAt")
            .GetDateTimeOffset().Should().Be(DateTimeOffset.UnixEpoch);
        var exposures = root.GetProperty("exposures").EnumerateArray().ToArray();
        exposures.Select(exposure => exposure.GetProperty("settlementAsset").GetString())
            .Should().Equal("USDC", "USDT");
        exposures[0].EnumerateObject().Select(property => property.Name)
            .Should().Equal("settlementAsset", "grossExposure", "longExposure", "shortExposure");
        exposures[1].GetProperty("grossExposure").ValueKind.Should().Be(JsonValueKind.Null);
        exposures[1].GetProperty("shortExposure").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void V1_position_contract_serializes_settlement_asset_and_market_valuation()
    {
        var response = new PositionListItemResponse(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "ETHUSDC",
            PositionSideV1.Long,
            PositionTrackingStateV1.Active,
            1m,
            null,
            null,
            50m,
            1m,
            null,
            null,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            null,
            "USDC")
        {
            MarketValuation = new PositionMarketValuationResponse(
                70_000m,
                14_000m,
                "USDC",
                "publicTicker",
                DateTimeOffset.UnixEpoch,
                DateTimeOffset.UnixEpoch,
                MarketValuationFreshnessStatusV1.Fresh),
        };

        using var json = JsonDocument.Parse(
            JsonSerializer.Serialize(response, V1JsonSerializerOptions.Default));

        var root = json.RootElement;
        root.GetProperty("settlementAsset").GetString().Should().Be("USDC");
        root.GetProperty("marketValuation").GetProperty("source").GetString().Should().Be("publicTicker");
        root.GetProperty("marketValuation").GetProperty("freshnessStatus").GetString().Should().Be("fresh");
        root.GetProperty("marketValuation").GetProperty("indicativePositionValue").GetDecimal().Should().Be(14_000m);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(0, false)]
    [InlineData(101, false)]
    public void Cursor_page_size_uses_shared_v1_bounds(int? pageSize, bool expected)
    {
        CursorPagination.IsValidPageSize(pageSize).Should().Be(expected);
    }

    private HttpClient CreateSerializationClient() =>
        _factory
            .WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services =>
                    services
                        .AddControllers()
                        .AddApplicationPart(typeof(V1SerializationTestController).Assembly)))
            .CreateClient();

    private static async Task<JsonElement> ReadSerializationItemAsync(
        HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("items").EnumerateArray().Single().Clone();
    }

    private enum ContractState
    {
        WaitingForReview,
    }

    private sealed record V1SerializationProbe(Guid UserId, DateTimeOffset CapturedAt);
}

[ApiController]
[Route("api/v1/test-only/serialization")]
[Route("test-only/legacy-serialization")]
public sealed class V1SerializationTestController : ControllerBase
{
    private static readonly Guid ItemId =
        Guid.Parse("2f6f4e0a-9b0b-4a3b-8db2-07e3c4b1d9a6");
    private static readonly DateTimeOffset CapturedAt =
        new(2026, 9, 16, 17, 13, 4, TimeSpan.FromHours(3));

    [HttpGet]
    public ActionResult<CursorPage<V1SerializationItem>> Get() =>
        Ok(new CursorPage<V1SerializationItem>(
            [new V1SerializationItem(ItemId, ContractState.WaitingForReview, null, CapturedAt)],
            NextCursor: null,
            HasMore: false));

    [HttpGet("problem")]
    public IActionResult GetProblem() =>
        BadRequest(ApiProblemDetails.CreateValidation(HttpContext, "Test validation problem."));
}
