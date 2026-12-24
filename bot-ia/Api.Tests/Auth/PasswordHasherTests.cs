using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Core.Auth;
using Microsoft.Extensions.Configuration;

namespace Akryonix.BotIa.Api.Tests;

public class PasswordHasherTests
{
    private static IdentityAccountPasswordHasher NewHasher(Dictionary<string, string?>? values = null) =>
        new(new AuthSettings(new ConfigurationBuilder().AddInMemoryCollection(values ?? []).Build()));

    private const string Password = "una-contraseña-larga-de-prueba";

    [Fact]
    public async Task Hash_ProducesSaltedOpaqueV3HashesThatVerify()
    {
        using var hasher = NewHasher();

        var first = await hasher.HashAsync(Password, default);
        var second = await hasher.HashAsync(Password, default);

        Assert.NotEqual(first.Reveal(), second.Reveal());
        Assert.DoesNotContain(Password, first.Reveal());
        Assert.Equal(0x01, Convert.FromBase64String(first.Reveal())[0]);
        Assert.True(await hasher.VerifyAsync(first, Password, default));
        Assert.True(await hasher.VerifyAsync(second, Password, default));
        Assert.False(await hasher.VerifyAsync(first, Password + "x", default));
        Assert.False(await hasher.VerifyAsync(first, string.Empty, default));
        Assert.Equal("[credencial oculta]", first.ToString());
    }

    [Fact]
    public async Task Hash_UsesAtLeastTheConfiguredWorkFactor()
    {
        using var hasher = NewHasher(new() { ["Auth:Password:Iterations"] = "150000" });
        var hash = Convert.FromBase64String((await hasher.HashAsync(Password, default)).Reveal());

        // Formato V3: versión (1) + PRF (4) + iteraciones (4, big endian) + longitud de sal (4).
        var iterations = (hash[5] << 24) | (hash[6] << 16) | (hash[7] << 8) | hash[8];
        Assert.Equal(150_000, iterations);

        using var weak = NewHasher(new() { ["Auth:Password:Iterations"] = "1000" });
        var floor = Convert.FromBase64String((await weak.HashAsync(Password, default)).Reveal());
        Assert.True(((floor[5] << 24) | (floor[6] << 16) | (floor[7] << 8) | floor[8]) >= 100_000);
    }

    [Theory]
    [InlineData("texto-plano-no-es-un-hash")]
    [InlineData("AQAAAAEAACcQAAAAEA==")] // V3 truncado
    [InlineData("AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8gISIjJCUmJygpKissLS4v")] // Versión 0 (formato heredado)
    [InlineData("$2a$10$abcdefghijklmnopqrstuuABCDEFGHIJKLMNOPQRSTUVWXYZ0123")] // bcrypt ajeno
    [InlineData("e10adc3949ba59abbe56e057f20f883e")] // MD5
    public async Task Verify_UnknownOrMalformedHashFormats_FailClosed(string stored)
    {
        using var hasher = NewHasher();

        Assert.False(await hasher.VerifyAsync(PasswordHash.FromOpaque(stored), "123456", default));
        Assert.False(await hasher.VerifyAsync(PasswordHash.FromOpaque(stored), stored, default));
    }

    [Fact]
    public async Task Verify_UnknownAccount_DoesComparableWorkAndFails()
    {
        using var hasher = NewHasher();
        var real = await hasher.HashAsync(Password, default);
        await hasher.VerifyAsync(null, Password, default); // calienta el hash señuelo
        await hasher.VerifyAsync(real, Password, default);

        var unknown = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(await hasher.VerifyAsync(null, Password, default));
        unknown.Stop();
        var known = System.Diagnostics.Stopwatch.StartNew();
        Assert.True(await hasher.VerifyAsync(real, Password, default));
        known.Stop();

        // Mismo orden de magnitud (PBKDF2 domina): descarta un atajo evidente sin ser una prueba frágil de tiempos.
        Assert.True(unknown.Elapsed.TotalMilliseconds > known.Elapsed.TotalMilliseconds * 0.3, $"{unknown.Elapsed} vs {known.Elapsed}");
    }

    [Fact]
    public async Task Passwords_AreNeverTruncated()
    {
        using var hasher = NewHasher();
        var longPassword = new string('x', 255) + "A";
        var hash = await hasher.HashAsync(longPassword, default);

        Assert.True(await hasher.VerifyAsync(hash, longPassword, default));
        Assert.False(await hasher.VerifyAsync(hash, new string('x', 255) + "B", default));
        Assert.False(await hasher.VerifyAsync(hash, new string('x', 255), default));
        // Más de 256 caracteres: no se acepta ni se recorta.
        await Assert.ThrowsAsync<AuthValidationException>(() => hasher.HashAsync(new string('x', 257), default));
    }

    [Theory]
    [InlineData(14, false)]
    [InlineData(15, true)]
    [InlineData(128, true)]
    [InlineData(256, true)]
    [InlineData(257, false)]
    public void PasswordPolicy_EnforcesLengthWithoutCompositionRules(int length, bool accepted)
    {
        var password = new string('a', length); // sin mayúsculas, dígitos ni símbolos

        Assert.Equal(accepted, PasswordPolicy.IsAcceptable(password));
    }

    [Fact]
    public async Task Hasher_BoundsConcurrentOperations()
    {
        using var hasher = NewHasher(new() { ["Auth:Password:MaxConcurrency"] = "1", ["Auth:Password:Iterations"] = "100000" });

        // Con un único cupo las operaciones se serializan pero todas terminan correctamente.
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => hasher.HashAsync(Password, default)));

        Assert.Equal(3, results.Select(r => r.Reveal()).Distinct().Count());
    }
}
