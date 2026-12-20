using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using MAKH.Api.Identity;
using MAKH.Application.Security;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace MAKH.Api.SecurityTests;

public sealed class LocalRegistrationIntegrationTests
{
    private static readonly Guid ReviewerId = Guid.Parse("00000000-0000-0000-0000-000000000051");
    [Fact]
    public async Task RegistrationVerifiesOnceAgainstDisposablePostgres()
    {
        var connection = Environment.GetEnvironmentVariable("MAKH_REGISTRATION_TEST_CONNECTION");
        if (string.IsNullOrWhiteSpace(connection)) return;
        var signingKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);

        using var delivery = new MailCapture();
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Platform"] = connection,
                    ["LocalIdentity:RegistrationEnabled"] = "true",
                    ["LocalIdentity:SignInEnabled"] = "true",
                    ["PaperWorkspace:WatchlistsEnabled"] = "true",
                    ["AccessRequests:Enabled"] = "true",
                    ["LocalIdentity:JwtSigningKey"] = Convert.ToBase64String(signingKey),
                    ["LocalIdentity:JwtIssuer"] = "https://trading.example.test",
                    ["LocalIdentity:JwtAudience"] = "trading-test",
                    ["Identity:OtpHmacKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
                    ["Mail:BaseUrl"] = "https://send.api.mailtrap.io",
                    ["Mail:ApiToken"] = "fixture-mail-token",
                    ["Mail:FromEmail"] = "sender@example.test",
                    ["Mail:FromName"] = "Trading test",
                }));
            builder.ConfigureTestServices(services => services.AddHttpClient<IdentityMessageDelivery>()
                .ConfigurePrimaryHttpMessageHandler(() => delivery));
        });
        using var client = factory.CreateClient();
        var registration = new { name = "Synthetic tester", email = $"{Guid.NewGuid():N}@example.test", password = "Trading!Test123" };
        using var registered = await client.PostAsJsonAsync("/auth/local/register", registration);
        var result = await registered.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.Accepted, registered.StatusCode);
        Assert.Matches("^[0-9]{6}$", delivery.Code);
        var challengeId = result.GetProperty("challengeId").GetGuid();

        using var duplicate = await client.PostAsJsonAsync("/auth/local/register", registration);
        Assert.Equal(HttpStatusCode.Accepted, duplicate.StatusCode);
        Assert.Equal(1, delivery.Count);

        var wrongCode = delivery.Code == "000000" ? "111111" : "000000";
        using var wrong = await client.PostAsJsonAsync("/auth/local/verify-email", new { challengeId, code = wrongCode });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        using var verified = await client.PostAsJsonAsync("/auth/local/verify-email", new { challengeId, code = delivery.Code });
        Assert.Equal(HttpStatusCode.NoContent, verified.StatusCode);
        using var replay = await client.PostAsJsonAsync("/auth/local/verify-email", new { challengeId, code = delivery.Code });
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);

        using var badPassword = await client.PostAsJsonAsync("/auth/local/sign-in", new
        {
            email = registration.email, password = "incorrect",
        });
        Assert.Equal(HttpStatusCode.Unauthorized, badPassword.StatusCode);
        Assert.Equal(1, delivery.Count);
        using var signIn = await client.PostAsJsonAsync("/auth/local/sign-in", registration);
        Assert.Equal(HttpStatusCode.Accepted, signIn.StatusCode);
        Assert.Equal(2, delivery.Count);
        var signInResult = await signIn.Content.ReadFromJsonAsync<JsonElement>();
        var signInChallenge = signInResult.GetProperty("challengeId").GetGuid();
        Assert.Equal(300, signInResult.GetProperty("expiresIn").GetInt32());
        await using (var expiryScope = factory.Services.CreateAsyncScope())
        {
            var db = expiryScope.ServiceProvider.GetRequiredService<MAKH.Infrastructure.Persistence.PlatformDbContext>();
            var expiredAt = DateTimeOffset.UtcNow.AddSeconds(-1);
            await db.LocalOtpChallenges.Where(row => row.Id == signInChallenge)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.ExpiresAt, expiredAt));
        }
        using var resend = await client.PostAsJsonAsync("/auth/local/sign-in/resend", new { challengeId = signInChallenge });
        Assert.Equal(HttpStatusCode.Accepted, resend.StatusCode);
        Assert.Equal(3, delivery.Count);
        var renewedChallenge = (await resend.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
        Assert.NotEqual(signInChallenge, renewedChallenge);
        signInChallenge = renewedChallenge;
        using var signedIn = await client.PostAsJsonAsync("/auth/local/sign-in/verify", new
        {
            challengeId = signInChallenge, code = delivery.Code,
        });
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var signedInResult = await signedIn.Content.ReadFromJsonAsync<JsonElement>();
        var jwt = signedInResult.GetProperty("accessToken").GetString()!;
        var handler = new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler();
        var validation = await handler.ValidateTokenAsync(jwt, new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidIssuer = "https://trading.example.test",
            ValidAudience = "trading-test",
            ValidTypes = ["at+jwt"],
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(signingKey),
        });
        Assert.True(validation.IsValid);
        Assert.DoesNotContain(validation.ClaimsIdentity.Claims, claim => claim.Type is "makh_role" or "makh_permission");
        using var sessionRequest = new HttpRequestMessage(HttpMethod.Get, "/auth/local/session");
        sessionRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
        using var session = await client.SendAsync(sessionRequest);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var unscoped = await session.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(JsonValueKind.Null, unscoped.GetProperty("accountId").ValueKind);
        var userId = unscoped.GetProperty("userId").GetGuid();
        await using (var accountScope = factory.Services.CreateAsyncScope())
        {
            var accounts = accountScope.ServiceProvider.GetRequiredService<MAKH.Infrastructure.Persistence.PlatformDbContext>();
            var accountId = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var account = new MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccount(accountId,
                "synthetic", accountId.ToString("N"), MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccountMode.Paper, now);
            account.ChangeStatus(MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccountStatus.Active);
            accounts.TradingAccounts.Add(account);
            accounts.AccountEntitlements.Add(new MAKH.Infrastructure.Persistence.IdentityAccount.AccountEntitlement(
                Guid.NewGuid(), userId, accountId, MAKH.Infrastructure.Persistence.IdentityAccount.AccountAccess.View, now));
            await accounts.SaveChangesAsync();
            using var scopedRequest = new HttpRequestMessage(HttpMethod.Get, "/auth/local/session");
            scopedRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var scopedResponse = await client.SendAsync(scopedRequest);
            var scopedSession = await scopedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(accountId, scopedSession.GetProperty("accountId").GetGuid());
            using var dashboardRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/dashboard");
            dashboardRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var dashboard = await client.SendAsync(dashboardRequest);
            Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
            var watchlistPath = $"/api/v1/paper/accounts/{accountId}/watchlist";
            using var viewOnly = await SendBearerAsync(client, HttpMethod.Put, watchlistPath + "/SYNB", jwt);
            Assert.Equal(HttpStatusCode.Forbidden, viewOnly.StatusCode);
            accounts.AccountEntitlements.Add(new MAKH.Infrastructure.Persistence.IdentityAccount.AccountEntitlement(
                Guid.NewGuid(), userId, accountId, MAKH.Infrastructure.Persistence.IdentityAccount.AccountAccess.ManageWatchlist, now));
            await accounts.SaveChangesAsync();
            using var added = await SendBearerAsync(client, HttpMethod.Put, watchlistPath + "/synb", jwt);
            Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
            using var listed = await SendBearerAsync(client, HttpMethod.Get, watchlistPath, jwt);
            Assert.Equal("SYNB", Assert.Single((await listed.Content.ReadFromJsonAsync<string[]>())!));
            using var otherAccount = await SendBearerAsync(client, HttpMethod.Delete,
                $"/api/v1/paper/accounts/{Guid.NewGuid()}/watchlist/SYNB", jwt);
            Assert.Equal(HttpStatusCode.Forbidden, otherAccount.StatusCode);
            using var deleted = await SendBearerAsync(client, HttpMethod.Delete, watchlistPath + "/SYNB", jwt);
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
            using var empty = await SendBearerAsync(client, HttpMethod.Get, watchlistPath, jwt);
            Assert.Empty((await empty.Content.ReadFromJsonAsync<string[]>())!);
            foreach (var module in new[] { "trading", "risk" })
            {
                foreach (var (requestedId, expected) in new[]
                {
                    (accountId, HttpStatusCode.OK), (Guid.NewGuid(), HttpStatusCode.Forbidden),
                })
                {
                    using var overviewRequest = new HttpRequestMessage(HttpMethod.Get,
                        $"/api/v1/{module}/accounts/{requestedId}/overview");
                    overviewRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
                    using var overview = await client.SendAsync(overviewRequest);
                    Assert.Equal(expected, overview.StatusCode);
                }
            }
            using var scannerRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/scanner/snapshot");
            scannerRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var scanner = await client.SendAsync(scannerRequest);
            Assert.Equal(HttpStatusCode.NotFound, scanner.StatusCode);
            using var adminRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/administration/access-requests/permission");
            adminRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var admin = await client.SendAsync(adminRequest);
            Assert.Equal(HttpStatusCode.Unauthorized, admin.StatusCode);
            account.ChangeStatus(MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccountStatus.Suspended);
            await accounts.SaveChangesAsync();
            using var suspendedRequest = new HttpRequestMessage(HttpMethod.Get, "/auth/local/session");
            suspendedRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var suspendedResponse = await client.SendAsync(suspendedRequest);
            var suspendedSession = await suspendedResponse.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(JsonValueKind.Null, suspendedSession.GetProperty("accountId").ValueKind);
            using var blockedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/dashboard");
            blockedRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
            using var blocked = await client.SendAsync(blockedRequest);
            Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        }
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Get, "/auth/local/session");
        invalidRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "invalid-token");
        using var invalidSession = await client.SendAsync(invalidRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, invalidSession.StatusCode);
        using var signInReplay = await client.PostAsJsonAsync("/auth/local/sign-in/verify", new
        {
            challengeId = signInChallenge, code = delivery.Code,
        });
        Assert.Equal(HttpStatusCode.BadRequest, signInReplay.StatusCode);

        const string replacement = "Replaced!Test123";
        using var recovery = await client.PostAsJsonAsync("/auth/local/password-reset", new { registration.email });
        Assert.Equal(HttpStatusCode.Accepted, recovery.StatusCode);
        var recoveryChallenge = (await recovery.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
        var resetPayload = new { challengeId = recoveryChallenge, code = delivery.Code, password = replacement };
        using var wrongReset = await client.PostAsJsonAsync("/auth/local/password-reset/complete",
            resetPayload with { code = delivery.Code == "000000" ? "111111" : "000000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongReset.StatusCode);
        using var reset = await client.PostAsJsonAsync("/auth/local/password-reset/complete", resetPayload);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);
        using var resetReplay = await client.PostAsJsonAsync("/auth/local/password-reset/complete", resetPayload);
        Assert.Equal(HttpStatusCode.BadRequest, resetReplay.StatusCode);
        using var staleRequest = new HttpRequestMessage(HttpMethod.Get, "/auth/local/session");
        staleRequest.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", jwt);
        using var stale = await client.SendAsync(staleRequest);
        Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
        await using (var passwordScope = factory.Services.CreateAsyncScope())
        {
            var manager = passwordScope.ServiceProvider.GetRequiredService<
                Microsoft.AspNetCore.Identity.UserManager<MAKH.Infrastructure.Persistence.IdentityAccount.LocalIdentityUser>>();
            var identity = (await manager.FindByEmailAsync(registration.email))!;
            Assert.False(await manager.CheckPasswordAsync(identity, registration.password));
            Assert.True(await manager.CheckPasswordAsync(identity, replacement));
        }

        var intake = new
        {
            name = "Synthetic tester", email = registration.email, country = "NG",
            intendedUse = "research", consent = true,
        };
        using var accessAccepted = await client.PostAsJsonAsync("/api/v1/access-requests", intake);
        Assert.Equal(HttpStatusCode.Accepted, accessAccepted.StatusCode);
        using var accessDuplicate = await client.PostAsJsonAsync("/api/v1/access-requests", intake);
        Assert.Equal(HttpStatusCode.Accepted, accessDuplicate.StatusCode);
        using var denied = await client.GetAsync("/api/v1/administration/access-requests/");
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        await using var scope = factory.Services.CreateAsyncScope();
        var database = scope.ServiceProvider.GetRequiredService<MAKH.Infrastructure.Persistence.PlatformDbContext>();
        var normalizedEmail = registration.email.ToUpperInvariant();
        var queued = Assert.Single(database.AccessRequests.Where(row => row.NormalizedEmail == normalizedEmail));
        await using var reviewerFactory = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["AccessRequests:ApprovalDeliveryEnabled"] = "true" }));
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILocalPermissionReader, ReviewerPermission>();
                services.AddAuthentication(options => options.DefaultAuthenticateScheme = "test-reviewer")
                    .AddScheme<AuthenticationSchemeOptions, ReviewerAuthentication>("test-reviewer", _ => { });
            });
        });
        using var reviewer = reviewerFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        using var permission = await reviewer.GetAsync("/api/v1/administration/access-requests/permission");
        Assert.Equal(HttpStatusCode.NoContent, permission.StatusCode);
        var route = $"/api/v1/administration/access-requests/{queued.Id}/decision";
        await using var generalAdminFactory = reviewerFactory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<ILocalPermissionReader, GeneralAdminPermission>()));
        using var generalAdmin = generalAdminFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        using var visibleQueue = await generalAdmin.GetAsync("/api/v1/administration/access-requests/");
        Assert.Equal(HttpStatusCode.OK, visibleQueue.StatusCode);
        using var generalDecision = await generalAdmin.PostAsJsonAsync(route, new { status = "Approved" });
        Assert.Equal(HttpStatusCode.Forbidden, generalDecision.StatusCode);
        using var missingCsrf = await reviewer.PostAsJsonAsync(route, new { status = "Approved" });
        Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
        var csrf = await reviewer.GetFromJsonAsync<JsonElement>("/auth/csrf");
        reviewer.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf.GetProperty("token").GetString());
        using var approved = await reviewer.PostAsJsonAsync(route, new { status = "Approved" });
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        using var secondDecision = await reviewer.PostAsJsonAsync(route, new { status = "Declined" });
        Assert.Equal(HttpStatusCode.Conflict, secondDecision.StatusCode);
        await database.Entry(queued).ReloadAsync();
        Assert.Equal(ReviewerId, queued.ReviewedBy);
        Assert.NotNull(queued.ReviewedAt);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.Approved, queued.Status);
        for (var attempt = 0; attempt < 25 && queued.ApprovalNoticeSentAt is null; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await database.Entry(queued).ReloadAsync();
        }
        Assert.NotNull(queued.ApprovalNoticeSentAt);
        Assert.False(queued.ApprovalNoticePending);
        Assert.Equal(1, queued.ApprovalNoticeAttempts);

        await using var autoFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AccessRequests:AutoReadOnlyEnabled"] = "true",
                    ["AccessRequests:ApprovalDeliveryEnabled"] = "true",
                    ["LocalIdentity:RegistrationEnabled"] = "false",
                })));
        using var applicant = autoFactory.CreateClient();
        var newEmail = $"{Guid.NewGuid():N}@example.test";
        var application = intake with { email = newEmail, intendedUse = "risk" };
        using var submitted = await applicant.PostAsJsonAsync("/api/v1/access-requests", application);
        Assert.Equal(HttpStatusCode.Accepted, submitted.StatusCode);
        var normalizedNewEmail = newEmail.ToUpperInvariant();
        var pending = await database.AccessRequests.SingleAsync(row => row.NormalizedEmail == normalizedNewEmail);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.AwaitingEmailVerification, pending.Status);
        await WaitForNoticeAsync(database, pending);
        Assert.Equal("MAKH Trading request received", delivery.Subject);
        var link = new Uri(delivery.Text.Split("Verify your request: ", StringSplitOptions.None)[1]);
        var ticket = Uri.UnescapeDataString(link.Fragment["#ticket=".Length..]);
        using var accessVerification = await applicant.PostAsJsonAsync("/api/v1/access-requests/verify", new { ticket });
        Assert.Equal(HttpStatusCode.NoContent, accessVerification.StatusCode);
        using var duplicateVerification = await applicant.PostAsJsonAsync("/api/v1/access-requests/verify", new { ticket });
        Assert.Equal(HttpStatusCode.BadRequest, duplicateVerification.StatusCode);
        await database.Entry(pending).ReloadAsync();
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.VerifiedPendingReview, pending.Status);
        await WaitForNoticeAsync(database, pending);
        Assert.Contains("account under review", delivery.Subject);

        using var enrollment = await applicant.PostAsJsonAsync("/auth/local/register", registration with { email = newEmail });
        Assert.Equal(HttpStatusCode.Accepted, enrollment.StatusCode);
        var enrollmentId = (await enrollment.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
        using var confirmed = await applicant.PostAsJsonAsync("/auth/local/verify-email", new { challengeId = enrollmentId, code = delivery.Code });
        Assert.Equal(HttpStatusCode.NoContent, confirmed.StatusCode);
        var grant = await database.AccountEntitlements.AsNoTracking().SingleAsync(row => row.AccountId == pending.Id);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccountAccess.View, grant.Permission);
        Assert.False(grant.AllowsLiveTrading);
        Assert.False(await database.UserRoles.AnyAsync(row => row.UserId == grant.UserId));
        using var decline = await reviewer.PostAsJsonAsync(
            $"/api/v1/administration/access-requests/{pending.Id}/decision", new { status = "Declined" });
        Assert.Equal(HttpStatusCode.NoContent, decline.StatusCode);
        var provisionalAccount = await database.TradingAccounts.AsNoTracking().SingleAsync(row => row.Id == pending.Id);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccountStatus.Suspended, provisionalAccount.Status);
    }

    private static async Task<HttpResponseMessage> SendBearerAsync(HttpClient client, HttpMethod method,
        string path, string token)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task WaitForNoticeAsync(MAKH.Infrastructure.Persistence.PlatformDbContext db,
        MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestRecord row)
    {
        for (var attempt = 0; attempt < 25 && row.ApprovalNoticeSentAt is null; attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            await db.Entry(row).ReloadAsync();
        }
        Assert.NotNull(row.ApprovalNoticeSentAt);
    }

    private sealed class GeneralAdminPermission : ILocalPermissionReader
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId == ReviewerId && permission is
                (AuthorizationPolicies.AdministrationAccess or AuthorizationPolicies.UserAdministration));
    }

    private sealed class ReviewerPermission : ILocalPermissionReader
    {
        public Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken cancellationToken = default) =>
            Task.FromResult(userId == ReviewerId && permission is
                (AuthorizationPolicies.AdministrationAccess or AuthorizationPolicies.AccessRequestApproval));
    }

    private sealed class ReviewerAuthentication(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var principal = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(PlatformClaims.Subject, ReviewerId.ToString("D")),
                    new Claim(PlatformClaims.AuthenticationMethod, "mfa"),
                    new Claim(PlatformClaims.AuthenticationTime, DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                        .ToString(System.Globalization.CultureInfo.InvariantCulture)),
                ], Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
        }
    }

    private sealed class MailCapture : HttpMessageHandler
    {
        public string Code { get; private set; } = string.Empty;
        public int Count { get; private set; }
        public string Text { get; private set; } = string.Empty;
        public string Subject { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://send.api.mailtrap.io/api/send", request.RequestUri?.AbsoluteUri);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var text = body.GetProperty("text").GetString()!;
            Text = text;
            Subject = body.GetProperty("subject").GetString()!;
            Code = System.Text.RegularExpressions.Regex.Match(text, @"\b[0-9]{6}\b").Value;
            Count++;
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
