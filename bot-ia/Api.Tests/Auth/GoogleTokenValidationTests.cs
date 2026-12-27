using System.Net;
using System.Security.Cryptography;
using System.Text;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Auth.Google;
using Akryonix.BotIa.Core.Auth;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Tests.Auth;

/// <summary>Validador de ID tokens de Google y proveedor de claves, con claves RSA locales y transporte HTTP falso.</summary>
public class GoogleTokenValidationTests
{
    private const string ClientId = "cliente-de-prueba.apps.googleusercontent.com";
    private static readonly RsaSecurityKey SigningKey = new(RSA.Create(2048)) { KeyId = "kid-1" };

    private sealed class FixedKeys(params SecurityKey[] keys) : IGoogleSigningKeyProvider
    {
        public int Refreshes { get; private set; }

        public Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<SecurityKey>>(keys);

        public void RequestRefresh() => Refreshes++;
    }

    private static AuthSettings Settings(bool enabled = true, string? clientId = ClientId) =>
        new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Auth:Google:Enabled"] = enabled ? "true" : "false",
            ["Auth:Google:ClientId"] = clientId,
        }).Build());

    private static string Token(
        Action<Dictionary<string, object>>? claims = null,
        string issuer = "https://accounts.google.com",
        string? audience = ClientId,
        DateTime? expires = null,
        DateTime? issuedAt = null,
        SecurityKey? key = null,
        string algorithm = SecurityAlgorithms.RsaSha256,
        bool signed = true)
    {
        var iat = issuedAt ?? DateTime.UtcNow.AddMinutes(-1);
        var payload = new Dictionary<string, object>
        {
            ["sub"] = "1234567890",
            ["email"] = "Ana@Example.com",
            ["email_verified"] = true,
            ["nonce"] = "nonce-esperado",
            ["azp"] = ClientId,
            ["iat"] = new DateTimeOffset(iat).ToUnixTimeSeconds(),
        };
        claims?.Invoke(payload);
        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = payload,
            NotBefore = null,
            IssuedAt = null,
            Expires = expires ?? iat.AddMinutes(60),
            SigningCredentials = signed ? new SigningCredentials(key ?? SigningKey, algorithm) : null,
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    private static GoogleIdTokenValidator Validator(IGoogleSigningKeyProvider? keys = null, AuthSettings? settings = null) =>
        new(settings ?? Settings(), keys ?? new FixedKeys(SigningKey));

    [Fact]
    public async Task Validate_ValidToken_ReturnsNormalizedClaims()
    {
        var claims = await Validator().ValidateAsync(Token(), default);

        Assert.NotNull(claims);
        Assert.Equal("1234567890", claims.Subject);
        Assert.Equal("ana@example.com", claims.Email.Value);
        Assert.True(claims.EmailVerified);
        Assert.Equal("nonce-esperado", claims.Nonce);
    }

    [Fact]
    public async Task Validate_SingleExactAudienceWithoutAzp_IsAccepted()
    {
        Assert.NotNull(await Validator().ValidateAsync(Token(c => c.Remove("azp")), default));
    }

    [Fact]
    public async Task Validate_ExactAudienceAndMatchingAzp_IsAccepted()
    {
        Assert.NotNull(await Validator().ValidateAsync(Token(audience: ClientId), default));
    }

    [Fact]
    public async Task Validate_BothGoogleIssuerForms_AreAccepted()
    {
        Assert.NotNull(await Validator().ValidateAsync(Token(issuer: "accounts.google.com"), default));
    }

    [Fact]
    public async Task Validate_StringEmailVerifiedTrue_IsAccepted()
    {
        Assert.NotNull(await Validator().ValidateAsync(Token(c => c["email_verified"] = "true"), default));
    }

    public static TheoryData<string, Func<string>> Rejected => new()
    {
        { "firma de otra clave", () => Token(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "kid-1" }) },
        { "emisor incorrecto", () => Token(issuer: "https://evil.example") },
        { "audiencia incorrecta", () => Token(audience: "otro-cliente") },
        { "azp distinto", () => Token(c => c["azp"] = "otro-cliente") },
        { "audiencia con barra final", () => Token(audience: ClientId + "/") },
        { "audiencia con distinta capitalización", () => Token(audience: ClientId.ToUpperInvariant()) },
        { "varias audiencias con la configurada", () => Token(c => c["aud"] = new[] { ClientId, "otro-cliente" }, audience: null) },
        { "varias audiencias, la configurada repetida", () => Token(c => c["aud"] = new[] { ClientId, ClientId }, audience: null) },
        { "azp con barra final", () => Token(c => c["azp"] = ClientId + "/") },
        { "azp vacío", () => Token(c => c["azp"] = "") },
        { "azp numérico", () => Token(c => c["azp"] = 123) },
        { "azp arreglo", () => Token(c => c["azp"] = new[] { ClientId }) },
        { "azp nulo", () => Token(c => c["azp"] = null!) },
        { "vencido", () => Token(issuedAt: DateTime.UtcNow.AddHours(-3), expires: DateTime.UtcNow.AddHours(-2)) },
        { "vida excesiva", () => Token(expires: DateTime.UtcNow.AddHours(5)) },
        { "emitido en el futuro", () => Token(issuedAt: DateTime.UtcNow.AddHours(2), expires: DateTime.UtcNow.AddHours(3)) },
        { "sin sub", () => Token(c => c.Remove("sub")) },
        { "sub vacío", () => Token(c => c["sub"] = "  ") },
        { "sub demasiado largo", () => Token(c => c["sub"] = new string('s', 256)) },
        { "sin correo", () => Token(c => c.Remove("email")) },
        { "correo inválido", () => Token(c => c["email"] = "no-es-correo") },
        { "correo no verificado", () => Token(c => c["email_verified"] = false) },
        { "sin email_verified", () => Token(c => c.Remove("email_verified")) },
        { "email_verified textual falso", () => Token(c => c["email_verified"] = "false") },
        { "sin nonce", () => Token(c => c.Remove("nonce")) },
        { "nonce vacío", () => Token(c => c["nonce"] = "") },
        { "sin iat", () => Token(c => c.Remove("iat")) },
        { "sin firma", () => Token(signed: false) },
        { "HS256 con secreto público", () => Token(key: new SymmetricSecurityKey(Encoding.UTF8.GetBytes(new string('k', 64))) { KeyId = "kid-1" }, algorithm: SecurityAlgorithms.HmacSha256) },
        { "RS512 no permitido", () => Token(algorithm: SecurityAlgorithms.RsaSha512) },
        { "basura", () => "no.es.un-jwt" },
        { "demasiado largo", () => new string('a', GoogleIdTokenValidator.MaxTokenLength + 1) },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public async Task Validate_InvalidToken_ReturnsNull(string reason, Func<string> token)
    {
        Assert.True(reason.Length > 0);

        Assert.Null(await Validator().ValidateAsync(token(), default));
    }

    [Fact]
    public async Task Validate_UnknownKeyId_RefreshesKeysOnceThenRejects()
    {
        var keys = new FixedKeys(new RsaSecurityKey(RSA.Create(2048)) { KeyId = "otro-kid" });

        var claims = await Validator(keys).ValidateAsync(Token(), default);

        Assert.Null(claims);
        Assert.Equal(1, keys.Refreshes);
    }

    [Fact]
    public async Task Validate_DisabledOrWithoutClientId_FailsClosedAsUnavailable()
    {
        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => Validator(settings: Settings(enabled: false)).ValidateAsync(Token(), default));
        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => Validator(settings: Settings(clientId: "")).ValidateAsync(Token(), default));
        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => Validator(settings: Settings(clientId: "con espacio")).ValidateAsync(Token(), default));
    }

    // ---------- Proveedor de claves ----------

    private sealed class FakeGoogleHandler(bool fail = false) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (fail)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
            }

            var json = request.RequestUri!.AbsolutePath.EndsWith("openid-configuration", StringComparison.Ordinal)
                ? """{"issuer":"https://accounts.google.com","jwks_uri":"https://www.example.test/oauth2/v3/certs"}"""
                : JwksJson();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }

        private static string JwksJson()
        {
            var parameters = SigningKey.Rsa!.ExportParameters(false);
            return $$"""{"keys":[{"kty":"RSA","alg":"RS256","use":"sig","kid":"kid-1","n":"{{Base64UrlEncoder.Encode(parameters.Modulus)}}","e":"{{Base64UrlEncoder.Encode(parameters.Exponent)}}"}]}""";
        }
    }

    [Fact]
    public async Task KeyProvider_FetchesOverHttpsOnceAndCachesTheKeys()
    {
        var handler = new FakeGoogleHandler();
        var provider = new GoogleSigningKeyProvider(new HttpClient(handler));

        var first = await provider.GetKeysAsync(default);
        var second = await provider.GetKeysAsync(default);

        Assert.Single(first);
        Assert.Equal("kid-1", first.Single().KeyId);
        Assert.Single(second);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, uri => Assert.Equal("https", uri.Scheme));
        Assert.DoesNotContain(handler.Requests, uri => uri.AbsolutePath.Contains("tokeninfo", StringComparison.Ordinal));
    }

    [Fact]
    public async Task KeyProvider_EndToEndWithValidator_ValidatesATokenSignedByTheServedKey()
    {
        var provider = new GoogleSigningKeyProvider(new HttpClient(new FakeGoogleHandler()));

        Assert.NotNull(await Validator(provider).ValidateAsync(Token(), default));
    }

    [Fact]
    public async Task KeyProvider_TransportFailureOrNonHttpsAddress_BecomesUnavailable()
    {
        var failing = new GoogleSigningKeyProvider(new HttpClient(new FakeGoogleHandler(fail: true)));
        var insecure = new GoogleSigningKeyProvider(new HttpClient(new FakeGoogleHandler()), "http://accounts.google.com/.well-known/openid-configuration");

        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => failing.GetKeysAsync(default));
        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => insecure.GetKeysAsync(default));
    }

    [Fact]
    public async Task KeyProvider_Timeout_BecomesUnavailable()
    {
        var provider = new GoogleSigningKeyProvider(new HttpClient(new HangingHandler()) { Timeout = TimeSpan.FromMilliseconds(200) });

        await Assert.ThrowsAsync<GoogleAuthUnavailableException>(() => provider.GetKeysAsync(default));
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}
