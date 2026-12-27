using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Auth.Google;

/// <summary>
/// Verifica ID tokens de Google con los componentes estándar de Microsoft IdentityModel (sin criptografía propia):
/// firma RS256 con claves de Google, emisor, audiencia igual al client ID configurado, vigencia, parte autorizada
/// (<c>azp</c>) si existe, sujeto estable, correo verificado y nonce presente. Cualquier incumplimiento devuelve
/// <c>null</c>. Ante un <c>kid</c> desconocido refresca las claves una sola vez.
/// </summary>
public sealed class GoogleIdTokenValidator(AuthSettings settings, IGoogleSigningKeyProvider keys) : IGoogleIdTokenValidator
{
    public const int MaxTokenLength = 8192;
    private static readonly string[] Issuers = ["https://accounts.google.com", "accounts.google.com"];
    private static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(70);

    public async Task<GoogleIdentityClaims?> ValidateAsync(string idToken, CancellationToken cancellationToken)
    {
        var clientId = settings.GoogleClientId;
        if (!settings.GoogleEnabled || clientId is null)
        {
            throw new GoogleAuthUnavailableException("El inicio de sesión con Google no está habilitado o está mal configurado.");
        }

        if (string.IsNullOrWhiteSpace(idToken) || idToken.Length > MaxTokenLength)
        {
            return null;
        }

        var result = await TryValidateAsync(idToken, clientId, cancellationToken);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            keys.RequestRefresh();
            result = await TryValidateAsync(idToken, clientId, cancellationToken);
        }

        return result.IsValid && result.SecurityToken is JsonWebToken token ? ReadClaims(token, clientId) : null;
    }

    private async Task<TokenValidationResult> TryValidateAsync(string idToken, string clientId, CancellationToken cancellationToken)
    {
        var parameters = new TokenValidationParameters
        {
            RequireSignedTokens = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = await keys.GetKeysAsync(cancellationToken),
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ValidateIssuer = true,
            ValidIssuers = Issuers,
            ValidateAudience = true,
            ValidAudience = clientId,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromMinutes(1),
        };

        return await new JsonWebTokenHandler().ValidateTokenAsync(idToken, parameters);
    }

    private static GoogleIdentityClaims? ReadClaims(JsonWebToken token, string clientId)
    {
        // Audiencia estricta: exactamente una y con igualdad ordinal (sin variantes con barra final ni audiencias extra).
        var audiences = token.Audiences.ToList();
        if (audiences.Count != 1 || !string.Equals(audiences[0], clientId, StringComparison.Ordinal))
        {
            return null;
        }

        // azp: si el claim existe debe ser un único valor igual (ordinal) al client ID; mal formado (vacío, número,
        // arreglo, repetido) se rechaza en lugar de tratarse como ausente.
        var azpClaims = token.Claims.Where(c => c.Type == "azp").ToList();
        if (azpClaims.Count > 1 || (azpClaims.Count == 1 && !string.Equals(azpClaims[0].Value, clientId, StringComparison.Ordinal)))
        {
            return null;
        }

        // Vigencia acotada: Google emite tokens de una hora; uno con una vida mucho mayor no es legítimo.
        if (token.IssuedAt == DateTime.MinValue || token.ValidTo - token.IssuedAt > MaxLifetime
            || token.IssuedAt > DateTime.UtcNow.AddMinutes(5))
        {
            return null;
        }

        var subject = token.Subject?.Trim();
        if (string.IsNullOrEmpty(subject) || subject.Length > 255
            || !token.TryGetPayloadValue<string>("email", out var emailText)
            || !EmailAddress.TryParse(emailText, out var email)
            || !IsTrue(token)
            || !token.TryGetPayloadValue<string>("nonce", out var nonce) || string.IsNullOrEmpty(nonce))
        {
            return null;
        }

        return new GoogleIdentityClaims(subject, email!, true, nonce);
    }

    private static bool IsTrue(JsonWebToken token) =>
        token.TryGetPayloadValue<bool>("email_verified", out var flag)
            ? flag
            : token.TryGetPayloadValue<string>("email_verified", out var text) && text == "true";
}
