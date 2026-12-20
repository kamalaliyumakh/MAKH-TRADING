using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class ProvisionalTradingAccess(
    PlatformDbContext db, IDataProtectionProvider protection, TimeProvider clock)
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
        var changed = await db.AccessRequests.Where(row => row.Id == id
            && row.Status == AccessRequestStatus.AwaitingEmailVerification)
            .ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Status, AccessRequestStatus.VerifiedPendingReview)
                .SetProperty(row => row.ApprovalNoticePending, true)
                .SetProperty(row => row.ApprovalNoticeAttempts, 0)
                .SetProperty(row => row.ApprovalNoticeSentAt, (DateTimeOffset?)null)
                .SetProperty(row => row.ApprovalNoticeRetryAt, (DateTimeOffset?)null), ct);
        if (changed != 1) return false;

        var request = await db.AccessRequests.AsNoTracking().SingleAsync(row => row.Id == id, ct);
        var localUser = await db.Users.AsNoTracking().SingleOrDefaultAsync(
            user => user.NormalizedEmail == request.NormalizedEmail && user.EmailConfirmed, ct);
        if (localUser is not null) await GrantIfEligibleAsync(localUser.Id, request.NormalizedEmail, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    public Task<bool> CanEnrollAsync(string normalizedEmail, CancellationToken ct) =>
        db.AccessRequests.AnyAsync(row => row.NormalizedEmail == normalizedEmail
            && (row.Status == AccessRequestStatus.VerifiedPendingReview
                || row.Status == AccessRequestStatus.VerifiedApproved), ct);

    public async Task GrantIfEligibleAsync(Guid userId, string normalizedEmail, CancellationToken ct)
    {
        // Serialize grant creation with a concurrent administrator decision.
        var rows = await db.AccessRequests.FromSql($"""
            SELECT * FROM iam.access_requests WHERE "NormalizedEmail" = {normalizedEmail}
            FOR UPDATE
            """).AsNoTracking().ToListAsync(ct);
        var request = rows.SingleOrDefault();
        if (request?.Status is not (AccessRequestStatus.VerifiedPendingReview or AccessRequestStatus.VerifiedApproved)
            || !await db.PlatformUsers.AnyAsync(row => row.Id == userId && row.DisabledAt == null, ct))
            return;

        var now = clock.GetUtcNow();
        if (await db.AccountEntitlements.AnyAsync(row => row.UserId == userId
                && row.Permission == AccountAccess.View && row.EffectiveFrom <= now
                && (row.EffectiveTo == null || row.EffectiveTo > now), ct)
            || await db.TradingAccounts.AnyAsync(row => row.Id == request.Id, ct)) return;
        var account = new TradingAccount(request.Id, Provider, request.Id.ToString("N"), TradingAccountMode.Paper, now);
        account.ChangeStatus(TradingAccountStatus.Active);
        db.TradingAccounts.Add(account);
        db.AccountEntitlements.Add(new AccountEntitlement(Guid.NewGuid(), userId, account.Id, AccountAccess.View, now));
        await db.SaveChangesAsync(ct);
    }
}
