using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class ProvisionalTradingAccess(
    PlatformDbContext db, IDataProtectionProvider protection, TimeProvider clock, IConfiguration configuration)
{
    internal const string Provider = "synthetic-access-review";
    private ITimeLimitedDataProtector Tickets =>
        protection.CreateProtector("MAKH.Trading.AccessRequest.EmailVerification.v1").ToTimeLimitedDataProtector();

    public Uri VerificationLink(Guid requestId)
    {
        var ticket = Tickets.Protect(requestId.ToString("D"), TimeSpan.FromHours(24));
        return new Uri($"https://makhtradindemo.makh.ng/portal/access-confirm#ticket={Uri.EscapeDataString(ticket)}");
    }

    public async Task<bool> VerifyAsync(string? ticket, CancellationToken ct)
    {
        if (ticket is not { Length: > 0 and <= 2048 }) return false;
        Guid id;
        try
        {
            if (!Guid.TryParse(Tickets.Unprotect(ticket), out id)) return false;
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var timed = configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled");
        var nextStatus = timed ? AccessRequestStatus.AwaitingAutomaticDecision : AccessRequestStatus.VerifiedPendingReview;
        var changed = await db.AccessRequests.Where(row => row.Id == id
            && row.Status == AccessRequestStatus.AwaitingEmailVerification)
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Status, nextStatus)
                .SetProperty(row => row.ApprovalNoticePending, !timed)
                .SetProperty(row => row.ApprovalNoticeAttempts, 0)
                .SetProperty(row => row.ApprovalNoticeSentAt, (DateTimeOffset?)null)
                .SetProperty(row => row.ApprovalNoticeRetryAt, (DateTimeOffset?)null), ct);
        if (changed != 1) return false;
        if (timed)
        {
            await db.Database.ExecuteSqlAsync($"""
                INSERT INTO iam.access_decision_schedule(request_id, due_at)
                VALUES ({id}, {clock.GetUtcNow().AddMinutes(5)})
                """, ct);
            await transaction.CommitAsync(ct);
            return true;
        }

        var request = await db.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == id, ct);
        var localUser = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            user => user.NormalizedEmail == request.NormalizedEmail && user.EmailConfirmed, ct);
        if (localUser is not null) await GrantIfEligibleAsync(localUser.Id, request.NormalizedEmail, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task<Guid?> EnrollmentRequestAsync(string normalizedEmail, CancellationToken ct)
    {
        var timed = configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled");
        return db.AccessRequests.Where(row => row.NormalizedEmail == normalizedEmail
            && ((!timed
                    && row.Status == AccessRequestStatus.VerifiedPendingReview)
                || row.Status == AccessRequestStatus.VerifiedApproved))
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
    }

    public async Task GrantIfEligibleAsync(Guid userId, string normalizedEmail, CancellationToken ct)
    {
        // Serialize grant creation with a concurrent administrator decision.
        var rows = await db.AccessRequests.FromSql($"""
            SELECT * FROM iam.access_requests WHERE "NormalizedEmail" = {normalizedEmail}
            FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var request = rows.SingleOrDefault();
        if (request?.Status is not (AccessRequestStatus.VerifiedPendingReview or AccessRequestStatus.VerifiedApproved)
            || (configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled")
                && request.Status != AccessRequestStatus.VerifiedApproved)
            || !await db.PlatformUsers.AnyAsync(row => row.Id == userId && row.DisabledAt == null, ct))
            return;

        var now = clock.GetUtcNow();
        var existingAccounts = await db.AccountEntitlements.Where(row => row.UserId == userId
                && row.Permission == AccountAccess.View && row.EffectiveFrom <= now
                && (row.EffectiveTo == null || row.EffectiveTo > now))
            .Select(row => new { row.AccountId, row.Account.Mode, row.Account.Status })
            .Distinct().Take(2).ToListAsync(ct);
        if (existingAccounts.Count > 1 || existingAccounts.Any(row => row.Mode != TradingAccountMode.Paper
            || row.Status != TradingAccountStatus.Active)) return;
        var accountId = existingAccounts.Count == 1 ? existingAccounts[0].AccountId : request.Id;
        if (existingAccounts.Count == 0)
        {
            if (await db.TradingAccounts.AnyAsync(row => row.Id == accountId, ct)) return;
            var account = new TradingAccount(accountId, Provider, request.Id.ToString("N"), TradingAccountMode.Paper, now);
            account.ChangeStatus(TradingAccountStatus.Active);
            db.TradingAccounts.Add(account);
            db.AccountEntitlements.Add(new AccountEntitlement(Guid.NewGuid(), userId, accountId, AccountAccess.View, now));
        }
        if (configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled")
            && RequestedPermission(request.IntendedUse) is { } permission
            && !await db.AccountEntitlements.AnyAsync(row => row.UserId == userId
                && row.AccountId == accountId && row.Permission == permission
                && row.EffectiveFrom <= now && (row.EffectiveTo == null || row.EffectiveTo > now), ct))
            db.AccountEntitlements.Add(new AccountEntitlement(Guid.NewGuid(), userId, accountId, permission, now));
        await db.SaveChangesAsync(ct);
    }

    internal static AccountAccess? RequestedPermission(string intendedUse) => intendedUse switch
    {
        "research" => AccountAccess.ManageWatchlist,
        "paper" => AccountAccess.Trade,
        "risk" => AccountAccess.ManageRisk,
        _ => null,
    };

    internal async Task<string?> FailureReasonAsync(AccessRequestRecord request, LocalIdentityUser? identity,
        DateTimeOffset now, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Name) || request.Country.Length != 2
            || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(request.Email))
            return "Invalid request details.";
        var supported = RequestedPermission(request.IntendedUse) switch
        {
            AccountAccess.ManageWatchlist => configuration.GetValue<bool>("PaperWorkspace:WatchlistsEnabled"),
            AccountAccess.Trade or AccountAccess.ManageRisk => configuration.GetValue<bool>("PaperWorkspace:ControlsEnabled"),
            _ => false,
        };
        if (!supported) return "Requested paper capability is not available.";
        if (identity is null) return null;
        if (!await db.PlatformUsers.AnyAsync(row => row.Id == identity.Id && row.DisabledAt == null, ct))
            return "Existing identity is disabled.";
        var grants = await db.AccountEntitlements.Where(row => row.UserId == identity.Id
            && row.Permission == AccountAccess.View && row.EffectiveFrom <= now
            && (row.EffectiveTo == null || row.EffectiveTo > now))
            .Select(row => new { row.AccountId, row.Account.Mode, row.Account.Status })
            .Distinct().Take(2).ToListAsync(ct);
        return grants.Count > 1 || grants.Any(row => row.Mode != TradingAccountMode.Paper
            || row.Status != TradingAccountStatus.Active) ? "Existing account scope conflicts with this request." : null;
    }
}
