using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Auth.Google;

/// <summary>Proveedor de las claves públicas de firma de Google (con caché). Se sustituye por un doble en las pruebas.</summary>
public interface IGoogleSigningKeyProvider
{
    /// <summary>Claves vigentes. Lanza <c>GoogleAuthUnavailableException</c> si no se pueden obtener.</summary>
    Task<IReadOnlyCollection<SecurityKey>> GetKeysAsync(CancellationToken cancellationToken);

    /// <summary>Solicita refrescar las claves (p. ej. tras un <c>kid</c> desconocido); está limitado por el intervalo mínimo.</summary>
    void RequestRefresh();
}
