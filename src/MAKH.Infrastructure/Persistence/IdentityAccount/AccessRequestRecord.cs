namespace MAKH.Infrastructure.Persistence.IdentityAccount;

public enum AccessRequestStatus
{
    Pending,
    Approved,
    Declined,
    AwaitingEmailVerification,
    VerifiedPendingReview,
    VerifiedApproved,
    AwaitingAutomaticDecision,
}

public sealed class AccessRequestRecord
{
    public Guid Id { get; init; }
    public required string Name { get; init; }
    public required string Email { get; init; }
    public required string NormalizedEmail { get; init; }
    public required string Country { get; init; }
    public required string IntendedUse { get; init; }
    public string? Experience { get; init; }
    public string? ContactPreference { get; init; }
    public DateTimeOffset SubmittedAt { get; init; }
    public AccessRequestStatus Status { get; init; }
    public Guid? ReviewedBy { get; init; }
    public DateTimeOffset? ReviewedAt { get; init; }
    public bool ApprovalNoticePending { get; init; }
    public int ApprovalNoticeAttempts { get; set; }
    public DateTimeOffset? ApprovalNoticeRetryAt { get; set; }
    public DateTimeOffset? ApprovalNoticeSentAt { get; set; }
}
