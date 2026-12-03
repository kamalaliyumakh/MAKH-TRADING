using System.Security.Cryptography;
using System.Text;
using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Api.Identity;

internal sealed class LocalOtpService(PlatformDbContext database, IConfiguration configuration, TimeProvider clock)
{
    private const int MaxAttempts = 5;

    public async Task<(Guid ChallengeId, string Code)> IssueAsync(
        Guid userId, LocalOtpPurpose purpose, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty) throw new ArgumentException("User ID is required.", nameof(userId));
        if (!Enum.IsDefined(purpose)) throw new ArgumentOutOfRangeException(nameof(purpose));

        var code = OneTimeCodeGenerator.Generate();
        var id = Guid.NewGuid();
        database.LocalOtpChallenges.Add(new LocalOtpChallenge
        {
            Id = id,
            UserId = userId,
            Purpose = purpose,
            Digest = Digest(id, code),
            ExpiresAt = clock.GetUtcNow().AddMinutes(5),
        });
        await database.SaveChangesAsync(cancellationToken);
        return (id, code);
    }

    public async Task<bool> VerifyAsync(Guid challengeId, Guid userId, LocalOtpPurpose purpose,
        string code, CancellationToken cancellationToken = default)
    {
        var now = clock.GetUtcNow();
        var eligible = database.LocalOtpChallenges.Where(row => row.Id == challengeId
            && row.UserId == userId && row.Purpose == purpose && row.ConsumedAt == null
            && row.ExpiresAt > now && row.Attempts < MaxAttempts);
        var stored = await eligible.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        if (stored is null) return false;

        var matches = code is { Length: 6 } && code.All(char.IsAsciiDigit)
            && CryptographicOperations.FixedTimeEquals(stored.Digest, Digest(challengeId, code));
        if (!matches)
        {
            await eligible.ExecuteUpdateAsync(update => update
                .SetProperty(row => row.Attempts, row => row.Attempts + 1), cancellationToken);
            return false;
        }

        var consumedAt = clock.GetUtcNow();
        return await eligible.Where(row => row.ExpiresAt > consumedAt).ExecuteUpdateAsync(update => update
            .SetProperty(row => row.ConsumedAt, consumedAt), cancellationToken) == 1;
    }

    private byte[] Digest(Guid id, string code)
    {
        var key = Convert.FromBase64String(configuration["Identity:OtpHmacKey"] ?? string.Empty);
        try
        {
            if (key.Length < 32) throw new InvalidOperationException("A 32-byte OTP signing key is required.");
            return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"{id:N}:{code}"));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
