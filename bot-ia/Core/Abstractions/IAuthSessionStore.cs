using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Persistencia atómica de sesiones y refresh tokens rotativos (solo hashes de tokens).</summary>
public interface IAuthSessionStore
{
    /// <summary>Crea la sesión con la versión de credencial verificada; <c>null</c> si cambió o si el acceso no es elegible.</summary>
    Task<SessionState?> CreateAsync(
        Guid accountId,
        long credentialVersion,
        string refreshTokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        Guid? tenantId,
        CancellationToken cancellationToken);

    /// <summary>Estado vigente de la sesión, o <c>null</c> si no existe, expiró, fue revocada o la cuenta no es elegible.</summary>
    Task<SessionState?> GetAsync(Guid sessionId, Guid accountId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Rota el refresh token en una sola transacción; detecta reutilización y revoca la familia.</summary>
    Task<RefreshRotation> RotateAsync(
        string currentHash,
        string newHash,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Selecciona el negocio de la sesión tras validar la membresía; <c>null</c> si no procede.</summary>
    Task<SessionState?> SelectTenantAsync(
        Guid sessionId,
        Guid accountId,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Revoca la sesión (idempotente).</summary>
    Task<bool> RevokeAsync(Guid sessionId, Guid accountId, DateTimeOffset now, CancellationToken cancellationToken);
}
