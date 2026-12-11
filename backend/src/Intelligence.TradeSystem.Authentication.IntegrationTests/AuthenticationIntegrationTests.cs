using System.IdentityModel.Tokens.Jwt;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Intelligence.TradeSystem.Api.Authentication;
using Intelligence.TradeSystem.Api.Realtime.V1;
using Intelligence.TradeSystem.Application.Events;
using Intelligence.TradeSystem.Domain;
using Intelligence.TradeSystem.Domain.Identity;
using Intelligence.TradeSystem.Domain.Snapshots;
using Intelligence.TradeSystem.Identity;
using Intelligence.TradeSystem.Identity.Identity;
using Intelligence.TradeSystem.Identity.Migrations;
using Intelligence.TradeSystem.Identity.Persistence;
using Intelligence.TradeSystem.Infrastructure.ApplicationEvents;
using Intelligence.TradeSystem.Infrastructure.Persistence;
using Intelligence.TradeSystem.Infrastructure.Persistence.Repositories;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using Xunit;
using static OpenIddict.Abstractions.OpenIddictConstants;

using Intelligence.TradeSystem.TestSupport;

namespace Intelligence.TradeSystem.Authentication.IntegrationTests;

public sealed partial class AuthenticationIntegrationTests(
    AuthenticationIntegrationFixture fixture) : IAsyncLifetime, IDisposable, IClassFixture<AuthenticationIntegrationFixture>
{
    private const string PrincipalTypeClaim = "trade_principal_type";
    private const string UserPrincipalType = "user";
    private AuthenticationIntegrationFixture Fixture => fixture;
    private static string Issuer => AuthenticationIntegrationFixture.Issuer;
    private static string ConfiguredIssuer => AuthenticationIntegrationFixture.ConfiguredIssuer;
    private static string MetadataAddress => AuthenticationIntegrationFixture.MetadataAddress;
    private static string BackchannelBaseAddress => AuthenticationIntegrationFixture.BackchannelBaseAddress;
    private static string Audience => AuthenticationIntegrationFixture.Audience;
    private static string ClientId => AuthenticationIntegrationFixture.ClientId;
    private static string RedirectUri => AuthenticationIntegrationFixture.RedirectUri;
    private static string Username => AuthenticationIntegrationFixture.Username;
    private static string Password => AuthenticationIntegrationFixture.Password;
    private static string SecondUsername => AuthenticationIntegrationFixture.SecondUsername;
    private static string SecondPassword => AuthenticationIntegrationFixture.SecondPassword;
    private static string CertificatePassword => AuthenticationIntegrationFixture.CertificatePassword;
    private AuthenticationIntegrationFixture.IdentityWebApplicationFactory identityFactory => Fixture.IdentityFactory;
    private AuthenticationIntegrationFixture.ApiWebApplicationFactory apiFactory => Fixture.ApiFactory;
    private string oldCertificatePath => Fixture.OldCertificatePath;
    private string newCertificatePath => Fixture.NewCertificatePath;
    private Guid userId => Fixture.UserId;
    private Guid secondUserId => Fixture.SecondUserId;

    public Task InitializeAsync() => Fixture.ResetMutableStateAsync();

    public Task DisposeAsync() => Fixture.ResetMutableStateAsync();

    public void Dispose()
    {
    }

    [Fact]
    public void Api_testing_host_does_not_start_outbox_dispatcher_worker()
    {
        using var scope = apiFactory.Services.CreateScope();

        scope.ServiceProvider
            .GetServices<IHostedService>()
            .Should()
            .NotContain(service => service.GetType().Name == "ApplicationEventOutboxDispatcherWorker");
    }

    [Fact]
    public async Task Identity_migrations_create_auth_schema_without_pending_migrations()
    {
        await using var context = Fixture.CreateIdentityContext();

        (await context.Database.GetAppliedMigrationsAsync()).Should().ContainSingle(
            migration => migration.Contains("InitialIdentityAuthorization", StringComparison.Ordinal));
        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();

        var tables = await ReadTableNamesAsync(context);
        tables.Should().Contain([
            "AspNetUsers",
            "OpenIddictApplications",
            "OpenIddictAuthorizations",
            "OpenIddictScopes",
            "OpenIddictTokens"
        ]);
        tables.Should().NotContain([
            "exchange_accounts",
            "positions",
            "portfolio_states",
            "recommendations"
        ]);

        (await ReadColumnDataTypeAsync(context, "AspNetUsers", "Id"))
            .Should().Be("uuid");
        (await context.Users.SingleAsync(user => user.Id == userId)).Id
            .Should().NotBe(Guid.Empty);
    }

    [Fact]
    public void Testing_api_host_does_not_register_the_outbox_dispatcher_worker()
    {
        apiFactory.Services
            .GetServices<IHostedService>()
            .Should()
            .NotContain(service => service is ApplicationEventOutboxDispatcherWorker);
    }

    [Fact]
    public async Task Discovery_and_jwks_are_published_by_the_identity_host()
    {
        using var client = CreateIdentityClient();

        var discoveryResponse = await client.GetAsync("/.well-known/openid-configuration");
        discoveryResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var discovery = JsonDocument.Parse(await discoveryResponse.Content.ReadAsStringAsync());

        discovery.RootElement.GetProperty("issuer").GetString().Should().Be(Issuer);
        discovery.RootElement.GetProperty("authorization_endpoint").GetString()
            .Should().StartWith(Issuer);
        discovery.RootElement.GetProperty("token_endpoint").GetString()
            .Should().StartWith(Issuer);
        var jwksUri = discovery.RootElement.GetProperty("jwks_uri").GetString();
        jwksUri.Should().NotBeNullOrWhiteSpace();
        jwksUri.Should().StartWith(Issuer);
        discovery.RootElement.GetProperty("scopes_supported")
            .EnumerateArray()
            .Select(scope => scope.GetString())
            .Should()
            .Contain([Scopes.OpenId, StartupExtensions.ApiScope]);

        var jwksResponse = await client.GetAsync(new Uri(new Uri(Issuer), jwksUri!).PathAndQuery);
        jwksResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var jwks = JsonDocument.Parse(await jwksResponse.Content.ReadAsStringAsync());
        var keys = jwks.RootElement.GetProperty("keys").EnumerateArray().ToArray();
        keys.Should().HaveCountGreaterThan(1);
        using var oldCertificate = X509CertificateLoader.LoadPkcs12FromFile(
            oldCertificatePath,
            CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        using var newCertificate = X509CertificateLoader.LoadPkcs12FromFile(
            newCertificatePath,
            CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        keys.Select(key => key.GetProperty("kid").GetString())
            .Should()
            .Contain([oldCertificate.Thumbprint, newCertificate.Thumbprint]);
    }

    [Fact]
    public async Task Identity_starts_after_migrations_and_scope_seeding()
    {
        using var scope = identityFactory.Services.CreateScope();
        var scopeManager = scope.ServiceProvider.GetRequiredService<IOpenIddictScopeManager>();

        (await scopeManager.FindByNameAsync(StartupExtensions.ApiScope))
            .Should().NotBeNull();

        using var client = CreateIdentityClient();
        (await client.GetAsync("/.well-known/openid-configuration"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Authorization_code_pkce_issues_a_signed_user_token()
    {
        var token = await IssueAccessTokenAsync();
        var segments = token.AccessToken.Split('.');
        segments.Should().HaveCount(3);

        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token.AccessToken);
        jwt.Subject.Should().Be(userId.ToString());
        Guid.Parse(jwt.Subject).Should().NotBe(Guid.Empty);
        jwt.Issuer.Should().Be(Issuer);
        jwt.Audiences.Should().Contain(Audience);
        jwt.Claims.Single(claim => claim.Type == "scope").Value.Should().Contain("trade.api");
        jwt.Claims.Single(claim => claim.Type == PrincipalTypeClaim).Value.Should().Be(UserPrincipalType);
        jwt.ValidTo.Should().BeAfter(DateTime.UtcNow);
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(
            long.Parse(
                jwt.Claims.Single(claim => claim.Type == "iat").Value,
                CultureInfo.InvariantCulture)).UtcDateTime;
        (jwt.ValidTo - issuedAt).Should().BeCloseTo(
            TimeSpan.FromMinutes(15),
            TimeSpan.FromSeconds(30));
        jwt.Header.Alg.Should().NotBe(SecurityAlgorithms.None);
    }

    [Fact]
    public async Task Login_without_antiforgery_token_is_rejected()
    {
        using var client = CreateIdentityClient();

        var response = await client.PostAsync(
            "/account/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = Username,
                ["password"] = Password,
            }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Login_page_uses_local_stylesheet_and_failed_login_keeps_form_state_without_password()
    {
        const string returnUrl = "/connect/authorize?state=login-page";
        const string username = "missing-login-page-user";
        const string password = "Login-page-secret-789";
        using var client = CreateIdentityClient();

        using var loginPage = await client.GetAsync($"/account/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        loginPage.StatusCode.Should().Be(HttpStatusCode.OK);
        loginPage.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        var loginHtml = await loginPage.Content.ReadAsStringAsync();
        loginHtml.Should().Contain("<link rel=\"stylesheet\" href=\"/css/identity.css\">")
            .And.Contain($"name=\"returnUrl\" value=\"{returnUrl}\"")
            .And.NotContain("role=\"alert\"");
        var antiforgeryToken = ExtractAntiforgeryToken(loginHtml);
        antiforgeryToken.Should().NotBeNullOrWhiteSpace();

        using var stylesheet = await client.GetAsync("/css/identity.css");
        stylesheet.StatusCode.Should().Be(HttpStatusCode.OK);
        stylesheet.Content.Headers.ContentType!.MediaType.Should().Be("text/css");
        (await stylesheet.Content.ReadAsStringAsync()).Should().Contain(".auth-card");

        using var failedLogin = await client.PostAsync(
            "/account/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["returnUrl"] = returnUrl,
                ["username"] = username,
                ["password"] = password,
            }));

        failedLogin.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        failedLogin.Headers.Location.Should().BeNull();
        failedLogin.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        var failedHtml = await failedLogin.Content.ReadAsStringAsync();
        failedHtml.Should().MatchRegex("""role="alert">\s*<p[^>]*>Неверное имя пользователя или пароль\.</p>\s*</div>""")
            .And.Contain($"name=\"returnUrl\" value=\"{returnUrl}\"")
            .And.Contain($"value=\"{username}\"")
            .And.NotContain(password);
        ExtractAntiforgeryToken(failedHtml).Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Failed_passwords_activate_lockout_and_correct_password_is_rejected()
    {
        using var client = CreateIdentityClient();
        var invalidResponse = await SubmitLoginAsync(client, Username, "Wrong-password-123");
        var invalidBody = NormalizeFailedLoginPage(await invalidResponse.Content.ReadAsStringAsync(), Username);
        invalidResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        invalidBody.Should().Contain("Неверное имя пользователя или пароль.")
            .And.NotContain("Wrong-password-123");

        for (var attempt = 1; attempt < 3; attempt++)
        {
            (await SubmitLoginAsync(client, Username, "Wrong-password-123"))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }

        using (var scope = identityFactory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider
                .GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<ApplicationUser>>();
            var user = await userManager.FindByNameAsync(Username);
            user.Should().NotBeNull();
            (await userManager.IsLockedOutAsync(user!)).Should().BeTrue();

            var lockedResponse = await SubmitLoginAsync(client, Username, Password);
            lockedResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var lockedBody = await lockedResponse.Content.ReadAsStringAsync();
            lockedBody.Should().NotContain(Password);
            NormalizeFailedLoginPage(lockedBody, Username).Should().Be(invalidBody);

            var missingResponse = await SubmitLoginAsync(client, "missing-user", Password);
            missingResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            var missingBody = await missingResponse.Content.ReadAsStringAsync();
            missingBody.Should().NotContain(Password);
            NormalizeFailedLoginPage(missingBody, "missing-user").Should().Be(invalidBody);

            await userManager.SetLockoutEndDateAsync(user!, null);
            await userManager.ResetAccessFailedCountAsync(user!);
        }

        (await SubmitLoginAsync(client, Username, Password))
            .StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    [Fact]
    public async Task Authorization_request_without_pkce_challenge_is_rejected()
    {
        using var client = CreateIdentityClient();
        var response = await client.GetAsync(
            "/connect/authorize?client_id=c05a-public-client"
            + "&redirect_uri=http%3A%2F%2Fclient.test%2Fcallback"
            + "&response_type=code&scope=openid%20trade.api");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Authorization_request_with_plain_pkce_is_rejected()
    {
        using var client = CreateIdentityClient();
        var response = await client.GetAsync(
            "/connect/authorize?client_id=c05a-public-client"
            + "&redirect_uri=http%3A%2F%2Fclient.test%2Fcallback"
            + "&response_type=code&scope=openid%20trade.api"
            + "&code_challenge=plain-challenge&code_challenge_method=plain");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Token_request_with_wrong_pkce_verifier_is_rejected()
    {
        var authorization = await IssueAuthorizationCodeAsync();
        using var client = CreateIdentityClient();
        var response = await client.PostAsync(
            "/connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "authorization_code",
                ["code"] = authorization.Code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = Base64Url(RandomNumberGenerator.GetBytes(32)),
            }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Real_openiddict_token_is_accepted_by_api_with_normalized_issuer_and_preserves_subject()
    {
        var token = await IssueAccessTokenAsync();
        using var client = apiFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.GetAsync("/test-only/protected");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("subject").GetString().Should().Be(userId.ToString());
    }

    [Fact]
    public async Task Jwt_bearer_backchannel_routes_metadata_and_public_jwks_to_internal_host()
    {
        var token = await IssueAccessTokenAsync();
        using var isolatedApiFactory = Fixture.CreateApiFactory();
        _ = isolatedApiFactory.Server;
        using var client = isolatedApiFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.GetAsync("/test-only/protected");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var requestedUris = isolatedApiFactory.RequestedBackchannelUris;
        requestedUris.Should().Contain(uri => uri.AbsoluteUri == MetadataAddress);
        requestedUris.Should().Contain(uri => uri.AbsoluteUri == $"{BackchannelBaseAddress}/.well-known/jwks");
        requestedUris.Should().NotContain(uri => uri.AbsoluteUri == $"{Issuer}.well-known/jwks");
    }

    [Fact]
    public async Task Auth_me_returns_only_the_current_user_id()
    {
        var token = await IssueAccessTokenAsync();
        using var client = apiFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.GetAsync("/api/v1/auth/me");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty(nameof(userId)).GetGuid().Should().Be(userId);
        body.RootElement.GetProperty("subject").GetString().Should().Be(userId.ToString());
        body.RootElement.GetProperty("authenticated").GetBoolean().Should().BeTrue();
        body.RootElement.EnumerateObject().Select(property => property.Name)
            .Should()
            .BeEquivalentTo(["userId", "subject", "authenticated"]);
    }

    [Fact]
    public async Task Real_authorization_code_tokens_isolate_known_business_account_ids()
    {
        var accountA = CreateBusinessAccount(userId);
        var accountB = CreateBusinessAccount(secondUserId);
        await using (var context = Fixture.CreateBusinessContext())
        {
            var repository = new ExchangeAccountRepository(context);
            await repository.SaveAsync(accountA.UserId, accountA, expectedVersion: null);
            await repository.SaveAsync(accountB.UserId, accountB, expectedVersion: null);
        }

        var tokenA = await IssueAccessTokenAsync(Username, Password);
        var tokenB = await IssueAccessTokenAsync(SecondUsername, SecondPassword);

        var ownA = await GetAccountWithTokenAsync(accountA.Id, tokenA.AccessToken);
        ownA.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var body = JsonDocument.Parse(await ownA.Content.ReadAsStringAsync()))
        {
            body.RootElement.GetProperty("accountId").GetGuid().Should().Be(accountA.Id.Value);
            body.RootElement.GetProperty(nameof(userId)).GetGuid().Should().Be(userId);
        }

        var ownB = await GetAccountWithTokenAsync(accountB.Id, tokenB.AccessToken);
        ownB.StatusCode.Should().Be(HttpStatusCode.OK);

        (await GetAccountWithTokenAsync(accountB.Id, tokenA.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await GetAccountWithTokenAsync(accountA.Id, tokenB.AccessToken))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("machine")]
    public async Task TradeUser_rejects_a_non_user_token_while_TradeApi_accepts_it(
        string? principalType)
    {
        using var client = apiFactory.CreateClient();
        var token = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            principalType: principalType);

        using var tradeApiResponse = await GetWithTokenAsync(client, token);
        tradeApiResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var userResponse = await client.SendAsync(request);
        await AssertAuthorizationProblemAsync(userResponse);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task TradeUser_rejects_a_user_marker_with_an_invalid_subject(string subject)
    {
        using var client = apiFactory.CreateClient();
        var token = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            subject: subject,
            principalType: UserPrincipalType);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        await AssertAuthorizationProblemAsync(response);
    }

    [Fact]
    public async Task V1_authentication_failures_have_one_safe_problem_contract_and_bearer_challenge()
    {
        using var client = apiFactory.CreateClient();
        using var missing = await client.GetAsync("/api/v1/auth/me");
        var realToken = await IssueAccessTokenAsync();
        var invalidSignature = realToken.AccessToken[..^1]
            + (realToken.AccessToken[^1] == 'a' ? "b" : "a");
        using var invalid = await GetWithTokenAsync(client, invalidSignature, "/api/v1/auth/me");
        var wrongIssuer = CreateSignedToken(
            "http://wrong-issuer.test",
            Audience,
            DateTime.UtcNow.AddMinutes(5));
        using var issuerMismatch = await GetWithTokenAsync(client, wrongIssuer, "/api/v1/auth/me");
        var wrongAudience = CreateSignedToken(
            Issuer,
            "wrong-audience",
            DateTime.UtcNow.AddMinutes(5));
        using var audienceMismatch = await GetWithTokenAsync(client, wrongAudience, "/api/v1/auth/me");
        var expired = CreateSignedToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(-5));
        using var expiredToken = await GetWithTokenAsync(client, expired, "/api/v1/auth/me");

        var responses = new[] { missing, invalid, issuerMismatch, audienceMismatch, expiredToken };
        var first = await AssertAuthenticationProblemAsync(responses[0]);
        foreach (var response in responses)
        {
            var current = await AssertAuthenticationProblemAsync(response);
            current.Should().Be(first);
        }

        using var hubResponse = await client.PostAsync(
            "/hubs/v1/updates/negotiate?negotiateVersion=1",
            content: null);
        await AssertHubAuthorizationFailureAsync(
            hubResponse,
            HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task User_token_connects_to_the_updates_hub_with_an_authorization_header()
    {
        var token = await IssueAccessTokenAsync();
        await using var connection = CreateUpdatesConnection(token.AccessToken);

        await connection.StartAsync();

        connection.State.Should().Be(HubConnectionState.Connected);
        await connection.StopAsync();
    }

    [Fact]
    public async Task Updates_hub_closes_an_authenticated_websocket_when_the_token_expires()
    {
        var token = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddSeconds(8),
            scope: "trade.api",
            subject: userId.ToString(),
            principalType: UserPrincipalType);
        await using var connection = CreateUpdatesConnection(
            token,
            HttpTransportType.WebSockets,
            useWebSockets: true);
        var closed = new TaskCompletionSource<Exception?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var deliveredAfterExpiration = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += exception =>
        {
            closed.TrySetResult(exception);
            return Task.CompletedTask;
        };
        connection.On<ExchangeAccountUpdatedMessageV1>(
            RealtimeEventNames.ExchangeAccountUpdated,
            _ => deliveredAfterExpiration.TrySetResult(true));

        await connection.StartAsync();
        connection.State.Should().Be(HubConnectionState.Connected);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        connection.State.Should().Be(HubConnectionState.Disconnected);
        var handler = apiFactory.Services
            .GetRequiredService<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>>();
        await handler.HandleAsync(
            new ExchangeAccountUpdatedEventV1(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                userId,
                Guid.NewGuid()));
        (await TestTask.WaitForAnyOrTimeoutAsync(TimeSpan.FromSeconds(1), deliveredAfterExpiration.Task))
            .Should()
            .NotBe(deliveredAfterExpiration.Task);
    }

    [Fact]
    public async Task Updates_hub_rejects_anonymous_negotiate_requests()
    {
        using var client = apiFactory.CreateClient();

        using var response = await client.PostAsync(
            "/hubs/v1/updates/negotiate?negotiateVersion=1",
            content: null);

        await AssertHubAuthorizationFailureAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Updates_hub_does_not_accept_query_string_access_tokens()
    {
        var token = await IssueAccessTokenAsync();
        using var client = apiFactory.CreateClient();

        using var response = await client.PostAsync(
            "/hubs/v1/updates/negotiate?negotiateVersion=1"
            + $"&access_token={Uri.EscapeDataString(token.AccessToken)}",
            content: null);

        await AssertHubAuthorizationFailureAsync(response, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Updates_hub_rejects_non_user_or_insufficient_scope_tokens()
    {
        using var client = apiFactory.CreateClient();
        var machineToken = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            principalType: "machine");
        var missingScopeToken = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            scope: "openid",
            principalType: UserPrincipalType);
        var invalidSubjectToken = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            subject: "not-a-guid",
            principalType: UserPrincipalType);

        using var machineResponse = await NegotiateWithTokenAsync(client, machineToken);
        using var missingScopeResponse = await NegotiateWithTokenAsync(client, missingScopeToken);
        using var invalidSubjectResponse = await NegotiateWithTokenAsync(client, invalidSubjectToken);
        await AssertHubAuthorizationFailureAsync(machineResponse, HttpStatusCode.Forbidden);
        await AssertHubAuthorizationFailureAsync(missingScopeResponse, HttpStatusCode.Forbidden);
        await AssertHubAuthorizationFailureAsync(invalidSubjectResponse, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Registered_realtime_handler_delivers_only_to_the_event_owner()
    {
        var tokenA = await IssueAccessTokenAsync();
        var tokenB = await IssueAccessTokenAsync(SecondUsername, SecondPassword);
        using var root = Fixture.CreateApiFactory();
        using var host = CreateRegistrationHost(root);
        var registration = host.Services.GetRequiredService<SignalRRegistrationLifetimeManager>();
        await using var connectionA = CreateUpdatesConnection(tokenA.AccessToken, testServer: host.Server);
        await using var connectionA2 = CreateUpdatesConnection(tokenA.AccessToken, testServer: host.Server);
        await using var connectionB = CreateUpdatesConnection(tokenB.AccessToken, testServer: host.Server);
        var receivedA = new TaskCompletionSource<ExchangeAccountUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedA2 = new TaskCompletionSource<ExchangeAccountUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var receivedB = new TaskCompletionSource<ExchangeAccountUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connectionA.On<ExchangeAccountUpdatedMessageV1>(
            RealtimeEventNames.ExchangeAccountUpdated,
            message => receivedA.TrySetResult(message));
        connectionA2.On<ExchangeAccountUpdatedMessageV1>(
            RealtimeEventNames.ExchangeAccountUpdated,
            message => receivedA2.TrySetResult(message));
        connectionB.On<ExchangeAccountUpdatedMessageV1>(
            RealtimeEventNames.ExchangeAccountUpdated,
            message => receivedB.TrySetResult(message));
        await connectionA.StartAsync().WaitAsync(SignalRTimeout);
        await connectionA2.StartAsync().WaitAsync(SignalRTimeout);
        await connectionB.StartAsync().WaitAsync(SignalRTimeout);
        await WaitForSignalRRegistrationAsync(connectionA, registration, SignalRTimeout);
        await WaitForSignalRRegistrationAsync(connectionA2, registration, SignalRTimeout);
        await WaitForSignalRRegistrationAsync(connectionB, registration, SignalRTimeout);

        var accountId = Guid.NewGuid();
        var applicationEvent = new ExchangeAccountUpdatedEventV1(
            Guid.NewGuid(),
            DateTimeOffset.UtcNow,
            userId,
            accountId);
        var handler = host.Services
            .GetRequiredService<IApplicationEventHandler<ExchangeAccountUpdatedEventV1>>();

        await handler.HandleAsync(applicationEvent);

        var received = await receivedA.Task.WaitAsync(TimeSpan.FromSeconds(10));
        received.EventId.Should().Be(applicationEvent.EventId);
        received.ExchangeAccountId.Should().Be(accountId);
        (await receivedA2.Task.WaitAsync(TimeSpan.FromSeconds(10)))
            .EventId.Should()
            .Be(applicationEvent.EventId);
        (await TestTask.WaitForAnyOrTimeoutAsync(TimeSpan.FromMilliseconds(500), receivedB.Task))
            .Should()
            .NotBe(receivedB.Task);
    }

    [Fact]
    public async Task Registered_realtime_handlers_map_every_application_event_to_its_client_event()
    {
        var token = await IssueAccessTokenAsync();
        using var root = Fixture.CreateApiFactory();
        using var host = CreateRegistrationHost(root);
        await using var connection = CreateUpdatesConnection(token.AccessToken, testServer: host.Server);
        await VerifyRealtimeEventMappingAsync(connection, host.Services, SignalRTimeout);
    }

    private async Task VerifyRealtimeEventMappingAsync(
        HubConnection connection,
        IServiceProvider services,
        TimeSpan registrationTimeout,
        Action<string, Task>? onRegistrationWait = null,
        Action? onDispatch = null)
    {
        var userId = this.userId;
        var accountId = Guid.NewGuid();
        var positionId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow;
        var accountEvent = new ExchangeAccountUpdatedEventV1(
            Guid.NewGuid(),
            occurredAt,
            userId,
            accountId);
        var degradedEvent = new ExchangeAccountSyncDegradedEventV1(
            Guid.NewGuid(),
            occurredAt,
            userId,
            accountId,
            ExchangeId.Bybit,
            "positions_partial",
            occurredAt.AddMinutes(-1));
        var portfolioEvent = new PortfolioUpdatedEventV1(
            Guid.NewGuid(),
            occurredAt,
            userId,
            accountId);
        var openedEvent = CreateOpenedEvent(userId, accountId, positionId);
        var changedEvent = CreateChangedEvent(userId, accountId, positionId);
        var closedEvent = CreateClosedEvent(userId, accountId, positionId);
        var evaluationEvent = new PositionEvaluationUpdatedEventV1(
            Guid.NewGuid(),
            occurredAt,
            userId,
            positionId);
        var accountReceived = new TaskCompletionSource<ExchangeAccountUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var degradedReceived = new TaskCompletionSource<ExchangeAccountUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var portfolioReceived = new TaskCompletionSource<PortfolioUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var openedReceived = new TaskCompletionSource<PositionUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var changedReceived = new TaskCompletionSource<PositionUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var closedReceived = new TaskCompletionSource<PositionUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var evaluationReceived = new TaskCompletionSource<EvaluationUpdatedMessageV1>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        connection.On<ExchangeAccountUpdatedMessageV1>(
            RealtimeEventNames.ExchangeAccountUpdated,
            message =>
            {
                if (message.EventId == accountEvent.EventId)
                    accountReceived.TrySetResult(message);
                if (message.EventId == degradedEvent.EventId)
                    degradedReceived.TrySetResult(message);
            });
        connection.On<PortfolioUpdatedMessageV1>(
            RealtimeEventNames.PortfolioUpdated,
            message =>
            {
                if (message.EventId == portfolioEvent.EventId)
                    portfolioReceived.TrySetResult(message);
            });
        connection.On<PositionUpdatedMessageV1>(
            RealtimeEventNames.PositionUpdated,
            message =>
            {
                if (message.EventId == openedEvent.EventId)
                    openedReceived.TrySetResult(message);
                if (message.EventId == changedEvent.EventId)
                    changedReceived.TrySetResult(message);
                if (message.EventId == closedEvent.EventId)
                    closedReceived.TrySetResult(message);
            });
        connection.On<EvaluationUpdatedMessageV1>(
            RealtimeEventNames.EvaluationUpdated,
            message =>
            {
                if (message.EventId == evaluationEvent.EventId)
                    evaluationReceived.TrySetResult(message);
            });

        await connection.StartAsync().WaitAsync(SignalRTimeout);
        var registration = services.GetRequiredService<SignalRRegistrationLifetimeManager>();
        await WaitForSignalRRegistrationAsync(connection, registration, registrationTimeout, onRegistrationWait);

        Task DispatchAsync<TEvent>(TEvent applicationEvent) where TEvent : IApplicationEvent
        {
            var handler = services.GetRequiredService<IApplicationEventHandler<TEvent>>();
            onDispatch?.Invoke();
            return handler.HandleAsync(applicationEvent);
        }

        await DispatchAsync(accountEvent);
        await DispatchAsync(degradedEvent);
        await DispatchAsync(portfolioEvent);
        await DispatchAsync(openedEvent);
        await DispatchAsync(changedEvent);
        await DispatchAsync(closedEvent);
        await DispatchAsync(evaluationEvent);

        await WaitForSignalRDeliveryAsync(
            [
                (nameof(ExchangeAccountUpdatedEventV1), accountReceived.Task),
                (nameof(ExchangeAccountSyncDegradedEventV1), degradedReceived.Task),
                (nameof(PortfolioUpdatedEventV1), portfolioReceived.Task),
                (nameof(PositionOpenedEventV1), openedReceived.Task),
                (nameof(PositionChangedEventV1), changedReceived.Task),
                (nameof(PositionClosedEventV1), closedReceived.Task),
                (nameof(PositionEvaluationUpdatedEventV1), evaluationReceived.Task),
            ],
            SignalRTimeout);

        var accountMessage = await accountReceived.Task;
        Assert.Equal(accountEvent.EventId, accountMessage.EventId);
        Assert.Equal(accountEvent.OccurredAt, accountMessage.OccurredAt);
        Assert.Equal(accountEvent.ExchangeAccountId, accountMessage.ExchangeAccountId);

        var degradedMessage = await degradedReceived.Task;
        Assert.Equal(degradedEvent.EventId, degradedMessage.EventId);
        Assert.Equal(degradedEvent.OccurredAt, degradedMessage.OccurredAt);
        Assert.Equal(degradedEvent.ExchangeAccountId, degradedMessage.ExchangeAccountId);

        var portfolioMessage = await portfolioReceived.Task;
        Assert.Equal(portfolioEvent.EventId, portfolioMessage.EventId);
        Assert.Equal(portfolioEvent.OccurredAt, portfolioMessage.OccurredAt);
        Assert.Equal(portfolioEvent.ExchangeAccountId, portfolioMessage.ExchangeAccountId);

        var openedMessage = await openedReceived.Task;
        Assert.Equal(openedEvent.EventId, openedMessage.EventId);
        Assert.Equal(openedEvent.OccurredAt, openedMessage.OccurredAt);
        Assert.Equal(openedEvent.PositionId, openedMessage.PositionId);

        var changedMessage = await changedReceived.Task;
        Assert.Equal(changedEvent.EventId, changedMessage.EventId);
        Assert.Equal(changedEvent.OccurredAt, changedMessage.OccurredAt);
        Assert.Equal(changedEvent.PositionId, changedMessage.PositionId);

        var closedMessage = await closedReceived.Task;
        Assert.Equal(closedEvent.EventId, closedMessage.EventId);
        Assert.Equal(closedEvent.OccurredAt, closedMessage.OccurredAt);
        Assert.Equal(closedEvent.PositionId, closedMessage.PositionId);

        var evaluationMessage = await evaluationReceived.Task;
        Assert.Equal(evaluationEvent.EventId, evaluationMessage.EventId);
        Assert.Equal(evaluationEvent.OccurredAt, evaluationMessage.OccurredAt);
        Assert.Equal(evaluationEvent.PositionId, evaluationMessage.PositionId);
    }

    [Fact]
    public async Task Openiddict_selects_the_valid_certificate_with_the_furthest_expiration_and_old_key_remains_accepted()
    {
        var issuedToken = await IssueAccessTokenAsync();
        var issuedJwt = new JwtSecurityTokenHandler().ReadJwtToken(issuedToken.AccessToken);
        using var oldCertificate = X509CertificateLoader.LoadPkcs12FromFile(
            oldCertificatePath,
            CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        using var currentCertificate = X509CertificateLoader.LoadPkcs12FromFile(
            newCertificatePath,
            CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        currentCertificate.NotAfter.Should().BeAfter(oldCertificate.NotAfter);
        issuedJwt.Header.Kid.Should().Be(currentCertificate.Thumbprint);

        using var client = apiFactory.CreateClient();
        var oldToken = CreateSignedToken(
            Issuer,
            Audience,
            DateTime.UtcNow.AddMinutes(5),
            "trade.api",
            oldCertificatePath);

        var response = await GetWithTokenAsync(client, oldToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Jwt_bearer_rejects_missing_invalid_issuer_invalid_audience_and_expired_tokens()
    {
        using var client = apiFactory.CreateClient();

        (await client.GetAsync("/test-only/protected")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var realToken = await IssueAccessTokenAsync();
        var invalidSignature = realToken.AccessToken[..^1] + (realToken.AccessToken[^1] == 'a' ? "b" : "a");
        (await GetWithTokenAsync(client, invalidSignature)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var wrongIssuer = CreateSignedToken("http://wrong-issuer.test", Audience, DateTime.UtcNow.AddMinutes(5));
        (await GetWithTokenAsync(client, wrongIssuer)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var wrongAudience = CreateSignedToken(Issuer, "wrong-audience", DateTime.UtcNow.AddMinutes(5));
        (await GetWithTokenAsync(client, wrongAudience)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var expired = CreateSignedToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(-5));
        (await GetWithTokenAsync(client, expired)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Authenticated_token_without_trade_scope_is_forbidden()
    {
        using var client = apiFactory.CreateClient();
        var token = CreateSignedToken(Issuer, Audience, DateTime.UtcNow.AddMinutes(5), "openid");

        using var response = await GetWithTokenAsync(client, token, "/api/v1/auth/me");

        await AssertAuthorizationProblemAsync(response);
    }

    [Fact]
    public async Task Public_api_endpoints_remain_anonymous()
    {
        using var client = apiFactory.CreateClient();

        (await client.GetAsync("/")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/alive")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private async Task<(string AccessToken, string CodeVerifier)> IssueAccessTokenAsync(
        string username = AuthenticationIntegrationFixture.Username,
        string password = AuthenticationIntegrationFixture.Password)
    {
        var authorization = await IssueAuthorizationCodeAsync(username, password);
        using var client = CreateIdentityClient();
        var tokenResponse = await client.PostAsync(
            "/connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = ClientId,
                ["grant_type"] = "authorization_code",
                ["code"] = authorization.Code,
                ["redirect_uri"] = RedirectUri,
                ["code_verifier"] = authorization.CodeVerifier,
            }));
        tokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using var tokenBody = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());

        return (
            tokenBody.RootElement.GetProperty("access_token").GetString()!,
            authorization.CodeVerifier);
    }

    private async Task<(string Code, string CodeVerifier)> IssueAuthorizationCodeAsync(
        string username = AuthenticationIntegrationFixture.Username,
        string password = AuthenticationIntegrationFixture.Password)
    {
        using var client = CreateIdentityClient();
        var codeVerifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        var codeChallenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        var authorizationQuery = new Dictionary<string, string>
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri,
            ["response_type"] = "code",
            ["scope"] = "openid trade.api",
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
            ["state"] = "integration-state",
        };
        var authorizationUri = "/connect/authorize?" + string.Join(
            "&",
            authorizationQuery.Select(pair => $"{Uri.EscapeDataString(pair.Key)}={Uri.EscapeDataString(pair.Value)}"));

        var authorizationResponse = await client.GetAsync(authorizationUri);
        authorizationResponse.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var loginUri = authorizationResponse.Headers.Location!.PathAndQuery;

        var loginResponse = await client.GetAsync(loginUri);
        loginResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var antiforgeryToken = ExtractAntiforgeryToken(await loginResponse.Content.ReadAsStringAsync());
        antiforgeryToken.Should().NotBeNullOrWhiteSpace();

        var loginQuery = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(
            new Uri(new Uri(Issuer), loginUri).Query);
        var returnUrl = loginQuery["returnUrl"].ToString();
        var loginPost = await client.PostAsync(
            "/account/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["returnUrl"] = returnUrl,
                ["username"] = username,
                ["password"] = password,
            }));
        loginPost.StatusCode.Should().Be(HttpStatusCode.Redirect);

        var authorizationLocation = loginPost.Headers.Location!;
        var completedAuthorization = await client.GetAsync(
            authorizationLocation.IsAbsoluteUri
                ? authorizationLocation.PathAndQuery
                : authorizationLocation.OriginalString);
        completedAuthorization.StatusCode.Should().Be(HttpStatusCode.Redirect);
        var callback = completedAuthorization.Headers.Location!;
        var callbackQuery = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(callback.Query);
        var code = callbackQuery["code"].ToString();
        code.Should().NotBeNullOrWhiteSpace();
        callbackQuery["state"].ToString().Should().Be("integration-state");

        return (code, codeVerifier);
    }

    private async Task<HttpResponseMessage> GetWithTokenAsync(
        HttpClient client,
        string token,
        string path = "/test-only/protected")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<(string Type, string Title, string? Detail)> AssertAuthenticationProblemAsync(
        HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        response.Headers.WwwAuthenticate.Should().ContainSingle();
        response.Headers.WwwAuthenticate.Single().Scheme.Should().Be("Bearer");
        response.Headers.WwwAuthenticate.Single().Parameter.Should().BeNullOrWhiteSpace();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement;
        var type = problem.GetProperty("type").GetString();
        var title = problem.GetProperty("title").GetString();
        problem.GetProperty("status").GetInt32().Should().Be((int)HttpStatusCode.Unauthorized);
        problem.GetProperty("instance").GetString().Should().Be("/api/v1/auth/me");
        problem.GetProperty("code").GetString().Should().Be("authentication_required");
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        type.Should().Be("urn:intelligence-trade:error:authentication-required");
        title.Should().Be("Authentication required.");
        return (type!, title!, problem.TryGetProperty("detail", out var detail)
            ? detail.GetString()
            : null);
    }

    private static async Task AssertAuthorizationProblemAsync(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var problem = document.RootElement;
        problem.GetProperty("type").GetString()
            .Should().Be("urn:intelligence-trade:error:access-forbidden");
        problem.GetProperty("title").GetString().Should().Be("Access forbidden.");
        problem.GetProperty("status").GetInt32().Should().Be((int)HttpStatusCode.Forbidden);
        problem.GetProperty("instance").GetString().Should().Be("/api/v1/auth/me");
        problem.GetProperty("code").GetString().Should().Be("access_forbidden");
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrWhiteSpace();
        if (problem.TryGetProperty("detail", out var detail))
            detail.ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static async Task AssertHubAuthorizationFailureAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus)
    {
        response.StatusCode.Should().Be(expectedStatus);
        response.Content.Headers.ContentType?.MediaType.Should().NotBe("application/problem+json");

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("authentication_required");
        body.Should().NotContain("access_forbidden");
    }

    private static Task<HttpResponseMessage> NegotiateWithTokenAsync(
        HttpClient client,
        string token)
    {
        var request = new HttpRequestMessage(
            HttpMethod.Post,
            "/hubs/v1/updates/negotiate?negotiateVersion=1");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client.SendAsync(request);
    }

    private static PositionOpenedEventV1 CreateOpenedEvent(
        Guid userId,
        Guid accountId,
        Guid positionId) =>
        new(
            Guid.NewGuid(),
            MappingOccurredAt,
            userId,
            accountId,
            ExchangeId.Bybit,
            positionId,
            1,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            MappingOccurredAt,
            MappingOccurredAt,
            null,
            PositionChangeKind.New,
            PositionChangeCause.InitialObservation,
            PositionTrackingState.Active,
            null,
            PositionPayload(1m));

    private static PositionChangedEventV1 CreateChangedEvent(
        Guid userId,
        Guid accountId,
        Guid positionId) =>
        new(
            Guid.NewGuid(),
            MappingOccurredAt.AddMinutes(1),
            userId,
            accountId,
            ExchangeId.Bybit,
            positionId,
            2,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            MappingOccurredAt,
            MappingOccurredAt.AddMinutes(1),
            null,
            PositionChangeKind.Increased,
            PositionChangeCause.ExchangeObservation,
            PositionTrackingState.Active,
            PositionPayload(1m),
            PositionPayload(2m));

    private static PositionClosedEventV1 CreateClosedEvent(
        Guid userId,
        Guid accountId,
        Guid positionId) =>
        new(
            Guid.NewGuid(),
            MappingOccurredAt.AddMinutes(2),
            userId,
            accountId,
            ExchangeId.Bybit,
            positionId,
            3,
            "BTCUSDT",
            MarketCategory.Linear,
            PositionSide.Long,
            0,
            MappingOccurredAt,
            MappingOccurredAt.AddMinutes(2),
            MappingOccurredAt.AddMinutes(2),
            PositionChangeKind.Closed,
            PositionChangeCause.MissingFromCompleteObservation,
            PositionTrackingState.Closed,
            PositionPayload(2m),
            PositionPayload(0m));

    private static PositionStateEventPayloadV1 PositionPayload(decimal size) =>
        new(
            size,
            100m,
            size * 100m,
            2m,
            100m,
            null,
            null,
            0m,
            null,
            null,
            null);

    private static readonly DateTimeOffset MappingOccurredAt =
        new(2026, 9, 22, 5, 0, 0, TimeSpan.Zero);

    private HubConnection CreateUpdatesConnection(
        string token,
        HttpTransportType transport = HttpTransportType.LongPolling,
        bool useWebSockets = false,
        TestServer? testServer = null)
    {
        var server = testServer ?? apiFactory.Server;
        return new HubConnectionBuilder()
            .WithUrl(
                new Uri(server.BaseAddress, "/hubs/v1/updates"),
                options =>
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                    options.Transports = transport;
                    options.HttpMessageHandlerFactory = _ => server.CreateHandler();
                    if (useWebSockets)
                    {
                        options.WebSocketFactory = async (context, cancellationToken) =>
                        {
                            var webSocketClient = server.CreateWebSocketClient();
                            webSocketClient.ConfigureRequest = request =>
                            {
                                request.Headers["Authorization"] = $"Bearer {token}";
                            };
                            return await webSocketClient
                                .ConnectAsync(context.Uri, cancellationToken);
                        };
                    }
                })
            .Build();
    }

    private async Task<HttpResponseMessage> GetAccountWithTokenAsync(
        ExchangeAccountId accountId,
        string token)
    {
        using var client = apiFactory.CreateClient();
        using var request = new HttpRequestMessage(
            HttpMethod.Get,
            $"/test-only/accounts/{accountId.Value:D}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SubmitLoginAsync(
        HttpClient client,
        string username,
        string password)
    {
        var loginResponse = await client.GetAsync("/account/login");
        var antiforgeryToken = ExtractAntiforgeryToken(await loginResponse.Content.ReadAsStringAsync());

        return await client.PostAsync(
            "/account/login",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = antiforgeryToken,
                ["username"] = username,
                ["password"] = password,
            }));
    }

    private static string ExtractAntiforgeryToken(string html) =>
        Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*\\svalue=\"([^\"]+)\"").Groups[1].Value;

    // Antiforgery request token защищается заново при каждом рендеринге, а введённое имя пользователя
    // намеренно возвращается в поле. Вся остальная разметка неудачных попыток входа должна совпадать.
    private static string NormalizeFailedLoginPage(string html, string username) =>
        Regex.Replace(
                html,
                "(name=\"__RequestVerificationToken\"[^>]*\\svalue=\")[^\"]+\"",
                "$1<antiforgery>\"")
            .Replace($"value=\"{username}\"", "value=\"<username>\"", StringComparison.Ordinal);

    private string CreateSignedToken(
        string issuer,
        string audience,
        DateTime expires,
        string scope = "trade.api",
        string? signingCertificatePath = null,
        string? subject = null,
        string? principalType = null)
    {
        using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
            signingCertificatePath ?? newCertificatePath,
            CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet);
        var claims = new List<System.Security.Claims.Claim>
        {
            new("sub", subject ?? userId.ToString()),
            new("scope", scope),
        };
        if (principalType is not null)
        {
            claims.Add(new(PrincipalTypeClaim, principalType));
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Subject = new System.Security.Claims.ClaimsIdentity(claims),
            Expires = expires,
            NotBefore = expires < DateTime.UtcNow
                ? expires.AddMinutes(-10)
                : DateTime.UtcNow.AddMinutes(-1),
            SigningCredentials = new SigningCredentials(
                new X509SecurityKey(certificate),
                SecurityAlgorithms.RsaSha256),
        };

        return new JwtSecurityTokenHandler().CreateEncodedJwt(descriptor);
    }

    private HttpClient CreateIdentityClient() =>
        identityFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri(Issuer),
            HandleCookies = true,
        });

    private static ExchangeAccount CreateBusinessAccount(Guid ownerId) =>
        ExchangeAccount.Create(
            ExchangeAccountId.New(),
            UserId.FromGuid(ownerId),
            ExchangeId.Bybit,
            ExchangeAccountProviderIdentity.From("provider-account"),
            "Основной",
            ExchangeAccountConnectionStatus.Connected,
            ExchangeAccountCapabilities.ReadBalance | ExchangeAccountCapabilities.ReadPositions);

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static async Task<string[]> ReadTableNamesAsync(IdentityDbContext context)
    {
        var connection = context.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT table_name
            FROM information_schema.tables
            WHERE table_schema = 'public'
            """;
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        return tables.ToArray();
    }

    private static async Task<string> ReadColumnDataTypeAsync(
        IdentityDbContext context,
        string tableName,
        string columnName)
    {
        var connection = context.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT data_type
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND table_name = @table
              AND column_name = @column
            """;
        var tableParameter = command.CreateParameter();
        tableParameter.ParameterName = "table";
        tableParameter.Value = tableName;
        command.Parameters.Add(tableParameter);
        var columnParameter = command.CreateParameter();
        columnParameter.ParameterName = "column";
        columnParameter.Value = columnName;
        command.Parameters.Add(columnParameter);

        return (string)(await command.ExecuteScalarAsync()
            ?? throw new InvalidOperationException($"Column {tableName}.{columnName} was not found."));
    }

}
