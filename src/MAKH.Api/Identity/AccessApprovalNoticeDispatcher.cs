using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed partial class AccessApprovalNoticeDispatcher(
    IServiceScopeFactory scopes, IConfiguration configuration, TimeProvider clock,
    ILogger<AccessApprovalNoticeDispatcher> logger)
    : BackgroundService
{
    private const int MaxAttempts = 5;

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
        var rows = await db.AccessRequests.FromSql($"""
            SELECT * FROM iam.access_requests
            WHERE "Status" = {(int)AccessRequestStatus.Approved}
              AND "ApprovalNoticePending" AND "ApprovalNoticeSentAt" IS NULL
              AND "ApprovalNoticeAttempts" < {MaxAttempts}
              AND ("ApprovalNoticeRetryAt" IS NULL OR "ApprovalNoticeRetryAt" <= {now})
            ORDER BY "ReviewedAt", "Id"
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(cancellationToken);
        var request = rows.SingleOrDefault();
        if (request is null) return;

        request.ApprovalNoticeAttempts++;
        var mail = scope.ServiceProvider.GetRequiredService<IdentityMessageDelivery>();
        try
        {
            await mail.SendEmailAsync(request.Email, "MAKH Trading access request approved",
                "Your request for MAKH Trading platform access has been approved. This approval does not enable trading or create a brokerage account.",
                cancellationToken);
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
