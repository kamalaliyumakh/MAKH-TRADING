using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed partial class TimedAccessDecisionWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    TimeProvider clock, ILogger<TimedAccessDecisionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("AccessRequests:Enabled")
            || !configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled")
            || !configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled")
            || !configuration.GetValue<bool>("AccessRequests:ApprovalDeliveryEnabled")) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
                var approval = scope.ServiceProvider.GetRequiredService<ProvisionalTradingAccess>();
                var mail = scope.ServiceProvider.GetRequiredService<IdentityMessageDelivery>();
                await DecideAsync(db, approval, stoppingToken);
                await AlertAsync(db, mail, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WorkerFailed(logger);
            }
        }
    }

    private async Task DecideAsync(PlatformDbContext db, ProvisionalTradingAccess access, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var candidates = await db.Database.SqlQuery<Guid>($"""
            SELECT request_id AS "Value" FROM iam.access_decision_schedule
            WHERE decided_at IS NULL AND due_at <= {now}
            ORDER BY due_at, request_id LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        if (candidates.Count == 0) return;
        var id = candidates[0];
        var request = await db.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == id, ct);
        if (request.Status != AccessRequestStatus.AwaitingAutomaticDecision)
        {
            await db.Database.ExecuteSqlAsync($"""
                UPDATE iam.access_decision_schedule SET decided_at = {now} WHERE request_id = {id}
                """, ct);
            await tx.CommitAsync(ct);
            return;
        }

        var identity = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            row => row.NormalizedEmail == request.NormalizedEmail, ct);
        var failure = await access.FailureReasonAsync(request, identity, now, ct);
        var approved = failure is null;
        var status = approved ? AccessRequestStatus.VerifiedApproved : AccessRequestStatus.VerifiedPendingReview;
        await db.AccessRequests.Where(row => row.Id == id && row.Status == AccessRequestStatus.AwaitingAutomaticDecision)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status)
                .SetProperty(row => row.ApprovalNoticePending, approved)
                .SetProperty(row => row.ReviewedAt, approved ? now : (DateTimeOffset?)null), ct);
        if (approved && identity is { EmailConfirmed: true })
            await access.GrantIfEligibleAsync(identity.Id, request.NormalizedEmail, ct);

        DateTimeOffset? alertAt = approved ? null : now;
        await db.Database.ExecuteSqlAsync($"""
            UPDATE iam.access_decision_schedule
            SET decided_at = {now}, failure_reason = {failure}, next_alert_at = {alertAt}
            WHERE request_id = {id}
            """, ct);
        await tx.CommitAsync(ct);
    }

    private async Task AlertAsync(PlatformDbContext db, IdentityMessageDelivery mail, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        var candidates = await db.Database.SqlQuery<Guid>($"""
            SELECT s.request_id AS "Value" FROM iam.access_decision_schedule s
            JOIN iam.access_requests r ON r."Id" = s.request_id
            WHERE r."Status" = {(int)AccessRequestStatus.VerifiedPendingReview} AND s.next_alert_at <= {now}
            ORDER BY s.next_alert_at, s.request_id LIMIT 1 FOR UPDATE OF s, r SKIP LOCKED
            """).ToListAsync(ct);
        if (candidates.Count == 0) return;
        var id = candidates[0];
        var recipients = await (from user in db.Users
            join platform in db.PlatformUsers on user.Id equals platform.Id
            join assignment in db.UserRoles on user.Id equals assignment.UserId
            join claim in db.RoleClaims on assignment.RoleId equals claim.RoleId
            where user.EmailConfirmed && user.Email != null && platform.DisabledAt == null
                && (user.LockoutEnd == null || user.LockoutEnd <= now)
                && claim.ClaimType == PlatformClaims.Permission
                && claim.ClaimValue == AuthorizationPolicies.AdministrationAccess
            select user.Email!).Distinct().ToListAsync(ct);
        foreach (var recipient in recipients)
        {
            try
            {
                await mail.SendEmailAsync(recipient, "MAKH Trading access request needs review",
                    $"An access request needs administrator review. Reference: {id:D}. Sign in to the admin portal to review it.",
                    ct);
            }
            catch (HttpRequestException)
            {
                WorkerFailed(logger);
            }
        }
        var next = now.AddHours(1);
        await db.Database.ExecuteSqlAsync($"""
            UPDATE iam.access_decision_schedule SET next_alert_at = {next} WHERE request_id = {id}
            """, ct);
        await tx.CommitAsync(ct);
    }

    [LoggerMessage(EventId = 3202, Level = LogLevel.Warning, Message = "Trading timed access processing or notification failed.")]
    private static partial void WorkerFailed(ILogger logger);
}
