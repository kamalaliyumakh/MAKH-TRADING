using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MAKH.Api.Identity;

internal static class AccessRequestEndpoints
{
    public static void MapAccessRequests(this WebApplication app)
    {
        if (!app.Configuration.GetValue<bool>("AccessRequests:Enabled")) return;

        app.MapPost("/api/v1/access-requests", SubmitAsync).AllowAnonymous()
            .RequireRateLimiting(LocalRegistrationEndpoints.Policy);
        if (app.Configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled"))
            app.MapPost("/api/v1/access-requests/verify", async (Verification input, ProvisionalTradingAccess access,
                HttpContext context, CancellationToken ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await access.VerifyAsync(input.Ticket, ct) ? Results.NoContent() : Results.BadRequest();
            }).AllowAnonymous().RequireRateLimiting(LocalRegistrationEndpoints.Policy);
        var review = app.MapGroup("/api/v1/administration/access-requests")
            .RequireAuthorization(AuthorizationPolicies.AdministrationAccess);
        if (LocalAdminMfaEndpoints.Enabled(app.Configuration)) review.WithMetadata(new LocalJwtReadAccess());
        review.MapGet("/permission", (HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        });
        review.MapGet("/", ListAsync);
        review.MapPost("/{id:guid}/decision", DecideAsync)
            .RequireAuthorization(AuthorizationPolicies.AccessRequestApproval);
    }

    private static async Task<IResult> SubmitAsync(Submission input, PlatformDbContext database, IConfiguration configuration,
        TimeProvider clock, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var autoAccess = configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled");
        if (autoAccess && !configuration.GetValue<bool>("AccessRequests:ApprovalDeliveryEnabled"))
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (!string.IsNullOrWhiteSpace(input.Website)) return Results.Accepted();
        var name = input.Name?.Trim();
        var email = input.Email?.Trim();
        var country = input.Country?.Trim().ToUpperInvariant();
        if (name is not { Length: > 0 and <= 100 } || email is not { Length: > 0 and <= 254 }
            || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email)
            || country is not { Length: 2 } || !country.All(char.IsAsciiLetterUpper)
            || input.IntendedUse is not ("research" or "paper" or "risk")
            || input.Experience is not (null or "" or "new" or "developing" or "experienced")
            || input.ContactPreference is not (null or "" or "email" or "plain-text") || !input.Consent)
        {
            return Results.BadRequest(new { message = "Check the required fields and confirm consent." });
        }

        database.AccessRequests.Add(new AccessRequestRecord
        {
            Id = Guid.NewGuid(), Name = name, Email = email, NormalizedEmail = email.ToUpperInvariant(),
            Country = country, IntendedUse = input.IntendedUse, Experience = input.Experience,
            ContactPreference = input.ContactPreference, SubmittedAt = clock.GetUtcNow(),
            Status = autoAccess ? AccessRequestStatus.AwaitingEmailVerification : AccessRequestStatus.Pending,
            ApprovalNoticePending = autoAccess,
        });
        try
        {
            await database.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "ux_access_requests_email" })
        {
            // Do not disclose whether the email already submitted a request.
        }
        return Results.Accepted();
    }

    private static async Task<IResult> ListAsync(AccessRequestStatus? status, int? offset,
        PlatformDbContext database, IConfiguration configuration, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        var state = status ?? AccessRequestStatus.Pending;
        var timed = configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled");
        if (!Enum.IsDefined(state) || offset is < 0 or > 10_000) return Results.BadRequest();
        var rows = await database.AccessRequests.AsNoTracking().Where(row => (row.Status == state
                    && (!timed || state != AccessRequestStatus.Pending))
                || (state == AccessRequestStatus.Pending && row.Status == AccessRequestStatus.VerifiedPendingReview
                    && (timed || row.ApprovalNoticeSentAt != null || row.ApprovalNoticeAttempts >= AccessApprovalNoticeDispatcher.MaxAttempts))
                || (state == AccessRequestStatus.Approved && row.Status == AccessRequestStatus.VerifiedApproved))
            .OrderBy(row => row.SubmittedAt).ThenBy(row => row.Id).Skip(offset ?? 0).Take(50)
            .Select(row => new { row.Id, row.Name, row.Email, row.Country, row.IntendedUse,
                row.Experience, row.ContactPreference, row.SubmittedAt, Status = state.ToString(),
                EmailVerified = row.Status == AccessRequestStatus.VerifiedPendingReview
                    || row.Status == AccessRequestStatus.VerifiedApproved,
                row.ReviewedAt, row.ReviewedBy, row.ApprovalNoticePending,
                row.ApprovalNoticeAttempts, row.ApprovalNoticeSentAt })
            .ToListAsync(cancellationToken);
        return Results.Ok(rows);
    }

    private static async Task<IResult> DecideAsync(Guid id, Decision input, PlatformDbContext database,
        TimeProvider clock, IConfiguration configuration, ProvisionalTradingAccess access,
        IAntiforgery antiforgery, HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!LocalAdminMfaEndpoints.IsBearerAdmin(context)
            && !await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
        if (!Guid.TryParse(context.User.FindFirst(PlatformClaims.Subject)?.Value, out var reviewer)
            || reviewer == Guid.Empty) return Results.Forbid();
        if (input.Status is not ("Approved" or "Declined")) return Results.BadRequest();

        var approved = input.Status == "Approved";
        var timed = configuration.GetValue<bool>("AccessRequests:TimedApprovalEnabled");
        var status = approved ? AccessRequestStatus.Approved : AccessRequestStatus.Declined;
        var reviewedAt = clock.GetUtcNow();
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        LocalIdentityUser? existingUser = null;
        if (timed && approved)
        {
            var candidate = await database.AccessRequests.AsNoTracking().SingleOrDefaultAsync(
                row => row.Id == id && row.Status == AccessRequestStatus.VerifiedPendingReview, cancellationToken);
            if (candidate is null) return Results.Conflict();
            existingUser = await database.Users.AsNoTracking().SingleOrDefaultAsync(
                row => row.NormalizedEmail == candidate.NormalizedEmail, cancellationToken);
            if (await access.FailureReasonAsync(candidate, existingUser, reviewedAt, cancellationToken) is { } failure)
                return Results.Conflict(new { message = failure });
        }
        var changed = await database.AccessRequests
            .Where(row => row.Id == id && (row.Status == AccessRequestStatus.Pending
                || (row.Status == AccessRequestStatus.VerifiedPendingReview
                    && (timed || row.ApprovalNoticeSentAt != null || row.ApprovalNoticeAttempts >= AccessApprovalNoticeDispatcher.MaxAttempts))))
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, row =>
                    approved && row.Status == AccessRequestStatus.VerifiedPendingReview
                        ? AccessRequestStatus.VerifiedApproved : status)
                .SetProperty(row => row.ReviewedAt, reviewedAt)
                .SetProperty(row => row.ReviewedBy, reviewer)
                .SetProperty(row => row.ApprovalNoticePending, approved)
                .SetProperty(row => row.ApprovalNoticeAttempts, 0)
                .SetProperty(row => row.ApprovalNoticeSentAt, (DateTimeOffset?)null)
                .SetProperty(row => row.ApprovalNoticeRetryAt, (DateTimeOffset?)null), cancellationToken);
        if (changed != 1) return Results.Conflict();
        if (timed && approved && existingUser is { EmailConfirmed: true, NormalizedEmail: { } email })
            await access.GrantIfEligibleAsync(existingUser.Id, email, cancellationToken);
        if (!approved)
        {
            var account = await database.TradingAccounts.SingleOrDefaultAsync(
                row => row.Id == id && row.Provider == ProvisionalTradingAccess.Provider, cancellationToken);
            if (account is not null)
            {
                account.ChangeStatus(TradingAccountStatus.Suspended);
                await database.SaveChangesAsync(cancellationToken);
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return Results.NoContent();
    }

    internal sealed record Submission(string? Name, string? Email, string? Country, string? IntendedUse,
        string? Experience, string? ContactPreference, bool Consent, string? Website);
    internal sealed record Decision(string Status);
    internal sealed record Verification(string? Ticket);
}
