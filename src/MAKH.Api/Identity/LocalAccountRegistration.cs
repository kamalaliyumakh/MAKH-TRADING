using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MAKH.Api.Identity;

internal sealed class LocalAccountRegistration(
    PlatformDbContext database,
    UserManager<LocalIdentityUser> users,
    TimeProvider clock)
{
    public async Task<IdentityResult> RegisterAsync(
        string displayName, string email, string password, CancellationToken cancellationToken = default)
        => await RegisterAsync(displayName, email, password, null, cancellationToken);

    public async Task<IdentityResult> RegisterAsync(
        string displayName, string email, string password, Guid? accessRequestId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Trim().Length > 200
            || string.IsNullOrWhiteSpace(email) || email.Trim().Length > 254
            || string.IsNullOrEmpty(password) || password.Length > 128)
        {
            return IdentityResult.Failed(new IdentityError
            {
                Code = "InvalidRegistration",
                Description = "Enter a valid name, email address and password.",
            });
        }

        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var id = Guid.NewGuid();
        var address = email.Trim();
        database.PlatformUsers.Add(new PlatformUser(id, displayName, clock.GetUtcNow()));
        try
        {
            var result = await users.CreateAsync(new LocalIdentityUser
            {
                Id = id,
                UserName = id.ToString("N"),
                Email = address,
                EmailConfirmed = false,
            }, password);
            if (!result.Succeeded)
            {
                return result;
            }

            if (accessRequestId is { } requestId)
                await database.Database.ExecuteSqlAsync($"""
                    INSERT INTO iam.request_created_users(user_id, request_id) VALUES ({id}, {requestId})
                    """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (DbUpdateException error) when (error.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "EmailIndex" })
        {
            return IdentityResult.Failed(users.ErrorDescriber.DuplicateEmail(address));
        }
    }
}
