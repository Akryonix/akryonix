using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Persistencia atómica de identidades de Google y desafíos de un solo uso (migración 012). Solo viajan hashes de
/// secretos. Cada operación consume el desafío junto con su operación autorizada.
/// </summary>
public interface IGoogleIdentityStore
{
    Task CreateLoginChallengeAsync(
        string challengeHash,
        string nonceHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    Task<GoogleLinkChallengeStatus> CreateLinkChallengeAsync(
        Guid sessionId,
        Guid accountId,
        string challengeHash,
        string nonceHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    /// <summary>
    /// Consume el desafío, resuelve la identidad por proveedor y sujeto y crea la sesión bajo el bloqueo de la cuenta.
    /// <c>null</c> si el desafío no es válido, la identidad no está vinculada o la cuenta no es elegible.
    /// </summary>
    Task<SessionState?> LoginAsync(
        string challengeHash,
        string nonceHash,
        string subject,
        string refreshTokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken);

    Task<GoogleLinkStatus> LinkAsync(
        string challengeHash,
        string nonceHash,
        Guid sessionId,
        Guid accountId,
        long credentialVersion,
        string subject,
        string googleEmail,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
