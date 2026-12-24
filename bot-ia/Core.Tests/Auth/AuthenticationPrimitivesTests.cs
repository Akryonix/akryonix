using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Tests.Auth;

public class AuthenticationPrimitivesTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("corta")]
    [InlineData("exactamente-14")]
    public void Validate_PasswordShorterThan15_Throws(string? password)
    {
        Assert.False(PasswordPolicy.IsAcceptable(password));
        Assert.Throws<AuthValidationException>(() => PasswordPolicy.Validate(password));
    }

    [Fact]
    public void Validate_Exactly15CharactersWithoutCompositionRules_IsAccepted()
    {
        PasswordPolicy.Validate(new string('a', PasswordPolicy.MinLength));
        PasswordPolicy.Validate(new string('1', PasswordPolicy.MaxLength));
        Assert.Throws<AuthValidationException>(() => PasswordPolicy.Validate(new string('a', PasswordPolicy.MaxLength + 1)));
    }

    [Fact]
    public void Validate_ErrorMessage_NeverEchoesThePassword()
    {
        var exception = Assert.Throws<AuthValidationException>(() => PasswordPolicy.Validate("secreto-corto"));

        Assert.DoesNotContain("secreto-corto", exception.Message);
    }

    [Fact]
    public void Generate_ProducesDistinctUrlSafeTokensWhoseHashIsSha256Hex()
    {
        var first = OpaqueToken.Generate();
        var second = OpaqueToken.Generate();

        Assert.NotEqual(first.Reveal(), second.Reveal());
        Assert.Equal(43, first.Reveal().Length);
        Assert.Matches("^[A-Za-z0-9_-]+$", first.Reveal());
        Assert.Matches("^[0-9a-f]{64}$", first.Hash);
        Assert.NotEqual(first.Reveal(), first.Hash);
        Assert.Equal(first.Hash, OpaqueToken.TryHash(first.Reveal()));
        Assert.DoesNotContain(first.Reveal(), first.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("demasiado-corto")]
    [InlineData("contiene espacios y caracteres inválidos 123456789012345678901234567890")]
    public void TryHash_ImpossibleFormats_ReturnsNull(string? received)
    {
        Assert.Null(OpaqueToken.TryHash(received));
    }

    [Theory]
    [InlineData("Tienda de Ana", "ab12cd34", "tienda-de-ana-ab12cd34")]
    [InlineData("  Café   Ñandú!! ", "ab12cd34", "cafe-nandu-ab12cd34")]
    [InlineData("¡¡¡", "ab12cd34", "negocio-ab12cd34")]
    public void Create_NormalizesTheNameAndAddsTheRandomSuffix(string name, string suffix, string expected)
    {
        Assert.Equal(expected, BusinessSlug.Create(name, suffix));
    }

    [Fact]
    public void Create_LongNames_StayWithinTheSlugLimit()
    {
        var slug = BusinessSlug.Create(new string('a', 400), "ab12cd34");

        Assert.True(slug.Length <= 120);
        // El resultado siempre es aceptado por el modelo de aprovisionamiento.
        _ = BusinessProvisioningRequest.Create(
            EmailAddress.Parse("a@example.com"), null, null, "Ana", null, null, "Negocio", slug, Guid.NewGuid(),
            ProvisionedSubscriptionStatus.Active, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1));
    }

    [Fact]
    public void AuthEmailMessage_ToString_DoesNotLeakTheToken()
    {
        var message = new AuthEmailMessage(
            EmailAddress.Parse("a@example.com"), AccountTokenPurpose.ResetPassword, "token-secreto", DateTimeOffset.UnixEpoch);

        Assert.DoesNotContain("token-secreto", message.ToString());
        Assert.DoesNotContain("token-secreto", new RegistrationRequest("a@example.com", "clave-secreta-larga", "A", "B", null, null).ToString());
    }
}
