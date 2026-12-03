using System.Net;
using System.Net.Http.Json;
using Intelligence.TradeSystem.Api.Contracts.V1.Common;
using Intelligence.TradeSystem.Api.Contracts.V1.Positions;
using Intelligence.TradeSystem.Api.Serialization;
using Intelligence.TradeSystem.Api.Tests.Support;
using Intelligence.TradeSystem.Application.Portfolio.Read;
using Intelligence.TradeSystem.Application.Realtime;
using Intelligence.TradeSystem.Application.Realtime.State;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using DomainPositionSide = Intelligence.TradeSystem.Domain.Snapshots.PositionSide;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace Intelligence.TradeSystem.Api.Tests;

public sealed class PositionsControllerTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public PositionsControllerTests(ApiWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task List_maps_typed_query_and_returns_cursor_page()
    {
        var userId = UserId.New();
        var position = CreateListItem();
        var nextCursor = new PositionReadCursor(position.FirstDetectedAt, position.Id);
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        PositionReadQuery? capturedQuery = null;
        store.Setup(x => x.ListAsync(userId, It.IsAny<PositionReadQuery>(), It.IsAny<CancellationToken>()))
            .Callback<UserId, PositionReadQuery, CancellationToken>((_, query, _) => capturedQuery = query)
            .ReturnsAsync(new PositionReadPage([position], nextCursor, true));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync(
            "/api/v1/positions?symbol=%20btcusdt%20&trackingState=closed&side=long&pageSize=2");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CursorPage<PositionListItemResponse>>(
            V1JsonSerializerOptions.Default);
        body!.Items.Should().ContainSingle();
        body.Items[0].Symbol.Should().Be("BTCUSDT");
        body.Items[0].Side.Should().Be(PositionSideV1.Long);
        body.Items[0].TrackingState.Should().Be(PositionTrackingStateV1.Closed);
        body.Items[0].SettlementAsset.Should().Be("USDT");
        body.Items[0].PositionValue.Should().Be(110m);
        body.Items[0].UnrealizedPnl.Should().Be(10m);
        body.NextCursor.Should().NotBeNullOrWhiteSpace();
        body.HasMore.Should().BeTrue();
        PositionCursorCodec.TryDecode(body.NextCursor!, out var decoded).Should().BeTrue();
        decoded.Should().Be(nextCursor);

        capturedQuery.Should().NotBeNull();
        capturedQuery!.TrackingStates.Should().Equal(PositionTrackingState.Closed);
        capturedQuery.Symbol.Should().Be("btcusdt");
        capturedQuery.Side.Should().Be(DomainPositionSide.Long);
        capturedQuery.PageSize.Should().Be(2);
        store.VerifyAll();
    }

    [Fact]
    public async Task List_uses_active_unknown_and_stale_by_default()
    {
        var userId = UserId.New();
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        PositionReadQuery? capturedQuery = null;
        store.Setup(x => x.ListAsync(userId, It.IsAny<PositionReadQuery>(), It.IsAny<CancellationToken>()))
            .Callback<UserId, PositionReadQuery, CancellationToken>((_, query, _) => capturedQuery = query)
            .ReturnsAsync(new PositionReadPage([], null, false));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync("/api/v1/positions");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedQuery!.TrackingStates.Should().Equal(
            PositionTrackingState.Active,
            PositionTrackingState.Unknown,
            PositionTrackingState.Stale);
        capturedQuery.ExchangeAccountId.Should().BeNull();
        capturedQuery.PageSize.Should().Be(CursorPagination.DefaultPageSize);
    }

    [Fact]
    public async Task List_uses_first_values_for_duplicate_symbol_and_cursor()
    {
        var userId = UserId.New();
        var positionId = PositionId.New();
        var cursor = new PositionReadCursor(
            new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.Zero),
            positionId);
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        PositionReadQuery? capturedQuery = null;
        store.Setup(x => x.ListAsync(userId, It.IsAny<PositionReadQuery>(), It.IsAny<CancellationToken>()))
            .Callback<UserId, PositionReadQuery, CancellationToken>((_, query, _) => capturedQuery = query)
            .ReturnsAsync(new PositionReadPage([], null, false));
        using var client = CreateClient(userId, store.Object);

        var encodedCursor = PositionCursorCodec.Encode(cursor);
        using var response = await client.GetAsync(
            $"/api/v1/positions?symbol=first&symbol=second&cursor={encodedCursor}&cursor=invalid");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        capturedQuery.Should().NotBeNull();
        capturedQuery!.Symbol.Should().Be("first");
        capturedQuery.Cursor.Should().Be(cursor);
        store.VerifyAll();
    }

    [Theory]
    [InlineData("trackingState=ACTIVE")]
    [InlineData("trackingState=other")]
    [InlineData("trackingState=active&trackingState=closed")]
    [InlineData("side=unknown")]
    [InlineData("exchangeAccountId=")]
    [InlineData("exchangeAccountId=11111111-1111-1111-1111-111111111111&exchangeAccountId=11111111-1111-1111-1111-111111111111")]
    [InlineData("exchangeAccountId=not-a-guid")]
    [InlineData("pageSize=")]
    [InlineData("pageSize=10&pageSize=20")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("symbol=%20%20")]
    [InlineData("cursor=invalid")]
    public async Task List_rejects_invalid_wire_values_without_calling_application(
        string query)
    {
        var userId = UserId.New();
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync($"/api/v1/positions?{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Extensions["code"]!.ToString().Should().Be("validation_failed");
        store.Verify(
            x => x.ListAsync(
                It.IsAny<UserId>(),
                It.IsAny<PositionReadQuery>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Detail_hides_missing_and_foreign_positions_as_the_same_not_found_problem()
    {
        var userId = UserId.New();
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        store.Setup(x => x.GetByIdAsync(
                userId,
                It.IsAny<PositionId>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PositionReadDetail?)null);
        using var client = CreateClient(userId, store.Object);

        using var missingResponse = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}");
        using var foreignResponse = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}");

        var missing = await missingResponse.Content.ReadFromJsonAsync<ProblemDetails>();
        var foreign = await foreignResponse.Content.ReadFromJsonAsync<ProblemDetails>();
        missingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreignResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreign!.Type.Should().Be(missing!.Type);
        foreign.Title.Should().Be(missing.Title);
        foreign.Detail.Should().Be(missing.Detail);
        foreign.Extensions["code"]!.ToString().Should().Be("resource_not_found");
    }

    [Theory]
    [InlineData(true, true, "usdcSessionAverage", "100.000000000000000123")]
    [InlineData(true, false, "usdcSessionAverage", "100.000000000000000123")]
    [InlineData(false, true, "usdcSessionAverageUnavailable", "100")]
    [InlineData(false, false, "usdcSessionAverageUnavailable", null)]
    public async Task Detail_preserves_usdc_session_price_digits_separately_from_the_calculation_input(
        bool hasSessionPrice, bool hasAveragePrice, string entrySource, string? expectedEntry)
    {
        var userId = UserId.New();
        var detail = CreateDetail();
        detail = detail with
        {
            ListItem = detail.ListItem with { AverageEntryPrice = hasAveragePrice ? 100m : null },
            DisplayEntryPrice = hasSessionPrice ? 100.000000000000000123m : null,
            BreakEvenPrice = 101.000000000000000123m,
            StopLoss = 0m,
        };
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        store.Setup(x => x.GetByIdAsync(userId, detail.ListItem.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);
        var markPriceStore = new Mock<IMarketMarkPriceStore>(MockBehavior.Strict);
        markPriceStore.Setup(x => x.GetAsync(
                ExchangeId.Bybit,
                MarketCategory.Linear,
                It.IsAny<IReadOnlyCollection<InstrumentId>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        using var client = CreateClient(userId, store.Object, markPriceStore.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{detail.ListItem.Id.Value}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = (await response.Content.ReadFromJsonAsync<PositionResponse>(V1JsonSerializerOptions.Default))!;
        body.AverageEntryPrice.Should().Be(detail.ListItem.AverageEntryPrice);
        body.LegendPrices.Should().Be(new PositionLegendPricesResponse(
            expectedEntry, entrySource, "101.000000000000000123", null, "130", "50"));
        using var raw = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        raw.RootElement.GetProperty("legendPrices").GetProperty("entry").GetString().Should().Be(expectedEntry);
    }

    [Fact]
    public async Task Detail_returns_current_state_without_history_or_analysis_fields()
    {
        var userId = UserId.New();
        var detail = CreateDetail();
        var observedAt = DateTimeOffset.UtcNow;
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        store.Setup(x => x.GetByIdAsync(
                userId,
                detail.ListItem.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(detail);
        var markPriceStore = new Mock<IMarketMarkPriceStore>(MockBehavior.Strict);
        markPriceStore.Setup(x => x.GetAsync(
                ExchangeId.Bybit,
                MarketCategory.Linear,
                It.Is<IReadOnlyCollection<InstrumentId>>(symbols =>
                    symbols.Count == 1 && symbols.Contains(InstrumentId.From("BTCPERP"))),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new MarketMarkPrice
                {
                    Exchange = ExchangeId.Bybit,
                    Category = MarketCategory.Linear,
                    Symbol = InstrumentId.From("BTCPERP"),
                    MarkPrice = 120m,
                    ObservedAt = observedAt,
                    ReceivedAt = observedAt,
                    Source = MarketMarkPriceSource.PublicTicker,
                },
            ]);
        using var client = CreateClient(userId, store.Object, markPriceStore.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{detail.ListItem.Id.Value}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<PositionResponse>(V1JsonSerializerOptions.Default);
        body!.MarketValuation.Should().NotBeNull();
        body.MarketValuation!.MarkPrice.Should().Be(120m);
        body.MarketValuation.IndicativePositionValue.Should().Be(120m);
        body.MarketValuation.SettlementAsset.Should().Be("USDC");
        body.MarketValuation.Source.Should().Be("publicTicker");
        body.MarketValuation.FreshnessStatus.Should().Be(MarketValuationFreshnessStatusV1.Fresh);
        var raw = await response.Content.ReadAsStringAsync();
        raw.Should().Contain("\"marketCategory\":\"linear\"");
        raw.Should().Contain("\"settlementAsset\":\"USDC\"");
        raw.Should().Contain("\"marketValuation\"");
        raw.Should().NotContainAny("positionIdx", "changes", "timeline", "assessment", "recommendation");
        store.VerifyAll();
        markPriceStore.VerifyAll();
    }

    [Fact]
    public async Task Detail_rejects_malformed_guid_as_validation_problem()
    {
        var userId = UserId.New();
        var store = new Mock<IPositionReadStore>(MockBehavior.Strict);
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync("/api/v1/positions/not-a-guid");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Extensions["code"]!.ToString().Should().Be("validation_failed");
    }

    private HttpClient CreateClient(
        UserId userId,
        IPositionReadStore positionStore,
        IMarketMarkPriceStore? marketMarkPriceStore = null)
    {
        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<PositionReadService>();
                services.AddSingleton(new PositionReadService(
                    positionStore,
                    new MarketMarkPriceService(
                        marketMarkPriceStore ?? Mock.Of<IMarketMarkPriceStore>(),
                        TimeProvider.System)));
                services.AddAuthentication(TestAuthenticationHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                        TestAuthenticationHandler.SchemeName,
                        _ => { });
            });
        });

        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthenticationHandler.UserIdHeader, userId.Value.ToString());
        return client;
    }

    private static PositionReadListItem CreateListItem()
    {
        var positionId = PositionId.New();
        return new PositionReadListItem(
            positionId,
            ExchangeAccountId.New(),
            "BTCUSDT",
            SettlementAsset.From("USDT"),
            DomainPositionSide.Long,
            PositionTrackingState.Closed,
            1m,
            100m,
            110m,
            110m,
            10m,
            2m,
            50m,
            new DateTimeOffset(2026, 9, 20, 10, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 9, 20, 10, 5, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 9, 20, 10, 5, 0, TimeSpan.Zero))
        {
            ExchangeId = ExchangeId.Bybit,
            MarketCategory = MarketCategory.Linear,
        };
    }

    private static PositionReadDetail CreateDetail()
    {
        var listItem = CreateListItem() with
        {
            Symbol = "BTCPERP",
            SettlementAsset = SettlementAsset.From("USDC"),
            TrackingState = PositionTrackingState.Active,
            ClosedAt = null,
        };
        return new PositionReadDetail(
            listItem,
            MarketCategory.Linear,
            101m,
            130m,
            90m,
            2m);
    }
}
