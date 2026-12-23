using System.Security.Cryptography;
using System.Text.Json;
using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class LocalBrowserSession(IDataProtectionProvider protection, TimeProvider clock)
{
    private const string CookieName = "__Secure-makh-trading-session";
    private const string CookiePath = "/auth/local/browser-session";
    private static readonly TimeSpan IdleLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan AbsoluteLifetime = TimeSpan.FromHours(8);
    private readonly TimeProvider time = clock;
    private readonly IDataProtector protector = protection.CreateProtector("MAKH.Trading.LocalBrowserSession.v1");

    public void Start(HttpContext http, Guid userId, string stamp, bool mfa = false)
    {
        var now = time.GetUtcNow();
        Write(http, new Ticket(userId, LocalAccessTokenIssuer.PasswordRevision(stamp), now,
            mfa ? now : null, now + IdleLifetime));
    }

    public void Elevate(HttpContext http, Guid userId, string stamp)
    {
        // Only the successful authenticator endpoint calls this method.
        Start(http, userId, stamp, mfa: true);
    }

    public static void Map(WebApplication app)
    {
        var routes = app.MapGroup(CookiePath).AllowAnonymous()
            .RequireRateLimiting(LocalRegistrationEndpoints.Policy);
        routes.MapPost("/refresh", RefreshAsync);
        routes.MapPost("/logout", (HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!IsBrowserRequest(http)) return Results.BadRequest();
            http.Response.Cookies.Delete(CookieName, Options());
            return Results.NoContent();
        });
    }

    private static async Task<IResult> RefreshAsync(HttpContext http, LocalBrowserSession sessions,
        PlatformDbContext db, ILocalPermissionReader permissions, IConfiguration configuration,
        LocalAccessTokenIssuer issuer, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!IsBrowserRequest(http)) return Results.BadRequest();
        var ticket = sessions.Read(http);
        if (ticket is null) return Results.Unauthorized();
        var now = sessions.time.GetUtcNow();
        var stamp = await (from user in db.Users
            join platform in db.PlatformUsers on user.Id equals platform.Id
            where user.Id == ticket.UserId && user.EmailConfirmed && platform.DisabledAt == null
                && (user.LockoutEnd == null || user.LockoutEnd <= now)
            select user.SecurityStamp).SingleOrDefaultAsync(ct);
        if (string.IsNullOrEmpty(stamp) ||
            !string.Equals(ticket.Revision, LocalAccessTokenIssuer.PasswordRevision(stamp), StringComparison.Ordinal))
        {
            http.Response.Cookies.Delete(CookieName, Options());
            return Results.Unauthorized();
        }

        var admin = LocalAdminMfaEndpoints.Enabled(configuration)
            && await permissions.HasPermissionAsync(ticket.UserId, AuthorizationPolicies.AdministrationAccess, ct);
        if (!admin && await (from grant in db.AccountEntitlements
            join account in db.TradingAccounts on grant.AccountId equals account.Id
            where grant.UserId == ticket.UserId && grant.Permission == AccountAccess.View
                && grant.EffectiveFrom <= now && (grant.EffectiveTo == null || grant.EffectiveTo > now)
                && !grant.AllowsLiveTrading && account.Mode == TradingAccountMode.Paper
                && account.Status == TradingAccountStatus.Active
            select account.Id).Distinct().Take(2).CountAsync(ct) != 1)
            return Results.Unauthorized();
        var freshness = configuration.GetValue<int?>("Identity:FreshMfaMinutes") ?? 15;
        var mfa = admin && ticket.MfaAt is { } at && now - at < TimeSpan.FromMinutes(freshness);
        var end = ticket.StartedAt + AbsoluteLifetime;
        var idleEnd = now + IdleLifetime;
        sessions.Write(http, ticket with { IdleUntil = end < idleEnd ? end : idleEnd });
        return Results.Ok(new
        {
            accessToken = issuer.Issue(ticket.UserId, stamp, mfa, ticket.MfaAt),
            expiresIn = 600,
            adminMfaAvailable = admin,
            adminElevated = mfa,
        });
    }

    private Ticket? Read(HttpContext http)
    {
        if (!http.Request.Cookies.TryGetValue(CookieName, out var value) || value.Length > 4096)
            return null;
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(protector.Unprotect(value));
            var now = time.GetUtcNow();
            return ticket is not null && now < ticket.IdleUntil && now < ticket.StartedAt + AbsoluteLifetime
                ? ticket : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException)
        {
            return null;
        }
    }

    private void Write(HttpContext http, Ticket ticket)
    {
        var options = Options();
        options.MaxAge = TimeSpan.FromSeconds(Math.Ceiling((ticket.IdleUntil - time.GetUtcNow()).TotalSeconds));
        http.Response.Cookies.Append(CookieName, protector.Protect(JsonSerializer.Serialize(ticket)), options);
    }

    private static CookieOptions Options() => new()
    {
        Secure = true, HttpOnly = true, SameSite = SameSiteMode.Strict, Path = CookiePath,
    };

    // A cross-origin page cannot send this header without a successful CORS preflight.
    private static bool IsBrowserRequest(HttpContext http) =>
        http.Request.Headers["X-MAKH-Session"] == "1"
        && (!http.Request.Headers.TryGetValue("Sec-Fetch-Site", out var site) || site == "same-origin");

    private sealed record Ticket(Guid UserId, string Revision, DateTimeOffset StartedAt,
        DateTimeOffset? MfaAt, DateTimeOffset IdleUntil);
}
