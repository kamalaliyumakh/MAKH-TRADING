using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class LocalPasswordRecovery(
    PlatformDbContext database,
    UserManager<LocalIdentityUser> users,
    LocalOtpService otp,
    IdentityMessageDelivery delivery,
    TimeProvider clock)
{
    public async Task<Guid?> BeginAsync(string? email, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 254) return null;
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is not { EmailConfirmed: true, Email.Length: > 0 }
            || !await ActiveAsync(user.Id, cancellationToken)) return null;

        var recent = clock.GetUtcNow().AddMinutes(4);
        if (await database.LocalOtpChallenges.AnyAsync(row => row.UserId == user.Id
            && row.Purpose == LocalOtpPurpose.ResetPassword && row.ExpiresAt > recent,
            cancellationToken)) return null;

        var challenge = await otp.IssueAsync(user.Id, LocalOtpPurpose.ResetPassword, cancellationToken);
        await delivery.SendEmailAsync(user.Email, "Reset your MAKH Trading password",
            $"Your MAKH Trading password reset code is {challenge.Code}. It expires in five minutes.",
            cancellationToken);
        return challenge.ChallengeId;
    }

    public async Task<bool> CompleteAsync(Guid challengeId, string code, string? password,
        CancellationToken cancellationToken)
    {
        if (password is not { Length: > 0 and <= 128 }) return false;
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var user = await (
            from row in database.LocalOtpChallenges
            join identity in database.Users on row.UserId equals identity.Id
            join platform in database.PlatformUsers on identity.Id equals platform.Id
            where row.Id == challengeId && row.Purpose == LocalOtpPurpose.ResetPassword
                && identity.EmailConfirmed && platform.DisabledAt == null
            select identity).SingleOrDefaultAsync(cancellationToken);
        if (user is null) return false;
        if (!await otp.VerifyAsync(challengeId, user.Id, LocalOtpPurpose.ResetPassword, code, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return false;
        }

        var resetToken = await users.GeneratePasswordResetTokenAsync(user);
        if (!(await users.ResetPasswordAsync(user, resetToken, password)).Succeeded) return false;
        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded
            || !(await users.SetLockoutEndDateAsync(user, null)).Succeeded) return false;

        var now = clock.GetUtcNow();
        await database.LocalOtpChallenges.Where(row => row.UserId == user.Id && row.ConsumedAt == null)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.ConsumedAt, now), cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private Task<bool> ActiveAsync(Guid id, CancellationToken cancellationToken) =>
        database.PlatformUsers.AnyAsync(user => user.Id == id && user.DisabledAt == null, cancellationToken);
}
