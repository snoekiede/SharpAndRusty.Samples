using System.ComponentModel.DataAnnotations;
using System.IdentityModel.Tokens.Jwt;
using LibraryReference.Api.Data.Entities;
using LibraryReference.Api.Security;
using Microsoft.Extensions.Options;
using Moq;

namespace LibraryReference.Api.Tests;

public sealed class JwtTokenServiceTests
{
    private const string ValidKey = "unit-test-signing-key-0123456789-abcdef";

    [Fact]
    public void GenerateToken_UsesConfiguredIssuerAudienceAndClaims()
    {
        var options = new JwtOptions { SigningKey = ValidKey, Issuer = "issuer-x", Audience = "audience-y" };
        var now = new DateTimeOffset(2020, 1, 2, 12, 0, 0, TimeSpan.Zero);
        var clock = new Mock<TimeProvider>();
        clock.Setup(c => c.GetUtcNow()).Returns(now);
        var service = new JwtTokenService(Options.Create(options), clock.Object);
        var user = new User { Id = 7, Email = "a@b.c", FullName = "Ann", Role = UserRole.Reader };

        var token = new JwtSecurityTokenHandler().ReadJwtToken(service.GenerateToken(user));

        Assert.Equal("issuer-x", token.Issuer);
        Assert.Contains("audience-y", token.Audiences);
        Assert.Equal("7", token.Subject);
        Assert.Equal(now.AddHours(12).UtcDateTime, token.ValidTo);
        clock.Verify(c => c.GetUtcNow(), Times.Once);
    }

    [Fact]
    public void Validation_RejectsMissingSigningKey()
    {
        var results = Validate(new JwtOptions());

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(JwtOptions.SigningKey)));
    }

    [Fact]
    public void Validation_RejectsShortSigningKey()
    {
        var results = Validate(new JwtOptions { SigningKey = "too-short" });

        Assert.Contains(results, r => r.MemberNames.Contains(nameof(JwtOptions.SigningKey)));
    }

    [Fact]
    public void Validation_AcceptsValidOptions()
    {
        Assert.Empty(Validate(new JwtOptions { SigningKey = ValidKey }));
    }

    private static List<ValidationResult> Validate(JwtOptions options)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(options, new ValidationContext(options), results, validateAllProperties: true);
        return results;
    }
}
