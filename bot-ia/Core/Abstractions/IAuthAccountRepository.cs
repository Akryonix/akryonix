using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Lectura de cuentas globales y sus membresías. Son operaciones previas al tenant: nunca deben exponerse
/// a clientes sin autenticar a la persona.
/// </summary>
public interface IAuthAccountRepository
{
    /// <summary>Busca una cuenta por su correo normalizado, o <c>null</c> si no existe.</summary>
    Task<AuthAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken);

    /// <summary>
    /// Lee una cuenta por identificador sin cargar su credencial (<see cref="AuthAccount.PasswordHash"/> es
    /// <c>null</c>), o <c>null</c> si no existe.
    /// </summary>
    Task<AuthAccount?> FindSummaryByIdAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>Lista únicamente las membresías de la cuenta indicada.</summary>
    Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(Guid accountId, CancellationToken cancellationToken);

    /// <summary>
    /// Resuelve el estado de autorización de la cuenta en el negocio, o <c>null</c> si la cuenta no tiene
    /// una membresía vinculada en él.
    /// </summary>
    Task<MembershipAuthorization?> ResolveMembershipAsync(
        Guid accountId,
        Guid tenantId,
        CancellationToken cancellationToken);
}
