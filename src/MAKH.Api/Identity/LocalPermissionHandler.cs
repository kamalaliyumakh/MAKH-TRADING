using MAKH.Application.Security;
using Microsoft.AspNetCore.Authorization;

namespace MAKH.Api.Identity;

public sealed record LocalPermissionRequirement(string Permission) : IAuthorizationRequirement;

public sealed class LocalPermissionHandler(ILocalPermissionReader permissions)
    : AuthorizationHandler<LocalPermissionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        LocalPermissionRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true
            || !Guid.TryParse(context.User.FindFirst(PlatformClaims.Subject)?.Value, out var userId)
            || userId == Guid.Empty)
        {
            return;
        }

        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted ?? CancellationToken.None;
        if (await permissions.HasPermissionAsync(userId, requirement.Permission, cancellationToken))
        {
            context.Succeed(requirement);
        }
    }
}
