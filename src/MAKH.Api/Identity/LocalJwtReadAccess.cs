using Microsoft.AspNetCore.Authentication;

namespace MAKH.Api.Identity;

internal sealed class LocalJwtReadAccess
{
    public static void Use(WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<LocalJwtReadAccess>() is null
                || !context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                await next(context);
                return;
            }

            var result = app.Configuration.GetValue<bool>("LocalIdentity:SignInEnabled")
                ? await context.AuthenticateAsync(LocalJwtAuthenticationHandler.SchemeName)
                : AuthenticateResult.NoResult();
            if (!result.Succeeded || result.Principal is null)
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }

            context.User = result.Principal;
            await next(context);
        });
    }
}
