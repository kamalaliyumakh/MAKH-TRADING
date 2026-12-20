using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal static class PersonalWatchlistEndpoints
{
    internal static void MapPersonalWatchlists(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("LocalIdentity:SignInEnabled")
            || !app.Configuration.GetValue<bool>("PaperWorkspace:WatchlistsEnabled")) return;

        var group = app.MapGroup("/api/v1/paper/accounts/{accountId:guid}/watchlist")
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(LocalJwtAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser().RequireClaim(PlatformClaims.AccountMode, "paper"))
            .RequireRateLimiting(LocalRegistrationEndpoints.WatchlistPolicy);

        group.MapGet("", async (Guid accountId, PlatformDbContext db, TimeProvider clock,
            HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var userId = await AuthorizedUserAsync(accountId, http, db, clock, ct);
            if (userId is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var symbols = await db.Database.SqlQuery<string>($"""
                SELECT symbol AS "Value" FROM account.personal_watchlist_symbols
                WHERE account_id = {accountId} AND user_id = {userId.Value}
                ORDER BY symbol
                """).ToListAsync(ct);
            return Results.Ok(symbols);
        });

        group.MapPut("/{symbol}", async (Guid accountId, string symbol, PlatformDbContext db,
            TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var userId = await AuthorizedUserAsync(accountId, http, db, clock, ct);
            if (userId is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var normalized = NormalizeSymbol(symbol);
            if (normalized is null) return Results.BadRequest();

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // Serialize the cap check without requiring write access to the trading account table.
            var lockKey = $"personal-watchlist:{accountId:D}:{userId.Value:D}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
            if (await AuthorizedUserAsync(accountId, http, db, clock, ct) is null)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var existing = await db.Database.SqlQuery<string>($"""
                SELECT symbol AS "Value" FROM account.personal_watchlist_symbols
                WHERE account_id = {accountId} AND user_id = {userId.Value}
                """).ToListAsync(ct);
            if (existing.Contains(normalized, StringComparer.Ordinal)) return Results.NoContent();
            if (existing.Count >= 100) return Results.Conflict(new { message = "Watchlist limit reached." });
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO account.personal_watchlist_symbols(account_id, user_id, symbol, added_at)
                VALUES ({accountId}, {userId.Value}, {normalized}, {clock.GetUtcNow()})
                ON CONFLICT DO NOTHING
                """, ct);
            await transaction.CommitAsync(ct);
            return Results.NoContent();
        });

        group.MapDelete("/{symbol}", async (Guid accountId, string symbol, PlatformDbContext db,
            TimeProvider clock, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var userId = await AuthorizedUserAsync(accountId, http, db, clock, ct);
            if (userId is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var normalized = NormalizeSymbol(symbol);
            if (normalized is null) return Results.BadRequest();
            await db.Database.ExecuteSqlAsync($"""
                DELETE FROM account.personal_watchlist_symbols
                WHERE account_id = {accountId} AND user_id = {userId.Value} AND symbol = {normalized}
                """, ct);
            return Results.NoContent();
        });
    }

    internal static async Task<Guid?> AuthorizedUserAsync(Guid accountId, HttpContext context,
        PlatformDbContext db, TimeProvider clock, CancellationToken ct,
        AccountAccess permission = AccountAccess.ManageWatchlist)
    {
        if (!Guid.TryParse(context.User.FindFirst(PlatformClaims.AccountId)?.Value, out var scoped)
            || scoped != accountId
            || !Guid.TryParse(context.User.FindFirst(PlatformClaims.Subject)?.Value, out var userId))
            return null;

        var now = clock.GetUtcNow();
        var allowed = await db.AccountEntitlements.AnyAsync(grant => grant.UserId == userId
            && grant.AccountId == accountId && grant.Permission == permission
            && !grant.AllowsLiveTrading && grant.EffectiveFrom <= now
            && (grant.EffectiveTo == null || grant.EffectiveTo > now)
            && grant.Account.Mode == TradingAccountMode.Paper
            && grant.Account.Status == TradingAccountStatus.Active, ct);
        return allowed ? userId : null;
    }

    internal static string? NormalizeSymbol(string? value)
    {
        var normalized = value?.Trim().ToUpperInvariant() ?? "";
        return normalized.Length is > 0 and <= 12 && char.IsAsciiLetterUpper(normalized[0])
            && normalized.All(ch => char.IsAsciiLetterUpper(ch) || char.IsAsciiDigit(ch) || ch is '.' or '-')
                ? normalized : null;
    }
}
