using System.ComponentModel.DataAnnotations;

namespace LibraryReference.Api.Security;

/// <summary>
/// Strongly typed JWT settings bound from the "Jwt" configuration section and validated at startup.
/// The signing key has no default: supply it via User Secrets, an Aspire secret parameter, or the environment.
/// </summary>
public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    // HS256 needs at least 256 bits of key material.
    public const int MinSigningKeyLength = 32;

    [Required(ErrorMessage = "JWT signing key has not been configured (Jwt:SigningKey).")]
    [MinLength(MinSigningKeyLength, ErrorMessage = "Jwt:SigningKey must be at least 32 characters long.")]
    public string SigningKey { get; init; } = string.Empty;

    [Required]
    public string Issuer { get; init; } = "LibraryReference.Api";

    [Required]
    public string Audience { get; init; } = "LibraryReference.Web";
}
