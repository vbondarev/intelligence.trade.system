using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Intelligence.TradeSystem.Api.Contracts.V1.Common;
using Intelligence.TradeSystem.Api.Contracts.V1.Positions;
using Intelligence.TradeSystem.Api.Serialization;
using Intelligence.TradeSystem.Api.Tests.Support;
using Intelligence.TradeSystem.Application.Portfolio.Timeline;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Assessments;
using Intelligence.TradeSystem.Domain.Decisions;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Recommendations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Moq;

namespace Intelligence.TradeSystem.Api.Tests;

public sealed class PositionTimelineControllerTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;

    public PositionTimelineControllerTests(ApiWebApplicationFactory factory) => _factory = factory;

    [Fact]
    public async Task Get_maps_repeatable_type_filter_and_returns_an_opaque_cursor_page()
    {
        var userId = UserId.New();
        var positionId = PositionId.New();
        var evaluation = CreateEvaluation();
        var laterEvaluation = CreateEvaluation();
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        PositionTimelineQuery? capturedQuery = null;
        store.Setup(x => x.ReadCandidatesAsync(userId, It.IsAny<PositionTimelineQuery>(), It.IsAny<CancellationToken>()))
            .Callback<UserId, PositionTimelineQuery, CancellationToken>((_, query, _) => capturedQuery = query)
            .ReturnsAsync(new PositionTimelineCandidates(
                [],
                [
                    PositionTimelineItem.ForEvaluation(evaluation),
                    PositionTimelineItem.ForEvaluation(laterEvaluation),
                    PositionTimelineItem.ForEvaluation(CreateEvaluation()),
                ],
                []));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync(
            $"/api/v1/positions/{positionId.Value}/timeline?pageSize=2&type=evaluation&type=evaluation");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CursorPage<PositionTimelineItemResponse>>(
            V1JsonSerializerOptions.Default);
        body!.Items.Should().HaveCount(2);
        body.Items.Should().OnlyContain(item => item.Type == PositionTimelineItemTypeV1.Evaluation);
        body.Items.Should().OnlyContain(item => item.PositionChange == null && item.Recommendation == null);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("\"monitoring\"");
        body.HasMore.Should().BeTrue();
        body.NextCursor.Should().NotBeNullOrWhiteSpace();
        PositionTimelineCursorCodec.TryDecode(body.NextCursor!, out var decodedCursor).Should().BeTrue();
        decodedCursor.Kind.Should().Be(PositionTimelineItemKind.Evaluation);

        capturedQuery.Should().NotBeNull();
        capturedQuery!.PositionId.Should().Be(positionId);
        capturedQuery.PageSize.Should().Be(2);
        capturedQuery.SelectedKinds.Should().Equal(PositionTimelineItemKind.Evaluation);
        store.VerifyAll();
    }

    [Theory]
    [InlineData("", false, false)]
    [InlineData("?type=monitoring&type=monitoring", true, false)]
    [InlineData("?type=monitoring&type=positionChange", true, true)]
    [InlineData("?cursor=AQjfF9fc0SAACgAAACo", false, true)]
    public async Task Get_requires_explicit_monitoring_opt_in_and_preserves_v1_cursor(
        string queryString,
        bool expectsMonitoring,
        bool verifyPositionChange)
    {
        var userId = UserId.New();
        var occurredAt = new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);
        var assessmentId = PositionAssessmentId.New();
        var previousId = PositionAssessmentId.New();
        var monitoring = PositionTimelineItem.ForMonitoring(
            occurredAt,
            new(assessmentId, previousId,
                [
                    new("funding", new("neutral", 0m, occurredAt.AddHours(-8), 480),
                        new("positiveExtreme", 0.002m, occurredAt, 480)),
                    new("portfolioRisk", new("allowed"), new("blocked")),
                ]));
        var change = CreatePositionChange();
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        PositionTimelineQuery? captured = null;
        store.Setup(x => x.ReadCandidatesAsync(userId, It.IsAny<PositionTimelineQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserId _, PositionTimelineQuery query, CancellationToken _) =>
            {
                captured = query;
                return new PositionTimelineCandidates(
                    query.Includes(PositionTimelineItemKind.PositionChange) ? [change] : [], [], [])
                {
                    Monitoring = query.Includes(PositionTimelineItemKind.Monitoring) ? [monitoring] : [],
                };
            });
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline{queryString}");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        captured.Should().NotBeNull();
        captured!.SelectedKinds.Count(kind => kind == PositionTimelineItemKind.Monitoring)
            .Should().Be(expectsMonitoring ? 1 : 0);
        if (!expectsMonitoring)
        {
            captured.SelectedKinds.Should().Equal(
                PositionTimelineItemKind.PositionChange,
                PositionTimelineItemKind.Evaluation,
                PositionTimelineItemKind.Recommendation);
        }
        if (queryString.Contains("cursor=", StringComparison.Ordinal))
        {
            captured.Cursor.Should().Be(new PositionTimelineCursor(
                occurredAt, PositionTimelineItemKind.PositionChange, null, 42));
        }

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var items = json.RootElement.GetProperty("items").EnumerateArray().ToArray();
        if (verifyPositionChange || !expectsMonitoring)
        {
            var oldItem = items.Single(item => item.GetProperty("type").GetString() == "positionChange");
            oldItem.TryGetProperty("monitoring", out _).Should().BeFalse();
            oldItem.GetProperty("evaluation").ValueKind.Should().Be(JsonValueKind.Null);
            oldItem.GetProperty("recommendation").ValueKind.Should().Be(JsonValueKind.Null);
        }
        if (expectsMonitoring)
        {
            var item = items.Single(item => item.GetProperty("type").GetString() == "monitoring")
                .GetProperty("monitoring");
            item.GetProperty("assessmentId").GetGuid().Should().Be(assessmentId.Value);
            item.GetProperty("previousAssessmentId").GetGuid().Should().Be(previousId.Value);
            var changes = item.GetProperty("changes");
            changes[0].GetProperty("kind").GetString().Should().Be("funding");
            changes[0].GetProperty("before").GetProperty("value").GetDecimal().Should().Be(0m);
            var after = changes[0].GetProperty("after");
            after.GetProperty("state").GetString().Should().Be("positiveExtreme");
            after.GetProperty("value").GetDecimal().Should().Be(0.002m);
            after.GetProperty("observedAt").GetDateTimeOffset().Should().Be(occurredAt);
            after.GetProperty("periodMinutes").GetInt32().Should().Be(480);
            changes[1].GetProperty("after").TryGetProperty("value", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task Get_maps_repeatable_multi_type_filter_to_the_selected_timeline_subset()
    {
        var userId = UserId.New();
        var positionId = PositionId.New();
        var allCandidates = new PositionTimelineCandidates(
            [CreatePositionChange()],
            [PositionTimelineItem.ForEvaluation(CreateEvaluation())],
            [PositionTimelineItem.ForRecommendation(CreateRecommendation())]);
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        PositionTimelineQuery? capturedQuery = null;
        store.Setup(x => x.ReadCandidatesAsync(userId, It.IsAny<PositionTimelineQuery>(), It.IsAny<CancellationToken>()))
            .Callback<UserId, PositionTimelineQuery, CancellationToken>((_, query, _) => capturedQuery = query)
            .ReturnsAsync((UserId _, PositionTimelineQuery query, CancellationToken _) =>
                new PositionTimelineCandidates(
                    query.Includes(PositionTimelineItemKind.PositionChange)
                        ? allCandidates.PositionChanges
                        : [],
                    query.Includes(PositionTimelineItemKind.Evaluation)
                        ? allCandidates.Evaluations
                        : [],
                    query.Includes(PositionTimelineItemKind.Recommendation)
                        ? allCandidates.Recommendations
                        : []));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync(
            $"/api/v1/positions/{positionId.Value}/timeline?type=evaluation&type=recommendation");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CursorPage<PositionTimelineItemResponse>>(
            V1JsonSerializerOptions.Default);
        body!.Items.Should().HaveCount(2);
        body.Items.Should().OnlyContain(item =>
            item.Type == PositionTimelineItemTypeV1.Evaluation ||
            item.Type == PositionTimelineItemTypeV1.Recommendation);
        body.Items.Should().NotContain(item => item.Type == PositionTimelineItemTypeV1.PositionChange);
        body.Items.Select(item => item.Type)
            .Should()
            .BeEquivalentTo(
                new[]
                {
                    PositionTimelineItemTypeV1.Evaluation,
                    PositionTimelineItemTypeV1.Recommendation,
                });

        capturedQuery.Should().NotBeNull();
        capturedQuery!.SelectedKinds.Should().Equal(
            PositionTimelineItemKind.Evaluation,
            PositionTimelineItemKind.Recommendation);
        capturedQuery.SelectedKinds.Should().NotContain(PositionTimelineItemKind.PositionChange);
        store.VerifyAll();
    }

    [Fact]
    public async Task Get_returns_empty_owned_timeline_as_a_200_empty_cursor_page()
    {
        var userId = UserId.New();
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        store.Setup(x => x.ReadCandidatesAsync(
                userId,
                It.IsAny<PositionTimelineQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PositionTimelineCandidates([], [], []));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CursorPage<PositionTimelineItemResponse>>(
            V1JsonSerializerOptions.Default);
        body!.Items.Should().BeEmpty();
        body.NextCursor.Should().BeNull();
        body.HasMore.Should().BeFalse();
        store.VerifyAll();
    }

    [Fact]
    public async Task Get_returns_closed_position_history_as_an_owned_resource()
    {
        var userId = UserId.New();
        var now = new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);
        var closedChange = PositionTimelineItem.ForPositionChange(
            now,
            new PositionTimelinePositionChange(
                2,
                PositionChangeKind.Closed,
                PositionChangeCause.MissingFromCompleteObservation,
                PositionTrackingState.Closed,
                new PositionTimelinePositionSnapshot(
                    1m, null, null, null, null, null, null, null, null, null, null),
                new PositionTimelinePositionSnapshot(
                    0m, null, null, null, null, null, null, null, null, null, null)));
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        store.Setup(x => x.ReadCandidatesAsync(
                userId,
                It.IsAny<PositionTimelineQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PositionTimelineCandidates([closedChange], [], []));
        using var client = CreateClient(userId, store.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<CursorPage<PositionTimelineItemResponse>>(
            V1JsonSerializerOptions.Default);
        body!.Items.Should().ContainSingle();
        var closed = body.Items[0].PositionChange;
        closed.Should().NotBeNull();
        closed!.Kind.Should().Be(PositionChangeKindV1.Closed);
        closed.TrackingStateAfter.Should().Be(PositionTrackingStateV1.Closed);
        store.VerifyAll();
    }

    [Fact]
    public async Task Get_rejects_cursor_excluded_by_type_filter_without_calling_application()
    {
        var userId = UserId.New();
        var cursor = new PositionTimelineCursor(
            new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero),
            PositionTimelineItemKind.Evaluation,
            Guid.NewGuid(),
            null);
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        using var client = CreateClient(userId, store.Object);

        var encodedCursor = PositionTimelineCursorCodec.Encode(cursor);
        using var response = await client.GetAsync(
            $"/api/v1/positions/{PositionId.New().Value}/timeline?type=positionChange&cursor={encodedCursor}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Extensions["code"]!.ToString().Should().Be("validation_failed");
        problem.Detail.Should().Be("The cursor is incompatible with the selected timeline types.");
        store.Verify(
            x => x.ReadCandidatesAsync(
                It.IsAny<UserId>(),
                It.IsAny<PositionTimelineQuery>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("not-a-guid", "")]
    [InlineData("00000000-0000-0000-0000-000000000000", "")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?pageSize=")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?pageSize=0")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?pageSize=101")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?cursor=invalid")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?type=")]
    [InlineData("11111111-1111-1111-1111-111111111111", "?type=unknown")]
    public async Task Get_rejects_invalid_wire_values_without_calling_application(
        string id,
        string query)
    {
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        using var client = CreateClient(UserId.New(), store.Object);

        using var response = await client.GetAsync($"/api/v1/positions/{id}/timeline{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = await response.Content.ReadFromJsonAsync<ProblemDetails>();
        problem!.Extensions["code"]!.ToString().Should().Be("validation_failed");
        store.Verify(
            x => x.ReadCandidatesAsync(
                It.IsAny<UserId>(),
                It.IsAny<PositionTimelineQuery>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task Get_hides_missing_and_foreign_positions_as_the_same_not_found_problem()
    {
        var userId = UserId.New();
        var store = new Mock<IPositionTimelineReadStore>(MockBehavior.Strict);
        store.Setup(x => x.ReadCandidatesAsync(
                userId,
                It.IsAny<PositionTimelineQuery>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PositionTimelineCandidates?)null);
        using var client = CreateClient(userId, store.Object);

        using var missingResponse = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline");
        using var foreignResponse = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline");

        var missing = await missingResponse.Content.ReadFromJsonAsync<ProblemDetails>();
        var foreign = await foreignResponse.Content.ReadFromJsonAsync<ProblemDetails>();
        missingResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreignResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreign!.Type.Should().Be(missing!.Type);
        foreign.Detail.Should().Be(missing.Detail);
        foreign.Extensions["code"]!.ToString().Should().Be("resource_not_found");
    }

    [Fact]
    public async Task Get_requires_authentication()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync($"/api/v1/positions/{Guid.NewGuid()}/timeline");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private HttpClient CreateClient(UserId userId, IPositionTimelineReadStore store)
    {
        var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<PositionTimelineService>();
                services.AddSingleton(new PositionTimelineService(store));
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

    private static PositionTimelineEvaluation CreateEvaluation()
    {
        var now = new DateTimeOffset(2026, 9, 21, 12, 0, 0, TimeSpan.Zero);
        return new PositionTimelineEvaluation(
            PositionAssessmentId.New(),
            now,
            now.AddMinutes(5),
            new RuleVersion("assessment-v1"),
            false,
            new PositionAssessmentDataQualityContext(
                AssessmentDataQuality.FreshCompleteReliable,
                AssessmentDataQuality.FreshCompleteReliable),
            RiskIncreaseDecision.Allowed,
            []);
    }

    private static PositionTimelineRecommendation CreateRecommendation()
    {
        var now = new DateTimeOffset(2026, 9, 21, 12, 1, 0, TimeSpan.Zero);
        return new PositionTimelineRecommendation(
            RecommendationId.New(),
            PositionAssessmentId.New(),
            now,
            now.AddMinutes(5),
            RecommendationStatus.Active,
            PositionAction.Watch,
            null,
            null,
            AddDecision.DoNotAdd,
            [],
            true);
    }

    private static PositionTimelineItem CreatePositionChange()
    {
        var now = new DateTimeOffset(2026, 9, 21, 12, 2, 0, TimeSpan.Zero);
        return PositionTimelineItem.ForPositionChange(
            now,
            new PositionTimelinePositionChange(
                1,
                PositionChangeKind.Updated,
                PositionChangeCause.ExchangeObservation,
                PositionTrackingState.Active,
                null,
                new PositionTimelinePositionSnapshot(
                    1m,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null)));
    }
}
