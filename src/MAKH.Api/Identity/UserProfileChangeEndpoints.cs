using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal static class UserProfileChangeEndpoints
{
    private static readonly string[] PaperRoles = ["Paper.Research", "Paper.Trader", "Paper.Risk"];

    internal static void MapUserProfileChanges(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("AccessRequests:UserChangesEnabled")) return;
        if (app.Configuration.GetValue<bool>("LocalIdentity:SignInEnabled"))
            app.MapPost("/api/v1/account/change-requests", RequestAsync)
                .RequireAuthorization(policy => policy.AddAuthenticationSchemes(LocalJwtAuthenticationHandler.SchemeName)
                    .RequireAuthenticatedUser().RequireClaim(PlatformClaims.AccountMode, "paper"))
                .RequireRateLimiting(LocalRegistrationEndpoints.Policy);
        var admins = app.MapGroup("/api/v1/administration/users")
            .RequireAuthorization(AuthorizationPolicies.AdministrationAccess, AuthorizationPolicies.UserAdministration);
        if (LocalAdminMfaEndpoints.Enabled(app.Configuration)) admins.WithMetadata(new LocalJwtReadAccess());
        admins.MapGet("", ListAsync);
        admins.MapGet("/permission", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        });
        admins.MapPut("/{userId:guid}/paper-profile", UpdateAsync);
    }

    private static async Task<IResult> RequestAsync(ProfileChange input, PlatformDbContext db, TimeProvider clock,
        HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!TrySubject(http, out var userId)) return Denied();
        if (ProvisionalTradingAccess.RequestedPermission(input.AccountType ?? "") is null) return Results.BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(db, userId, ct);
        if (!await IsRequestCreatedAsync(db, userId, ct)) return Denied();
        var inserted = await db.Database.ExecuteSqlAsync($"""
            INSERT INTO iam.requested_user_changes(id, user_id, account_type, created_at)
            VALUES ({Guid.NewGuid()}, {userId}, {input.AccountType}, {clock.GetUtcNow()})
            ON CONFLICT DO NOTHING
            """, ct);
        await tx.CommitAsync(ct);
        return inserted == 1 ? Results.Accepted() : Results.Conflict(new { message = "A change request is already pending." });
    }

    private static async Task<IResult> ListAsync(int? offset, PlatformDbContext db, HttpContext http,
        CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (offset is < 0 or > 10000) return Results.BadRequest();
        var users = await (from identity in db.Users
            join platform in db.PlatformUsers on identity.Id equals platform.Id
            orderby platform.CreatedAt descending, identity.Id
            select new { identity.Id, identity.Email, identity.EmailConfirmed, platform.DisplayName, platform.DisabledAt })
            .Skip(offset ?? 0).Take(50).ToListAsync(ct);
        var ids = users.Select(user => user.Id).ToArray();
        var protectedUsers = await db.Database.SqlQuery<Guid>($"""
            SELECT user_id AS "Value" FROM iam.request_created_users WHERE user_id = ANY({ids})
            """).ToListAsync(ct);
        var changes = await db.Database.SqlQuery<PendingChange>($"""
            SELECT id AS "Id", user_id AS "UserId", account_type AS "AccountType", created_at AS "CreatedAt"
            FROM iam.requested_user_changes WHERE user_id = ANY({ids}) AND resolved_at IS NULL
            """).ToListAsync(ct);
        var roles = await (from assignment in db.UserRoles join role in db.Roles on assignment.RoleId equals role.Id
            where ids.Contains(assignment.UserId) select new { assignment.UserId, role.Name }).ToListAsync(ct);
        return Results.Ok(users.Select(user => new { user.Id, user.Email, user.EmailConfirmed, user.DisplayName,
            user.DisabledAt, requestCreated = protectedUsers.Contains(user.Id),
            roles = roles.Where(role => role.UserId == user.Id).Select(role => role.Name),
            pending = changes.SingleOrDefault(change => change.UserId == user.Id) }));
    }

    private static async Task<IResult> UpdateAsync(Guid userId, ProfileChange input, PlatformDbContext db,
        UserManager<LocalIdentityUser> users, RoleManager<IdentityRole<Guid>> roles, IConfiguration configuration,
        TimeProvider clock, IAntiforgery antiforgery, HttpContext http, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (!LocalAdminMfaEndpoints.IsBearerAdmin(http)
            && !await antiforgery.IsRequestValidAsync(http)) return Results.BadRequest();
        if (!TrySubject(http, out var reviewer) || reviewer == userId) return Denied();
        var accountType = input.AccountType ?? "";
        var requested = ProvisionalTradingAccess.RequestedPermission(accountType);
        var enabled = requested switch
        {
            AccountAccess.ManageWatchlist => configuration.GetValue<bool>("PaperWorkspace:WatchlistsEnabled"),
            AccountAccess.Trade or AccountAccess.ManageRisk => configuration.GetValue<bool>("PaperWorkspace:ControlsEnabled"),
            _ => false,
        };
        if (!enabled || requested is null) return Results.Conflict();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockUserAsync(db, userId, ct);
        var user = await db.Users.SingleOrDefaultAsync(row => row.Id == userId && row.EmailConfirmed, ct);
        if (user is null || !await db.PlatformUsers.AnyAsync(row => row.Id == userId && row.DisabledAt == null, ct))
            return Results.NotFound();
        var now = clock.GetUtcNow();
        if (await IsRequestCreatedAsync(db, userId, ct))
        {
            if (input.RequestId is not { } changeId || changeId == Guid.Empty) return Denied();
            var consumed = await db.Database.ExecuteSqlAsync($"""
                UPDATE iam.requested_user_changes SET resolved_at = {now}, resolved_by = {reviewer}
                WHERE id = {changeId} AND user_id = {userId} AND account_type = {accountType} AND resolved_at IS NULL
                """, ct);
            if (consumed != 1) return Denied();
        }

        var accounts = await db.AccountEntitlements.Where(row => row.UserId == userId
            && row.Permission == AccountAccess.View && row.EffectiveFrom <= now
            && (row.EffectiveTo == null || row.EffectiveTo > now) && !row.AllowsLiveTrading
            && row.Account.Mode == TradingAccountMode.Paper && row.Account.Status == TradingAccountStatus.Active)
            .Select(row => row.AccountId).Distinct().Take(2).ToListAsync(ct);
        if (accounts.Count != 1) return Results.Conflict();
        var id = accounts[0];
        var lockKey = $"paper-workspace:{id:D}";
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);
        var roleName = requested.Value switch
        {
            AccountAccess.ManageWatchlist => PaperRoles[0],
            AccountAccess.Trade => PaperRoles[1],
            _ => PaperRoles[2],
        };
        var role = await roles.FindByNameAsync(roleName);
        if (role is null)
        {
            role = new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() };
            if (!(await roles.CreateAsync(role)).Succeeded) return Results.Conflict();
        }
        // Role names are not trusted to be safe: they must carry no authorization claims.
        if ((await roles.GetClaimsAsync(role)).Count != 0) return Results.Conflict();
        var previousRoles = (await users.GetRolesAsync(user)).Where(name => PaperRoles.Contains(name, StringComparer.Ordinal)
            && !string.Equals(name, roleName, StringComparison.Ordinal)).ToArray();
        if (previousRoles.Length != 0 && !(await users.RemoveFromRolesAsync(user, previousRoles)).Succeeded)
            return Results.Conflict();
        if (!await users.IsInRoleAsync(user, roleName) && !(await users.AddToRoleAsync(user, roleName)).Succeeded)
            return Results.Conflict();
        await db.AccountEntitlements.Where(row => row.UserId == userId && row.AccountId == id
            && row.Permission != AccountAccess.View && row.EffectiveFrom < now
            && (row.EffectiveTo == null || row.EffectiveTo > now))
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.EffectiveTo, (DateTimeOffset?)now), ct);
        db.AccountEntitlements.Add(new AccountEntitlement(Guid.NewGuid(), userId, id, requested.Value, now));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static bool TrySubject(HttpContext http, out Guid id) =>
        Guid.TryParse(http.User.FindFirst(PlatformClaims.Subject)?.Value, out id) && id != Guid.Empty;

    private static Task<int> LockUserAsync(PlatformDbContext db, Guid id, CancellationToken ct)
    {
        var key = $"paper-profile:{id:D}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    private static Task<bool> IsRequestCreatedAsync(PlatformDbContext db, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT user_id AS "Value" FROM iam.request_created_users WHERE user_id = {id}
            """).AnyAsync(ct);

    private static IResult Denied() => Results.StatusCode(StatusCodes.Status403Forbidden);
    internal sealed record ProfileChange(string? AccountType, Guid? RequestId);
    internal sealed record PendingChange(Guid Id, Guid UserId, string AccountType, DateTimeOffset CreatedAt);
}
