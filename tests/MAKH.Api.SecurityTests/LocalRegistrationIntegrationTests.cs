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
                    ["PaperWorkspace:ControlsEnabled"] = "true",
                    ["AccessRequests:UserChangesEnabled"] = "true",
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
            var paperPath = $"/api/v1/paper/accounts/{accountId}";
            var orderId = Guid.NewGuid();
            var orderInput = new { id = orderId, symbol = "SYNB", side = "Buy", quantity = 10, limitPrice = 5m };
            using var noTrade = await SendBearerAsync(client, HttpMethod.Post, paperPath + "/simulated-orders", jwt, orderInput);
            Assert.Equal(HttpStatusCode.Forbidden, noTrade.StatusCode);
            foreach (var capability in new[] {
                MAKH.Infrastructure.Persistence.IdentityAccount.AccountAccess.Trade,
                MAKH.Infrastructure.Persistence.IdentityAccount.AccountAccess.ManageRisk })
                accounts.AccountEntitlements.Add(new MAKH.Infrastructure.Persistence.IdentityAccount.AccountEntitlement(
                    Guid.NewGuid(), userId, accountId, capability, now));
            await accounts.SaveChangesAsync();
            using var rules = await SendBearerAsync(client, HttpMethod.Put, paperPath + "/risk-rules", jwt,
                new { maxQuantity = 10, maxOrderNotional = 60, maxOpenNotional = 100, maxOpenOrders = 2 });
            Assert.Equal(HttpStatusCode.OK, rules.StatusCode);
            using var blockedByRisk = await SendBearerAsync(client, HttpMethod.Post, paperPath + "/simulated-orders",
                jwt, orderInput with { quantity = 11 });
            Assert.Equal(HttpStatusCode.Conflict, blockedByRisk.StatusCode);
            using var placed = await SendBearerAsync(client, HttpMethod.Post, paperPath + "/simulated-orders", jwt, orderInput);
            Assert.Equal(HttpStatusCode.Created, placed.StatusCode);
            using var repeated = await SendBearerAsync(client, HttpMethod.Post, paperPath + "/simulated-orders", jwt, orderInput);
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            using var crossCancel = await SendBearerAsync(client, HttpMethod.Post,
                $"/api/v1/paper/accounts/{Guid.NewGuid()}/simulated-orders/{orderId}/cancel", jwt);
            Assert.Equal(HttpStatusCode.Forbidden, crossCancel.StatusCode);
            using var canceled = await SendBearerAsync(client, HttpMethod.Post, $"{paperPath}/simulated-orders/{orderId}/cancel", jwt);
            Assert.Equal(HttpStatusCode.NoContent, canceled.StatusCode);
            using var orderList = await SendBearerAsync(client, HttpMethod.Get, paperPath + "/simulated-orders", jwt);
            Assert.Equal(HttpStatusCode.OK, orderList.StatusCode);
            var savedOrder = Assert.Single((await orderList.Content.ReadFromJsonAsync<JsonElement[]>())!);
            Assert.Equal(JsonValueKind.String, savedOrder.GetProperty("canceledAt").ValueKind);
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
        var generalCsrf = await generalAdmin.GetFromJsonAsync<JsonElement>("/auth/csrf");
        generalAdmin.DefaultRequestHeaders.Add("X-CSRF-TOKEN", generalCsrf.GetProperty("token").GetString());
        var profilePath = $"/api/v1/administration/users/{grant.UserId}/paper-profile";
        using var noOwnerRequest = await generalAdmin.PutAsJsonAsync(profilePath, new { accountType = "paper" });
        Assert.Equal(HttpStatusCode.Forbidden, noOwnerRequest.StatusCode);
        using var applicantSignIn = await applicant.PostAsJsonAsync("/auth/local/sign-in", registration with { email = newEmail });
        var applicantChallenge = (await applicantSignIn.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
        using var applicantVerification = await applicant.PostAsJsonAsync("/auth/local/sign-in/verify", new
        { challengeId = applicantChallenge, code = delivery.Code });
        var applicantJwt = (await applicantVerification.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using var change = await SendBearerAsync(applicant, HttpMethod.Post, "/api/v1/account/change-requests",
            applicantJwt, new { accountType = "paper" });
        Assert.Equal(HttpStatusCode.Accepted, change.StatusCode);
        var requestedChangeId = await database.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM iam.requested_user_changes WHERE user_id = {grant.UserId}
            """).SingleAsync();
        using var differentChange = await generalAdmin.PutAsJsonAsync(profilePath,
            new { accountType = "risk", requestId = requestedChangeId });
        Assert.Equal(HttpStatusCode.Forbidden, differentChange.StatusCode);
        using var matchingChange = await generalAdmin.PutAsJsonAsync(profilePath,
            new { accountType = "paper", requestId = requestedChangeId });
        Assert.Equal(HttpStatusCode.NoContent, matchingChange.StatusCode);
        using var replayedChange = await generalAdmin.PutAsJsonAsync(profilePath,
            new { accountType = "paper", requestId = requestedChangeId });
        Assert.Equal(HttpStatusCode.Forbidden, replayedChange.StatusCode);
        using var decline = await reviewer.PostAsJsonAsync(
            $"/api/v1/administration/access-requests/{pending.Id}/decision", new { status = "Declined" });
        Assert.Equal(HttpStatusCode.NoContent, decline.StatusCode);
        var provisionalAccount = await database.TradingAccounts.AsNoTracking().SingleAsync(row => row.Id == pending.Id);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.TradingAccountStatus.Suspended, provisionalAccount.Status);

        // Exercise the real worker without waiting five minutes of wall-clock time.
        var adminRole = Guid.NewGuid();
        database.Roles.Add(new Microsoft.AspNetCore.Identity.IdentityRole<Guid>("Test Alerts Admin")
            { Id = adminRole, NormalizedName = "TEST ALERTS ADMIN" });
        database.RoleClaims.Add(new Microsoft.AspNetCore.Identity.IdentityRoleClaim<Guid>
        {
            RoleId = adminRole, ClaimType = PlatformClaims.Permission, ClaimValue = AuthorizationPolicies.AdministrationAccess,
        });
        database.RoleClaims.Add(new Microsoft.AspNetCore.Identity.IdentityRoleClaim<Guid>
        {
            RoleId = adminRole, ClaimType = PlatformClaims.Permission, ClaimValue = AuthorizationPolicies.UserAdministration,
        });
        database.UserRoles.AddRange(
            new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { RoleId = adminRole, UserId = userId },
            new Microsoft.AspNetCore.Identity.IdentityUserRole<Guid> { RoleId = adminRole, UserId = grant.UserId });
        var eligible = Guid.NewGuid();
        var failed = Guid.NewGuid();
        var scheduleNow = DateTimeOffset.UtcNow;
        foreach (var (id, intendedUse) in new[] { (eligible, "paper"), (failed, "research") })
        {
            var address = $"{id:N}@example.test";
            database.AccessRequests.Add(new MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestRecord
            {
                Id = id, Email = address, NormalizedEmail = address.ToUpperInvariant(), Country = "NG",
                Name = "Synthetic timed applicant", IntendedUse = intendedUse, SubmittedAt = scheduleNow,
                Status = MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.AwaitingAutomaticDecision,
            });
        }
        await database.SaveChangesAsync();
        await database.Database.ExecuteSqlAsync($"""
            INSERT INTO iam.access_decision_schedule(request_id, due_at)
            VALUES ({eligible}, {scheduleNow.AddMinutes(5)}), ({failed}, {scheduleNow.AddMinutes(5)})
            """);

        await using var timedFactory = autoFactory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?>
                {
                    ["AccessRequests:TimedApprovalEnabled"] = "true",
                    ["PaperWorkspace:WatchlistsEnabled"] = "false",
                })));
        using var timedApplicant = timedFactory.CreateClient();
        await Task.Delay(TimeSpan.FromSeconds(11));
        var notYetDue = await database.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == eligible);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.AwaitingAutomaticDecision, notYetDue.Status);
        await database.Database.ExecuteSqlAsync($"""
            UPDATE iam.access_decision_schedule SET due_at = {scheduleNow.AddSeconds(-1)}
            WHERE request_id IN ({eligible}, {failed})
            """);
        await WaitUntilAsync(async () => delivery.AdminRecipients.Count >= 2
            && await database.AccessRequests.AnyAsync(row => row.Id == eligible
                && row.Status == MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.VerifiedApproved));
        Assert.Contains(registration.email, delivery.AdminRecipients);
        Assert.Contains(newEmail, delivery.AdminRecipients);
        var approvedTimed = await database.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == eligible);
        var failedTimed = await database.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == failed);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.VerifiedApproved, approvedTimed.Status);
        Assert.Equal(MAKH.Infrastructure.Persistence.IdentityAccount.AccessRequestStatus.VerifiedPendingReview, failedTimed.Status);
        DateTimeOffset? nextAlert = null;
        for (var attempt = 0; attempt < 10 && nextAlert is null; attempt++)
        {
            nextAlert = await database.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT next_alert_at AS "Value" FROM iam.access_decision_schedule WHERE request_id = {failed}
            """).SingleAsync();
            if (nextAlert is null || nextAlert <= DateTimeOffset.UtcNow)
            {
                nextAlert = null;
                await Task.Delay(100);
            }
        }
        Assert.NotNull(nextAlert);
        Assert.InRange(nextAlert.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(59), TimeSpan.FromHours(1));

        await using var localAdminFactory = factory.WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["LocalIdentity:AdminMfaEnabled"] = "true" })));
        using var localAdmin = localAdminFactory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
        });
        using var credentials = await localAdmin.PostAsJsonAsync("/auth/local/sign-in", new
        { email = registration.email, password = replacement });
        Assert.Equal(HttpStatusCode.Accepted, credentials.StatusCode);
        var adminChallenge = (await credentials.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("challengeId").GetGuid();
        using var emailOtp = await localAdmin.PostAsJsonAsync("/auth/local/sign-in/verify",
            new { challengeId = adminChallenge, code = delivery.Code });
        Assert.Equal(HttpStatusCode.OK, emailOtp.StatusCode);
        Assert.False(emailOtp.Headers.Contains("Set-Cookie"));
        var baseToken = (await emailOtp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using var beforeMfa = await SendBearerAsync(localAdmin, HttpMethod.Get, "/api/v1/administration/users", baseToken);
        Assert.Equal(HttpStatusCode.Forbidden, beforeMfa.StatusCode);
        using var setup = await SendBearerAsync(localAdmin, HttpMethod.Post, "/auth/local/admin-mfa/setup", baseToken);
        Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        var setupData = await setup.Content.ReadFromJsonAsync<JsonElement>();
        var setupToken = setupData.GetProperty("accessToken").GetString()!;
        var authenticatorCode = AuthenticatorFixtureCode(setupData.GetProperty("key").GetString()!);
        using var incorrectAuthenticator = await SendBearerAsync(localAdmin, HttpMethod.Post,
            "/auth/local/admin-mfa/verify", setupToken, new { code = "invalid" });
        Assert.Equal(HttpStatusCode.BadRequest, incorrectAuthenticator.StatusCode);
        using var stepUp = await SendBearerAsync(localAdmin, HttpMethod.Post,
            "/auth/local/admin-mfa/verify", setupToken, new { code = authenticatorCode });
        Assert.Equal(HttpStatusCode.OK, stepUp.StatusCode);
        var browserCookie = Assert.Single(stepUp.Headers.GetValues("Set-Cookie"));
        Assert.Contains("max-age=1800", browserCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", browserCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", browserCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", browserCookie, StringComparison.OrdinalIgnoreCase);
        var adminJwt = (await stepUp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()!;
        using var usersPage = await SendBearerAsync(localAdmin, HttpMethod.Get, "/api/v1/administration/users", adminJwt);
        Assert.Equal(HttpStatusCode.OK, usersPage.StatusCode);
        using var noApproval = await SendBearerAsync(localAdmin, HttpMethod.Post, route, adminJwt, new { status = "Approved" });
        Assert.Equal(HttpStatusCode.Forbidden, noApproval.StatusCode);
        using var replayMfa = await SendBearerAsync(localAdmin, HttpMethod.Post, "/auth/local/admin-mfa/verify",
            adminJwt, new { code = authenticatorCode });
        Assert.Equal(HttpStatusCode.BadRequest, replayMfa.StatusCode);
        using var noReenrollment = await SendBearerAsync(localAdmin, HttpMethod.Post, "/auth/local/admin-mfa/setup", adminJwt);
        Assert.Equal(HttpStatusCode.Conflict, noReenrollment.StatusCode);
        using var noProof = await localAdmin.PostAsync("/auth/local/browser-session/refresh", null);
        Assert.Equal(HttpStatusCode.BadRequest, noProof.StatusCode);
        using var refreshed = await BrowserSessionAsync(localAdmin, "refresh");
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        var restored = await refreshed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(restored.GetProperty("adminElevated").GetBoolean());
        using var restoredPage = await SendBearerAsync(localAdmin, HttpMethod.Get, "/api/v1/administration/users",
            restored.GetProperty("accessToken").GetString()!);
        Assert.Equal(HttpStatusCode.OK, restoredPage.StatusCode);
        using var browserLogout = await BrowserSessionAsync(localAdmin, "logout");
        Assert.Equal(HttpStatusCode.NoContent, browserLogout.StatusCode);
        using var afterLogout = await BrowserSessionAsync(localAdmin, "refresh");
        Assert.Equal(HttpStatusCode.Unauthorized, afterLogout.StatusCode);
    }

    private static async Task<HttpResponseMessage> BrowserSessionAsync(HttpClient client, string action)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/auth/local/browser-session/{action}");
        request.Headers.Add("X-MAKH-Session", "1");
        return await client.SendAsync(request);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5350",
        Justification = "Test-only RFC 6238 fixture matches the framework's authenticator provider.")]
    private static string AuthenticatorFixtureCode(string base32)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var bytes = new List<byte>();
        var value = 0;
        var bits = 0;
        foreach (var character in base32)
        {
            value = (value << 5) | alphabet.IndexOf(character, StringComparison.Ordinal);
            bits += 5;
            if (bits < 8) continue;
            bytes.Add((byte)(value >> (bits - 8)));
            bits -= 8;
        }
        Span<byte> counter = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(counter,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        var digest = System.Security.Cryptography.HMACSHA1.HashData(bytes.ToArray(), counter);
        var offset = digest[^1] & 15;
        var truncated = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(digest.AsSpan(offset, 4)) & int.MaxValue;
        return (truncated % 1000000).ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        for (var attempt = 0; attempt < 35 && !await condition(); attempt++)
            await Task.Delay(TimeSpan.FromSeconds(1));
        Assert.True(await condition());
    }

    private static async Task<HttpResponseMessage> SendBearerAsync(HttpClient client, HttpMethod method,
        string path, string token, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body);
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
        public System.Collections.Concurrent.ConcurrentQueue<string> AdminRecipients { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://send.api.mailtrap.io/api/send", request.RequestUri?.AbsoluteUri);
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
            var text = body.GetProperty("text").GetString()!;
            Text = text;
            Subject = body.GetProperty("subject").GetString()!;
            if (Subject == "MAKH Trading access request needs review")
                AdminRecipients.Enqueue(body.GetProperty("to")[0].GetProperty("email").GetString()!);
            Code = System.Text.RegularExpressions.Regex.Match(text, @"\b[0-9]{6}\b").Value;
            Count++;
            return new HttpResponseMessage(HttpStatusCode.Accepted);
        }
    }
}
