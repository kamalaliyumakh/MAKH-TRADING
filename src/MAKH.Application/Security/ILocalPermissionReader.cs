namespace MAKH.Application.Security;

public interface ILocalPermissionReader
{
    Task<bool> HasPermissionAsync(Guid userId, string permission, CancellationToken cancellationToken = default);
}
