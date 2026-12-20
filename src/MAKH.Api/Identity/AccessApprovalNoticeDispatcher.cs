using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed partial class AccessApprovalNoticeDispatcher(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    ILogger<AccessApprovalNoticeDispatcher> logger)
    : BackgroundService
{
    internal const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue<bool>("AccessRequests:Enabled")
            || !configuration.GetValue<bool>("AccessRequests:ApprovalDeliveryEnabled")) return;

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await DispatchOneAsync(stoppingToken);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Do not log connection strings, recipient information or provider payloads.
                DispatchFailed(logger);
            }
        }
    }

    internal async Task DispatchOneAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var now = clock.GetUtcNow();
        var autoAccess = configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled");
        var rows = await db.AccessRequests.FromSql($"""
            SELECT * FROM iam.access_requests
            WHERE ("Status" = {(int)AccessRequestStatus.Approved}
               OR ({autoAccess} AND "Status" IN ({(int)AccessRequestStatus.AwaitingEmailVerification},
                  {(int)AccessRequestStatus.VerifiedPendingReview}, {(int)AccessRequestStatus.VerifiedApproved})))
              AND "ApprovalNoticePending" AND "ApprovalNoticeSentAt" IS NULL
              AND "ApprovalNoticeAttempts" < {MaxAttempts}
              AND ("ApprovalNoticeRetryAt" IS NULL OR "ApprovalNoticeRetryAt" <= {now})
            ORDER BY COALESCE("ApprovalNoticeRetryAt", "ReviewedAt", "SubmittedAt"), "Id"
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        var request = rows.SingleOrDefault();
        if (request is null) return;

        request.ApprovalNoticeAttempts++;
        var mail = scope.ServiceProvider.GetRequiredService<IdentityMessageDelivery>();
        try
        {
            if (request.Status == AccessRequestStatus.AwaitingEmailVerification)
            {
                var provisional = scope.ServiceProvider.GetRequiredService<ProvisionalTradingAccess>();
                await mail.SendEmailAsync(request.Email, "MAKH Trading request received",
                    configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled")
                        ? "We received your access request. Verify this email within 24 hours. We’ll check your requested paper capability five minutes after verification. No live trading or brokerage access is granted."
                        : "We received your access request. Verify this email within 24 hours to unlock read-only paper access. No orders or live trading are enabled.",
                    provisional.VerificationLink(request.Id), cancellationToken);
            }
            else if (request.Status == AccessRequestStatus.VerifiedPendingReview)
            {
                await mail.SendEmailAsync(request.Email, "MAKH Trading access granted — account under review",
                    "Your email is verified and your request is awaiting admin review. Your access is read-only. If you are new, finish Account Setup at https://makhtradindemo.makh.ng/portal/enroll first. No orders or live trading are enabled.",
                    cancellationToken);
            }
            else
            {
                await mail.SendEmailAsync(request.Email, "MAKH Trading access request approved",
                    request.Status == AccessRequestStatus.VerifiedApproved
                        && configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled")
                        ? "Your requested paper-only access is approved. Sign in, or set up your account at https://makhtradindemo.makh.ng/portal/enroll. This does not create a brokerage account or permit real orders."
                        : "Your request for MAKH Trading platform access has been approved. This approval does not enable trading or create a brokerage account.",
                    cancellationToken);
            }
            request.ApprovalNoticeSentAt = clock.GetUtcNow();
            request.ApprovalNoticeRetryAt = null;
            db.Entry(request).Property(row => row.ApprovalNoticePending).CurrentValue = false;
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException
            || error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            request.ApprovalNoticeRetryAt = request.ApprovalNoticeAttempts < MaxAttempts
                ? now.AddMinutes(1 << (request.ApprovalNoticeAttempts - 1))
                : null;
            DispatchFailed(logger);
        }

        await db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    [LoggerMessage(EventId = 3201, Level = LogLevel.Warning, Message = "Trading approval notice was not dispatched.")]
    private static partial void DispatchFailed(ILogger logger);
}
