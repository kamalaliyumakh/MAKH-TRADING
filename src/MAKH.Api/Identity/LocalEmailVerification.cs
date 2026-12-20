using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class LocalEmailVerification(
    PlatformDbContext database,
    UserManager<LocalIdentityUser> users,
    LocalOtpService otp,
    IdentityMessageDelivery delivery,
    ProvisionalTradingAccess provisional,
    IConfiguration configuration)
{
    public async Task<Guid?> SendAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await FindPendingUserAsync(userId, cancellationToken);
        if (user?.Email is not { Length: > 0 } recipient) return null;

        var challenge = await otp.IssueAsync(user.Id, LocalOtpPurpose.VerifyEmail, cancellationToken);
        await delivery.SendEmailAsync(recipient, "Verify your MAKH Trading email",
            $"Your MAKH Trading verification code is {challenge.Code}. It expires in five minutes.",
            cancellationToken);
        return challenge.ChallengeId;
    }

    public async Task<bool> ConfirmAsync(
        Guid userId, Guid challengeId, string code, CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var user = await FindPendingUserAsync(userId, cancellationToken);
        if (user is null) return false;

        if (!await otp.VerifyAsync(challengeId, user.Id, LocalOtpPurpose.VerifyEmail, code, cancellationToken))
        {
            // A failed guess must still increment the attempt counter.
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        // The code has already been validated against this user and purpose.
        var confirmationToken = await users.GenerateEmailConfirmationTokenAsync(user);
        var result = await users.ConfirmEmailAsync(user, confirmationToken);
        if (!result.Succeeded) return false;
        if (configuration.GetValue<bool>("AccessRequests:Enabled")
            && configuration.GetValue<bool>("AccessRequests:AutoReadOnlyEnabled")
            && user.NormalizedEmail is { } normalized)
            await provisional.GrantIfEligibleAsync(user.Id, normalized, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task<LocalIdentityUser?> FindPendingUserAsync(Guid userId, CancellationToken cancellationToken) =>
        (from user in database.Users
         join platformUser in database.PlatformUsers on user.Id equals platformUser.Id
         where user.Id == userId && !user.EmailConfirmed && platformUser.DisabledAt == null
         select user).SingleOrDefaultAsync(cancellationToken);
}
