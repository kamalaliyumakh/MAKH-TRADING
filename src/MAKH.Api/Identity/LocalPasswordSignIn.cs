using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class LocalPasswordSignIn(
    PlatformDbContext database,
    UserManager<LocalIdentityUser> users,
    LocalOtpService otp,
    IdentityMessageDelivery delivery,
    LocalAccessTokenIssuer tokens)
{
    public async Task<Guid?> BeginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(email) || email.Trim().Length > 254
            || string.IsNullOrEmpty(password) || password.Length > 128)
        {
            return null;
        }

        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null || !user.EmailConfirmed || user.Email is not { Length: > 0 } recipient
            || !user.LockoutEnabled || await users.IsLockedOutAsync(user)
            || !await database.PlatformUsers.AnyAsync(
                platformUser => platformUser.Id == user.Id && platformUser.DisabledAt == null, cancellationToken))
        {
            return null;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            return null;
        }

        if (!(await users.ResetAccessFailedCountAsync(user)).Succeeded) return null;

        var challenge = await otp.IssueAsync(user.Id, LocalOtpPurpose.SignIn, cancellationToken);
        await delivery.SendEmailAsync(recipient, "Your MAKH Trading sign-in code",
            $"Your MAKH Trading sign-in code is {challenge.Code}. It expires in five minutes.", cancellationToken);
        return challenge.ChallengeId;
    }

    public async Task<string?> CompleteAsync(Guid challengeId, string code, CancellationToken cancellationToken = default)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var user = await (
            from challenge in database.LocalOtpChallenges
            join candidate in database.Users on challenge.UserId equals candidate.Id
            join platformUser in database.PlatformUsers on candidate.Id equals platformUser.Id
            where challenge.Id == challengeId && challenge.Purpose == LocalOtpPurpose.SignIn
                && candidate.EmailConfirmed && candidate.LockoutEnabled && platformUser.DisabledAt == null
            select candidate).SingleOrDefaultAsync(cancellationToken);
        if (user is null || await users.IsLockedOutAsync(user)) return null;

        if (!await otp.VerifyAsync(challengeId, user.Id, LocalOtpPurpose.SignIn, code, cancellationToken))
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var token = tokens.Issue(user.Id);
        await transaction.CommitAsync(cancellationToken);
        return token;
    }
}
