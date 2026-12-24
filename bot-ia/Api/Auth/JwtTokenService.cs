using Akryonix.BotIa.Core.Auth;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Emite access JWT HS256 de 15 minutos. El token solo identifica cuenta (<c>sub</c>), sesión (<c>sid</c>) y,
/// si procede, negocio y membresía seleccionados (<c>tid</c>, <c>mid</c>, <c>sv</c>). No lleva rol: los
/// privilegios se derivan siempre de la membresía persistida.
/// </summary>
public sealed class JwtTokenService(AuthSettings settings, TimeProvider timeProvider)
{
    public const string SessionClaim = "sid";
    public const string TenantClaim = "tid";
    public const string MembershipClaim = "mid";
    public const string SelectionVersionClaim = "sv";

    /// <summary>Falla cerrado (<see cref="AuthConfigurationException"/>) si no hay clave de firma válida.</summary>
    public void EnsureConfigured()
    {
        if (settings.SigningKey is null)
        {
            throw new AuthConfigurationException("La clave de firma de JWT no está configurada o es demasiado corta.");
        }
    }

    public AccessToken Issue(SessionState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var key = settings.SigningKey
            ?? throw new AuthConfigurationException("La clave de firma de JWT no está configurada o es demasiado corta.");

        var now = timeProvider.GetUtcNow();
        var expiresAt = now.Add(AuthSettings.AccessTokenLifetime);
        var claims = new Dictionary<string, object>
        {
            [JwtRegisteredClaimNames.Sub] = state.AccountId.ToString(),
            [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString(),
            [SessionClaim] = state.SessionId.ToString(),
            [SelectionVersionClaim] = state.SelectionVersion,
        };

        if (state is { TenantId: { } tenantId, MembershipId: { } membershipId })
        {
            claims[TenantClaim] = tenantId.ToString();
            claims[MembershipClaim] = membershipId.ToString();
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = settings.Issuer,
            Audience = settings.Audience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            Claims = claims,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256),
        };

        return new AccessToken(new JsonWebTokenHandler().CreateToken(descriptor), expiresAt);
    }
}
