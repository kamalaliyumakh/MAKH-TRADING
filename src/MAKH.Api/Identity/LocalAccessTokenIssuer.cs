using System.Security.Claims;
using MAKH.Application.Security;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace MAKH.Api.Identity;

internal sealed class LocalAccessTokenIssuer(IConfiguration configuration, TimeProvider clock)
{
    internal const string PasswordRevisionClaim = "makh_password_revision";

    internal static string PasswordRevision(string stamp) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(stamp)));

    public string Issue(Guid userId, string securityStamp, bool adminAuthenticatorVerified = false,
        DateTimeOffset? authenticatorVerifiedAt = null)
    {
        if (userId == Guid.Empty) throw new ArgumentException("User ID is required.", nameof(userId));
        var key = Convert.FromBase64String(configuration["LocalIdentity:JwtSigningKey"] ?? string.Empty);
        if (key.Length < 32) throw new InvalidOperationException("A 32-byte local JWT signing key is required.");
        var now = clock.GetUtcNow();
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = Required("LocalIdentity:JwtIssuer"),
            Audience = Required("LocalIdentity:JwtAudience"),
            Subject = new ClaimsIdentity([new Claim(PlatformClaims.Subject, userId.ToString("D"))]),
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N"),
                [PlatformClaims.AuthenticationMethod] = adminAuthenticatorVerified
                    ? new[] { "pwd", "email_otp", "mfa" }
                    : new[] { "pwd", "email_otp" },
                [PlatformClaims.AuthenticationTime] = (authenticatorVerifiedAt ?? now).ToUnixTimeSeconds(),
                [PasswordRevisionClaim] = PasswordRevision(securityStamp),
            },
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(10).UtcDateTime,
            TokenType = "at+jwt",
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256),
        };
        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    private string Required(string name) =>
        configuration[name] is { } value && !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException($"Missing local identity configuration: {name}.");
}
