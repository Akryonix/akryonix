using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Verifica un ID token de Google (firma con claves de confianza de Google, emisor, audiencia configurada, parte
/// autorizada, vigencia, sujeto estable, correo verificado y presencia de nonce). Devuelve <c>null</c> ante
/// cualquier token inválido; lanza <see cref="GoogleAuthUnavailableException"/> si no puede verificar (configuración
/// o claves no disponibles). El nonce esperado se contrasta de forma atómica con el desafío persistido.
/// </summary>
public interface IGoogleIdTokenValidator
{
    Task<GoogleIdentityClaims?> ValidateAsync(string idToken, CancellationToken cancellationToken);
}
