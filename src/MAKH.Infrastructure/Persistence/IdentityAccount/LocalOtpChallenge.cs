namespace MAKH.Infrastructure.Persistence.IdentityAccount;

public enum LocalOtpPurpose
{
    VerifyEmail = 1,
    SignIn = 2,
    ResetPassword = 3,
}

public sealed class LocalOtpChallenge
{
    public Guid Id { get; init; }
    public Guid UserId { get; init; }
    public LocalOtpPurpose Purpose { get; init; }
    public required byte[] Digest { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public int Attempts { get; init; }
    public DateTimeOffset? ConsumedAt { get; init; }
}
