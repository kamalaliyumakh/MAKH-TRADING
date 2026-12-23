using System.Threading.RateLimiting;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using MAKH.Application.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal static class LocalRegistrationEndpoints
{
    internal const string Policy = "local-registration";
    internal const string WatchlistPolicy = "paper-watchlist";
    internal const string AdminMfaPolicy = "local-admin-mfa";
    private const string RecoveryPolicy = "local-password-recovery";

    public static void AddLocalRegistrationRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(AdminMfaPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst(PlatformClaims.Subject)?.Value ?? "unsigned",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 6,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy(WatchlistPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.User.FindFirst(PlatformClaims.Subject)?.Value ?? "unsigned",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 60,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy(Policy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 12,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
            options.AddPolicy(RecoveryPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 8,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0,
                }));
        });

    public static void MapLocalRegistration(this WebApplication app)
    {
        MapSignIn(app);
        var testerEmail = app.Configuration["LocalIdentity:TesterRegistrationEmail"]?.Trim();
        var testerOnly = !string.IsNullOrWhiteSpace(testerEmail);
        var autoAccess = app.Configuration.GetValue<bool>("AccessRequests:Enabled")
            && app.Configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled");
        var openRegistration = app.Configuration.GetValue<bool>("LocalIdentity:RegistrationEnabled");
        if (!testerOnly && !autoAccess && !openRegistration) return;

        var group = app.MapGroup("/auth/local").AllowAnonymous().RequireRateLimiting(Policy);
        group.MapPost("/register", async (RegisterRequest input, LocalAccountRegistration registration,
            UserManager<LocalIdentityUser> users, LocalEmailVerification verification, ProvisionalTradingAccess provisional,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var email = input.Email?.Trim() ?? string.Empty;
            var requestId = autoAccess ? await provisional.EnrollmentRequestAsync(email.ToUpperInvariant(), cancellationToken) : null;
            var verifiedRequest = requestId.HasValue;
            if (!verifiedRequest && (testerOnly || !openRegistration)
                && !string.Equals(email, testerEmail, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Accepted(value: new
                {
                    challengeId = Guid.NewGuid(),
                    message = "If verification is available for this request, a code will be sent.",
                });
            }
            var result = await registration.RegisterAsync(input.Name, email, input.Password, requestId, cancellationToken);
            if (!result.Succeeded && !result.Errors.Any(error => error.Code == "DuplicateEmail"))
            {
                return Results.BadRequest(new { message = "Enter a valid name and email and a password that meets the password requirements." });
            }

            var challengeId = Guid.NewGuid();
            if (await users.FindByEmailAsync(email) is { } user
                && (result.Succeeded || ((testerOnly || verifiedRequest) && !user.EmailConfirmed
                    && await users.CheckPasswordAsync(user, input.Password))))
            {
                try
                {
                    challengeId = await verification.SendAsync(user.Id, cancellationToken) ?? challengeId;
                }
                catch (HttpRequestException)
                {
                    // Do not expose delivery diagnostics or registration state in the response.
                }
            }

            return Results.Accepted(value: new
            {
                challengeId,
                message = "If verification is available for this request, a code will be sent.",
            });
        });
        group.MapPost("/verify-email", async (VerifyRequest input, PlatformDbContext database,
            LocalEmailVerification verification, HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var userId = await database.LocalOtpChallenges.AsNoTracking()
                .Where(challenge => challenge.Id == input.ChallengeId && challenge.Purpose == LocalOtpPurpose.VerifyEmail)
                .Select(challenge => (Guid?)challenge.UserId).SingleOrDefaultAsync(cancellationToken);
            return userId.HasValue && await verification.ConfirmAsync(userId.Value, input.ChallengeId, input.Code, cancellationToken)
                ? Results.NoContent()
                : Results.BadRequest(new { message = "The verification code is invalid or expired." });
        });
    }

    private static void MapSignIn(WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("LocalIdentity:SignInEnabled")) return;
        LocalBrowserSession.Map(app);

        app.MapGet("/auth/local/session", async (HttpContext context, IConfiguration configuration,
            ILocalPermissionReader permissions, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var subject = context.User.FindFirst(PlatformClaims.Subject)?.Value;
            var adminMfaAvailable = LocalAdminMfaEndpoints.Enabled(configuration)
                && Guid.TryParse(subject, out var userId)
                && await permissions.HasPermissionAsync(userId, AuthorizationPolicies.AdministrationAccess, ct);
            return Results.Ok(new
            {
                userId = subject,
                accountId = context.User.FindFirst(PlatformClaims.AccountId)?.Value,
                accountMode = context.User.FindFirst(PlatformClaims.AccountMode)?.Value,
                adminMfaAvailable,
            });
        }).RequireAuthorization(policy => policy
            .AddAuthenticationSchemes(LocalJwtAuthenticationHandler.SchemeName)
            .RequireAuthenticatedUser());

        var group = app.MapGroup("/auth/local").AllowAnonymous().RequireRateLimiting(Policy);
        var recoveryGroup = app.MapGroup("/auth/local").AllowAnonymous().RequireRateLimiting(RecoveryPolicy);
        recoveryGroup.MapPost("/password-reset", async (RecoveryRequest input, LocalPasswordRecovery recovery,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var challengeId = Guid.NewGuid();
            try
            {
                challengeId = await recovery.BeginAsync(input.Email, cancellationToken) ?? challengeId;
            }
            catch (HttpRequestException)
            {
                // Never disclose whether an address belongs to an account.
            }
            return Results.Accepted(value: new { challengeId, expiresIn = 300 });
        });
        recoveryGroup.MapPost("/password-reset/complete", async (RecoveryCompletion input, LocalPasswordRecovery recovery,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await recovery.CompleteAsync(input.ChallengeId, input.Code, input.Password, cancellationToken)
                ? Results.NoContent()
                : Results.BadRequest(new { message = "Check the code and password requirements, or start again." });
        });
        group.MapPost("/sign-in", async (SignInRequest input, LocalPasswordSignIn signIn,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                return await signIn.BeginAsync(input.Email, input.Password, cancellationToken) is { } challengeId
                    ? Results.Accepted(value: new { challengeId, expiresIn = 300 })
                    : Results.Json(new { message = "Sign-in failed. Check your email and password." },
                        statusCode: StatusCodes.Status401Unauthorized);
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
        group.MapPost("/sign-in/resend", async (ResendRequest input, LocalPasswordSignIn signIn,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try
            {
                return await signIn.ResendAsync(input.ChallengeId, cancellationToken) is { } challengeId
                    ? Results.Accepted(value: new { challengeId, expiresIn = 300 })
                    : Results.BadRequest(new { message = "A new code is unavailable. Start sign-in again." });
            }
            catch (HttpRequestException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
        group.MapPost("/sign-in/verify", async (VerifyRequest input, LocalPasswordSignIn signIn,
            LocalBrowserSession browser, ILocalPermissionReader permissions, IConfiguration configuration,
            HttpContext context, CancellationToken cancellationToken) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var completed = await signIn.CompleteAsync(input.ChallengeId, input.Code, cancellationToken);
            if (completed is null)
                return Results.BadRequest(new { message = "The sign-in code is invalid or expired." });
            if (!LocalAdminMfaEndpoints.Enabled(configuration) ||
                !await permissions.HasPermissionAsync(completed.UserId,
                    AuthorizationPolicies.AdministrationAccess, cancellationToken))
                browser.Start(context, completed.UserId, completed.SecurityStamp);
            return Results.Ok(new { accessToken = completed.Token, tokenType = "Bearer", expiresIn = 600 });
        });
    }

    internal sealed record SignInRequest(string Email, string Password);
    internal sealed record ResendRequest(Guid ChallengeId);
    internal sealed record RecoveryRequest(string Email);
    internal sealed record RecoveryCompletion(Guid ChallengeId, string Code, string Password);
    internal sealed record RegisterRequest(string Name, string Email, string Password);
    internal sealed record VerifyRequest(Guid ChallengeId, string Code);
}
