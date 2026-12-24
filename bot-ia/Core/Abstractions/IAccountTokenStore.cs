using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Tokens de un solo uso de verificación de correo y recuperación (solo hashes).</summary>
public interface IAccountTokenStore
{
    /// <summary>Emite un token sustituyendo el pendiente; <c>false</c> si no procede (límite de emisión o cuenta no elegible).</summary>
    Task<bool> IssueAsync(
        Guid accountId,
        AccountTokenPurpose purpose,
        string tokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        TimeSpan minimumInterval,
        CancellationToken cancellationToken);

    /// <summary>Consume el token y verifica el correo de forma atómica; <c>false</c> si es inválido, usado o vencido.</summary>
    Task<bool> VerifyEmailAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Consume el token, cambia la contraseña y revoca todas las sesiones de la cuenta.</summary>
    Task<bool> ResetPasswordAsync(
        string tokenHash,
        PasswordHash newPassword,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}
