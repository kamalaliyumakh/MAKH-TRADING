using System.Text.Encodings.Web;
using MAKH.Application.Security;
using MAKH.Infrastructure.Persistence;
using MAKH.Infrastructure.Persistence.IdentityAccount;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace MAKH.Api.Identity;

internal sealed class LocalJwtAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IConfiguration configuration,
    PlatformDbContext database,
    TimeProvider clock) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "TradingLocalJwt";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var header = Request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return AuthenticateResult.NoResult();
        var token = header["Bearer ".Length..].Trim();
        var issuer = configuration["LocalIdentity:JwtIssuer"];
        var audience = configuration["LocalIdentity:JwtAudience"];
        if (token.Length is 0 or > 4096 || string.IsNullOrWhiteSpace(issuer) || string.IsNullOrWhiteSpace(audience))
            return AuthenticateResult.Fail("Local access token was not accepted.");

        byte[] key;
        try
        {
            key = Convert.FromBase64String(configuration["LocalIdentity:JwtSigningKey"] ?? string.Empty);
        }
        catch (FormatException)
        {
            return AuthenticateResult.Fail("Local access token validation is unavailable.");
        }
        if (key.Length < 32) return AuthenticateResult.Fail("Local access token validation is unavailable.");

        var result = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = issuer,
            ValidAudience = audience,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidTypes = ["at+jwt"],
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            IssuerSigningKey = new SymmetricSecurityKey(key),
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(15),
            AuthenticationType = SchemeName,
        });
        if (!result.IsValid || result.ClaimsIdentity is not { } identity
            || !Guid.TryParse(identity.FindFirst(PlatformClaims.Subject)?.Value, out var userId)
            || userId == Guid.Empty)
            return AuthenticateResult.Fail("Local access token was not accepted.");

        var stamp = await (
            from user in database.Users
            join platformUser in database.PlatformUsers on user.Id equals platformUser.Id
            where user.Id == userId && user.EmailConfirmed && platformUser.DisabledAt == null
            select user.SecurityStamp).SingleOrDefaultAsync(Context.RequestAborted);
        if (string.IsNullOrEmpty(stamp) || !string.Equals(
            identity.FindFirst(LocalAccessTokenIssuer.PasswordRevisionClaim)?.Value,
            LocalAccessTokenIssuer.PasswordRevision(stamp), StringComparison.Ordinal))
            return AuthenticateResult.Fail("Local access token was not accepted.");

        var now = clock.GetUtcNow();
        var accounts = await (
            from grant in database.AccountEntitlements
            join account in database.TradingAccounts on grant.AccountId equals account.Id
            where grant.UserId == userId && grant.Permission == AccountAccess.View
                && grant.EffectiveFrom <= now && (grant.EffectiveTo == null || grant.EffectiveTo > now)
                && !grant.AllowsLiveTrading && account.Mode == TradingAccountMode.Paper
                && account.Status == TradingAccountStatus.Active
            select account.Id).Distinct().Take(2).ToArrayAsync(Context.RequestAborted);

        var localIdentity = new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim(PlatformClaims.Subject, userId.ToString("D")),
             new System.Security.Claims.Claim(LocalAccessTokenIssuer.PasswordRevisionClaim,
                 LocalAccessTokenIssuer.PasswordRevision(stamp))], SchemeName);
        if (configuration.GetValue<bool>("LocalIdentity:AdminMfaEnabled")
            && identity.HasClaim(PlatformClaims.AuthenticationMethod, "mfa")
            && identity.FindFirst(PlatformClaims.AuthenticationTime) is { } authenticatedAt)
        {
            localIdentity.AddClaim(new System.Security.Claims.Claim(PlatformClaims.AuthenticationMethod, "mfa"));
            localIdentity.AddClaim(authenticatedAt);
        }
        if (accounts.Length == 1)
        {
            localIdentity.AddClaim(new System.Security.Claims.Claim(PlatformClaims.AccountId, accounts[0].ToString("D")));
            localIdentity.AddClaim(new System.Security.Claims.Claim(PlatformClaims.AccountMode, "paper"));
        }
        var principal = new System.Security.Claims.ClaimsPrincipal(localIdentity);
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }
}
