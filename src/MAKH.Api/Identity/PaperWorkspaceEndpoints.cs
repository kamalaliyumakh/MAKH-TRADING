using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal static class PaperWorkspaceEndpoints
{
    private static readonly RiskLimits Defaults = new(1000, 5000, 25000, 20);

    internal static void MapPaperWorkspace(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("LocalIdentity:SignInEnabled")
            || !app.Configuration.GetValue<bool>("PaperWorkspace:ControlsEnabled")) return;
        var group = app.MapGroup("/api/v1/paper/accounts/{accountId:guid}")
            .RequireAuthorization(policy => policy
                .AddAuthenticationSchemes(LocalJwtAuthenticationHandler.SchemeName)
                .RequireAuthenticatedUser().RequireClaim(PlatformClaims.AccountMode, "paper"))
            .RequireRateLimiting(LocalRegistrationEndpoints.WatchlistPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });
        group.MapGet("/risk-rules", GetLimitsAsync);
        group.MapPut("/risk-rules", SetLimitsAsync);
        group.MapGet("/simulated-orders", ListOrdersAsync);
        group.MapPost("/simulated-orders", PlaceOrderAsync);
        group.MapPost("/simulated-orders/{orderId:guid}/cancel", CancelOrderAsync);
    }

    private static async Task<IResult> GetLimitsAsync(Guid accountId, PlatformDbContext db,
        TimeProvider clock, HttpContext http, CancellationToken ct) =>
        await AuthorizedAsync(accountId, http, db, clock, AccountAccess.ManageRisk, ct) is null
            ? Denied()
            : Results.Ok(await ReadLimitsAsync(db, accountId, ct));

    private static async Task<IResult> SetLimitsAsync(Guid accountId, RiskLimits input,
        PlatformDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (input.MaxQuantity is < 1 or > 10000 || input.MaxOrderNotional is < 1 or > 25000
            || input.MaxOpenNotional < input.MaxOrderNotional || input.MaxOpenNotional > 100000
            || input.MaxOpenOrders is < 1 or > 100 || decimal.Round(input.MaxOrderNotional, 2) != input.MaxOrderNotional
            || decimal.Round(input.MaxOpenNotional, 2) != input.MaxOpenNotional)
            return Results.BadRequest(new { message = "Risk rules are outside the permitted paper-account limits." });
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPaperAccountAsync(db, accountId, ct);
        if (await AuthorizedAsync(accountId, http, db, clock, AccountAccess.ManageRisk, ct) is not { } userId)
            return Denied();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO account.paper_risk_rules
                (account_id, max_quantity, max_order_notional, max_open_notional, max_open_orders, updated_by, updated_at)
            VALUES ({accountId}, {input.MaxQuantity}, {input.MaxOrderNotional}, {input.MaxOpenNotional}, {input.MaxOpenOrders}, {userId}, {clock.GetUtcNow()})
            ON CONFLICT (account_id) DO UPDATE SET
                max_quantity = EXCLUDED.max_quantity, max_order_notional = EXCLUDED.max_order_notional,
                max_open_notional = EXCLUDED.max_open_notional, max_open_orders = EXCLUDED.max_open_orders,
                updated_by = EXCLUDED.updated_by, updated_at = EXCLUDED.updated_at
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Ok(input);
    }

    private static async Task<IResult> ListOrdersAsync(Guid accountId, PlatformDbContext db,
        TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        if (await AuthorizedAsync(accountId, http, db, clock, AccountAccess.Trade, ct) is null)
            return Denied();
        return Results.Ok(await db.Database.SqlQuery<SimulatedOrder>($"""
            SELECT id AS "Id", symbol AS "Symbol", side AS "Side", quantity AS "Quantity",
                limit_price AS "LimitPrice", created_at AS "CreatedAt", canceled_at AS "CanceledAt"
            FROM account.simulated_orders WHERE account_id = {accountId}
            ORDER BY created_at DESC, id LIMIT 100
            """).ToListAsync(ct));
    }

    private static async Task<IResult> PlaceOrderAsync(Guid accountId, OrderInput input,
        PlatformDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        var symbol = PersonalWatchlistEndpoints.NormalizeSymbol(input.Symbol);
        if (input.Id == Guid.Empty || symbol is null || input.Side is not ("Buy" or "Sell")
            || input.Quantity is < 1 or > 10000 || input.LimitPrice is <= 0 or > 25000
            || decimal.Round(input.LimitPrice, 4) != input.LimitPrice)
            return Results.BadRequest(new { message = "Enter a valid simulated limit order." });

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPaperAccountAsync(db, accountId, ct);
        if (await AuthorizedAsync(accountId, http, db, clock, AccountAccess.Trade, ct) is not { } userId)
            return Denied();
        var existing = await db.Database.SqlQuery<SimulatedOrder>($"""
            SELECT id AS "Id", symbol AS "Symbol", side AS "Side", quantity AS "Quantity",
                limit_price AS "LimitPrice", created_at AS "CreatedAt", canceled_at AS "CanceledAt"
            FROM account.simulated_orders WHERE account_id = {accountId} AND id = {input.Id}
            """).SingleOrDefaultAsync(ct);
        if (existing is not null)
            return existing.Symbol == symbol && existing.Side == input.Side && existing.Quantity == input.Quantity
                && existing.LimitPrice == input.LimitPrice ? Results.Ok(existing) : Results.Conflict();

        var limits = await ReadLimitsAsync(db, accountId, ct);
        var usage = await db.Database.SqlQuery<OpenUsage>($"""
            SELECT COUNT(*) AS "Count", COALESCE(SUM(quantity * limit_price), 0) AS "Notional"
            FROM account.simulated_orders WHERE account_id = {accountId} AND canceled_at IS NULL
            """).SingleAsync(ct);
        var notional = input.Quantity * input.LimitPrice;
        if (input.Quantity > limits.MaxQuantity || notional > limits.MaxOrderNotional
            || usage.Count >= limits.MaxOpenOrders || usage.Notional + notional > limits.MaxOpenNotional)
            return Results.Conflict(new { message = "This simulated order exceeds your paper-account risk rules." });

        var now = clock.GetUtcNow();
        await db.Database.ExecuteSqlAsync($"""
            INSERT INTO account.simulated_orders(account_id, id, created_by, symbol, side, quantity, limit_price, created_at)
            VALUES ({accountId}, {input.Id}, {userId}, {symbol}, {input.Side}, {input.Quantity}, {input.LimitPrice}, {now})
            """, ct);
        await tx.CommitAsync(ct);
        return Results.Json(new SimulatedOrder(input.Id, symbol, input.Side, input.Quantity, input.LimitPrice, now, null),
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> CancelOrderAsync(Guid accountId, Guid orderId,
        PlatformDbContext db, TimeProvider clock, HttpContext http, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPaperAccountAsync(db, accountId, ct);
        if (await AuthorizedAsync(accountId, http, db, clock, AccountAccess.Trade, ct) is null)
            return Denied();
        var changed = await db.Database.ExecuteSqlAsync($"""
            UPDATE account.simulated_orders SET canceled_at = COALESCE(canceled_at, {clock.GetUtcNow()})
            WHERE account_id = {accountId} AND id = {orderId}
            """, ct);
        await tx.CommitAsync(ct);
        return changed == 1 ? Results.NoContent() : Results.NotFound();
    }

    private static async Task<RiskLimits> ReadLimitsAsync(PlatformDbContext db, Guid accountId, CancellationToken ct) =>
        await db.Database.SqlQuery<RiskLimits>($"""
            SELECT max_quantity AS "MaxQuantity", max_order_notional AS "MaxOrderNotional",
                max_open_notional AS "MaxOpenNotional", max_open_orders AS "MaxOpenOrders"
            FROM account.paper_risk_rules WHERE account_id = {accountId}
            """).SingleOrDefaultAsync(ct) ?? Defaults;

    private static Task<int> LockPaperAccountAsync(PlatformDbContext db, Guid accountId, CancellationToken ct)
    {
        var key = $"paper-workspace:{accountId:D}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }

    private static Task<Guid?> AuthorizedAsync(Guid id, HttpContext http, PlatformDbContext db,
        TimeProvider clock, AccountAccess permission, CancellationToken ct) =>
        PersonalWatchlistEndpoints.AuthorizedUserAsync(id, http, db, clock, ct, permission);

    private static IResult Denied() => Results.StatusCode(StatusCodes.Status403Forbidden);

    internal sealed record RiskLimits(int MaxQuantity, decimal MaxOrderNotional, decimal MaxOpenNotional, int MaxOpenOrders);
    internal sealed record OrderInput(Guid Id, string? Symbol, string Side, int Quantity, decimal LimitPrice);
    internal sealed record SimulatedOrder(Guid Id, string Symbol, string Side, int Quantity, decimal LimitPrice,
        DateTimeOffset CreatedAt, DateTimeOffset? CanceledAt);
    internal sealed record OpenUsage(long Count, decimal Notional);
}
