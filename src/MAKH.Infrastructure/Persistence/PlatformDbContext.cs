using MAKH.Infrastructure.Persistence.Evidence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using MAKH.Infrastructure.Persistence.Scanner;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Infrastructure.Persistence;

public sealed class PlatformDbContext(DbContextOptions<PlatformDbContext> options)
    : IdentityDbContext<LocalIdentityUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<PlatformUser> PlatformUsers => Set<PlatformUser>();
    public DbSet<LocalOtpChallenge> LocalOtpChallenges => Set<LocalOtpChallenge>();
    public DbSet<AccessRequestRecord> AccessRequests => Set<AccessRequestRecord>();

    public DbSet<ExternalIdentity> ExternalIdentities => Set<ExternalIdentity>();

    public DbSet<TradingAccount> TradingAccounts => Set<TradingAccount>();

    public DbSet<AccountEntitlement> AccountEntitlements => Set<AccountEntitlement>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<ScannerRunRecord> ScannerRuns => Set<ScannerRunRecord>();

    public DbSet<ScannerAccountStreamRecord> ScannerAccountStreams => Set<ScannerAccountStreamRecord>();

    public DbSet<ScannerCandidateRecord> ScannerCandidates => Set<ScannerCandidateRecord>();

    public DbSet<OutboxMessageRecord> OutboxMessages => Set<OutboxMessageRecord>();

    public DbSet<EvidenceDocumentRecord> EvidenceDocuments => Set<EvidenceDocumentRecord>();

    public DbSet<EvidenceOutboxMessageRecord> EvidenceOutboxMessages => Set<EvidenceOutboxMessageRecord>();

    public DbSet<EvidenceSourceSnapshotRecord> EvidenceSourceSnapshots => Set<EvidenceSourceSnapshotRecord>();

    public DbSet<EvidenceSnapshotRecord> EvidenceSnapshots => Set<EvidenceSnapshotRecord>();

    public DbSet<SocialAttentionAggregateRecord> SocialAttentionAggregates => Set<SocialAttentionAggregateRecord>();

    public DbSet<SocialRetentionDeletionAuditRecord> SocialRetentionDeletionAudits =>
        Set<SocialRetentionDeletionAuditRecord>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.OnModelCreating(builder);
        builder.HasDefaultSchema(DatabaseSchemas.Platform);
        builder.ApplyConfigurationsFromAssembly(typeof(PlatformDbContext).Assembly);
        builder.Entity<LocalIdentityUser>(user =>
        {
            user.ToTable("local_users", DatabaseSchemas.IdentityAndAccess);
            user.HasIndex(identity => identity.NormalizedEmail).IsUnique();
            user.HasOne<PlatformUser>().WithOne()
                .HasForeignKey<LocalIdentityUser>(identity => identity.Id)
                .OnDelete(DeleteBehavior.Restrict);
        });
        builder.Entity<IdentityRole<Guid>>().ToTable("local_roles", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<IdentityUserRole<Guid>>().ToTable("local_user_roles", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("local_user_claims", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("local_role_claims", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<IdentityUserLogin<Guid>>().ToTable("local_user_logins", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<IdentityUserToken<Guid>>().ToTable("local_user_tokens", DatabaseSchemas.IdentityAndAccess);
        builder.Entity<AccessRequestRecord>(request =>
        {
            request.ToTable("access_requests", DatabaseSchemas.IdentityAndAccess);
            request.Property(row => row.Name).HasMaxLength(100);
            request.Property(row => row.Email).HasMaxLength(254);
            request.Property(row => row.NormalizedEmail).HasMaxLength(254);
            request.Property(row => row.Country).HasMaxLength(2);
            request.Property(row => row.IntendedUse).HasMaxLength(20);
            request.Property(row => row.Experience).HasMaxLength(20);
            request.Property(row => row.ContactPreference).HasMaxLength(20);
            request.HasIndex(row => row.NormalizedEmail).IsUnique().HasDatabaseName("ux_access_requests_email");
            request.HasIndex(row => new { row.Status, row.SubmittedAt, row.Id });
        });
        builder.Entity<LocalOtpChallenge>(challenge =>
        {
            challenge.ToTable("local_otp_challenges", DatabaseSchemas.IdentityAndAccess);
            challenge.HasOne<LocalIdentityUser>().WithMany().HasForeignKey(row => row.UserId);
            challenge.HasIndex(row => row.ExpiresAt);
        });
    }
}
