using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal static class LocalAdminMfaEndpoints
{
    private const string ReplayProvider = "TradingAdminAuthenticator";

    internal static bool Enabled(IConfiguration config) =>
        config.GetValue<bool>("LocalIdentity:SignInEnabled") && config.GetValue<bool>("LocalIdentity:AdminMfaEnabled");

    internal static void MapLocalAdminMfa(this WebApplication app)
    {
        if (!Enabled(app.Configuration)) return;
        var routes = app.MapGroup("/auth/local/admin-mfa").RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(LocalJwtAuthenticationHandler.SchemeName).RequireAuthenticatedUser()
                .AddRequirements(new LocalPermissionRequirement(AuthorizationPolicies.AdministrationAccess)))
            .RequireRateLimiting(LocalRegistrationEndpoints.AdminMfaPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        routes.MapGet("/status", async (HttpContext http, UserManager<LocalIdentityUser> users) =>
        {
            var user = await FindAsync(http, users);
            return user is null ? Unavailable() : Results.Ok(new { enrolled = user.TwoFactorEnabled });
        });
        routes.MapPost("/setup", SetupAsync);
        routes.MapPost("/verify", VerifyAsync);
    }

    private static async Task<IResult> SetupAsync(HttpContext http, UserManager<LocalIdentityUser> users,
        PlatformDbContext db, CancellationToken ct)
    {
        var user = await FindAsync(http, users);
        if (user is null) return Unavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, user.Id, ct);
        await db.Entry(user).ReloadAsync(ct);
        if (user.TwoFactorEnabled || !user.EmailConfirmed || !RevisionMatches(http, user)) return Results.Conflict();
        var key = await users.GetAuthenticatorKeyAsync(user);
        if (string.IsNullOrEmpty(key))
        {
            if (!(await users.ResetAuthenticatorKeyAsync(user)).Succeeded) return Unavailable();
            key = await users.GetAuthenticatorKeyAsync(user);
        }
        if (string.IsNullOrEmpty(key)) return Unavailable();
        // ResetAuthenticatorKeyAsync can rotate the stamp. Return a replacement ordinary token,
        // never an elevated token, so the same session can finish entering its first code.
        var issuer = http.RequestServices.GetRequiredService<LocalAccessTokenIssuer>();
        var ordinaryToken = issuer.Issue(user.Id, await users.GetSecurityStampAsync(user));
        await tx.CommitAsync(ct);
        return Results.Ok(new { key, accessToken = ordinaryToken, expiresIn = 600 });
    }

    private static async Task<IResult> VerifyAsync(Attempt attempt, HttpContext http,
        UserManager<LocalIdentityUser> users, PlatformDbContext db, LocalAccessTokenIssuer issuer,
        TimeProvider clock, CancellationToken ct)
    {
        if (attempt.Code is not { Length: 6 } || !attempt.Code.All(char.IsAsciiDigit)) return InvalidCode();
        var user = await FindAsync(http, users);
        if (user is null) return Unavailable();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockAsync(db, user.Id, ct);
        await db.Entry(user).ReloadAsync(ct);
        if (!user.EmailConfirmed || !RevisionMatches(http, user) || await users.IsLockedOutAsync(user)
            || string.IsNullOrEmpty(await users.GetAuthenticatorKeyAsync(user))) return InvalidCode();
        // The framework validates RFC 6238 codes. Retain a bounded per-code marker
        // to stop repeated use during the framework's acceptance window.
        var now = clock.GetUtcNow();
        var marker = LocalAccessTokenIssuer.PasswordRevision($"{await users.GetSecurityStampAsync(user)}:{attempt.Code}");
        var usedAtText = await users.GetAuthenticationTokenAsync(user, ReplayProvider, marker);
        if (long.TryParse(usedAtText, System.Globalization.CultureInfo.InvariantCulture, out var usedAt)
            && now.ToUnixTimeSeconds() - usedAt < 300) return InvalidCode();
        if (!await users.VerifyTwoFactorTokenAsync(user, TokenOptions.DefaultAuthenticatorProvider, attempt.Code))
            return InvalidCode();
        // Enabling the first authenticator may rotate the security stamp.
        if (!user.TwoFactorEnabled && !(await users.SetTwoFactorEnabledAsync(user, true)).Succeeded)
            return Unavailable();
        var stamp = await users.GetSecurityStampAsync(user);
        marker = LocalAccessTokenIssuer.PasswordRevision($"{stamp}:{attempt.Code}");
        var previous = await db.UserTokens.Where(row => row.UserId == user.Id && row.LoginProvider == ReplayProvider)
            .ToListAsync(ct);
        db.UserTokens.RemoveRange(previous.Where(row => long.TryParse(row.Value,
            System.Globalization.CultureInfo.InvariantCulture, out var at) && now.ToUnixTimeSeconds() - at >= 300));
        // Refuse all further verification with the same successful code on concurrent requests.
        if (!(await users.SetAuthenticationTokenAsync(user, ReplayProvider, marker,
                now.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture))).Succeeded)
            return Unavailable();
        var token = issuer.Issue(user.Id, stamp, adminAuthenticatorVerified: true);
        await tx.CommitAsync(ct);
        http.RequestServices.GetRequiredService<LocalBrowserSession>().Elevate(http, user.Id, stamp);
        return Results.Ok(new { accessToken = token, expiresIn = 600 });
    }

    private static Task<LocalIdentityUser?> FindAsync(HttpContext http, UserManager<LocalIdentityUser> users) =>
        Guid.TryParse(http.User.FindFirst(PlatformClaims.Subject)?.Value, out var id)
            ? users.FindByIdAsync(id.ToString("D")) : Task.FromResult<LocalIdentityUser?>(null);

    private static Task<int> LockAsync(PlatformDbContext db, Guid user, CancellationToken ct)
    {
        var key = $"local-admin-mfa:{user:D}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    internal static bool IsBearerAdmin(HttpContext context) =>
        context.User.Identity?.AuthenticationType == LocalJwtAuthenticationHandler.SchemeName
        && context.User.HasClaim(PlatformClaims.AuthenticationMethod, "mfa");

    private static bool RevisionMatches(HttpContext http, LocalIdentityUser user) =>
        user.SecurityStamp is { Length: > 0 } stamp && string.Equals(
            http.User.FindFirst(LocalAccessTokenIssuer.PasswordRevisionClaim)?.Value,
            LocalAccessTokenIssuer.PasswordRevision(stamp), StringComparison.Ordinal);

    private static IResult InvalidCode() => Results.BadRequest(new { message = "Enter a current authenticator code." });
    private static IResult Unavailable() => Results.StatusCode(StatusCodes.Status403Forbidden);
    internal sealed record Attempt(string? Code);
}
