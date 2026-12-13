using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.Tokens;

namespace Scm4394.ServiceA.Security;

public sealed class JwtRuntimeSettings
{
    public const string DefaultIssuer = "scm-4394-auth";
    public const string DefaultAudience = "scm-4394-api";

    public required string Issuer { get; init; }
    public required string Audience { get; init; }
    public required SymmetricSecurityKey SigningKey { get; init; }
    public required bool UsedEphemeralKey { get; init; }

    public static JwtRuntimeSettings Load(IConfiguration configuration, IHostEnvironment environment)
    {
        var issuer = Environment.GetEnvironmentVariable("JWT_ISSUER")
            ?? configuration["Jwt:Issuer"]
            ?? DefaultIssuer;

        var audience = Environment.GetEnvironmentVariable("JWT_AUDIENCE")
            ?? configuration["Jwt:Audience"]
            ?? DefaultAudience;

        var rawKey = Environment.GetEnvironmentVariable("JWT_SIGNING_KEY")
            ?? configuration["Jwt:SigningKey"];

        byte[] keyBytes;
        bool usedEphemeral;

        if (!string.IsNullOrWhiteSpace(rawKey))
        {
            keyBytes = Encoding.UTF8.GetBytes(rawKey);
            if (keyBytes.Length < 32)
            {
                throw new InvalidOperationException(
                    "JWT_SIGNING_KEY must be at least 32 bytes (256 bits) for HS256.");
            }
            usedEphemeral = false;
        }
        else
        {
            if (environment.IsProduction())
            {
                throw new InvalidOperationException(
                    "JWT_SIGNING_KEY must be set in Production.");
            }

            keyBytes = RandomNumberGenerator.GetBytes(32);
            usedEphemeral = true;
        }


        return new JwtRuntimeSettings
        {
            Issuer = issuer,
            Audience = audience,
            SigningKey = new SymmetricSecurityKey(keyBytes),
            UsedEphemeralKey = usedEphemeral
        };
    }

    public TokenValidationParameters CreateValidationParameters() => new()
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = SigningKey,
        ValidateIssuer = true,
        ValidIssuer = Issuer,
        ValidateAudience = true,
        ValidAudience = Audience,
        ValidateLifetime = true,
        RequireExpirationTime = true,
        RequireSignedTokens = true,
        ClockSkew = TimeSpan.Zero,
        RoleClaimType = "role",
        NameClaimType = "sub"
    };
}
