using System.Text.Json.Serialization;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Identidad global de autenticación. Es la única fuente de contraseña, verificación de correo y estado de
/// cuenta; los negocios se asocian mediante <see cref="TenantMembership"/>. La credencial nunca se serializa.
/// </summary>
public sealed record AuthAccount
{
    private AuthAccount()
    {
    }

    public required Guid Id { get; init; }

    public required EmailAddress Email { get; init; }

    /// <summary>Hash opaco o <c>null</c> en cuentas sin contraseña. Nunca se serializa ni se imprime.</summary>
    [JsonIgnore]
    public PasswordHash? PasswordHash { get; init; }

    /// <summary>Versión interna leída junto con la credencial para validar la creación de sesión.</summary>
    [JsonIgnore]
    public long CredentialVersion { get; init; }

    public DateTimeOffset? EmailVerifiedAt { get; init; }

    public required AccountStatus Status { get; init; }

    public bool IsEmailVerified => EmailVerifiedAt is not null;

    public bool IsActive => Status == AccountStatus.Active;

    public static AuthAccount Create(
        Guid id,
        EmailAddress email,
        PasswordHash? passwordHash,
        DateTimeOffset? emailVerifiedAt,
        AccountStatus status)
    {
        if (id == Guid.Empty)
        {
            throw new AuthValidationException("El identificador de la cuenta es obligatorio.");
        }

        ArgumentNullException.ThrowIfNull(email);
        if (!Enum.IsDefined(status))
        {
            throw new AuthValidationException("El estado de la cuenta no es válido.");
        }

        return new AuthAccount
        {
            Id = id,
            Email = email,
            PasswordHash = passwordHash,
            EmailVerifiedAt = emailVerifiedAt,
            Status = status,
        };
    }
}
