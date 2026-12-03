using MAKH.Application.Security;
using Microsoft.EntityFrameworkCore;

namespace MAKH.Infrastructure.Persistence.IdentityAccount;

public sealed class PostgresLocalPermissionReader(IDbContextFactory<PlatformDbContext> contexts)
    : ILocalPermissionReader
{
    public async Task<bool> HasPermissionAsync(
        Guid userId,
        string permission,
        CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || string.IsNullOrWhiteSpace(permission))
        {
            return false;
        }

        await using var db = await contexts.CreateDbContextAsync(cancellationToken);
        return await (
            from user in db.Users
            join platformUser in db.PlatformUsers on user.Id equals platformUser.Id
            join assignment in db.UserRoles on user.Id equals assignment.UserId
            join grant in db.RoleClaims on assignment.RoleId equals grant.RoleId
            where user.Id == userId && user.EmailConfirmed && platformUser.DisabledAt == null
                && grant.ClaimType == PlatformClaims.Permission && grant.ClaimValue == permission
            select grant.Id
        ).AnyAsync(cancellationToken);
    }
}
