using Akryonix.BotIa.Core.Contacts;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Acceso a los contactos (tabla <c>contacts</c>). Lo implementa Infrastructure.
/// </summary>
public interface IContactRepository
{
    /// <summary>
    /// Devuelve el contacto con ese id externo en el canal, o lo crea si es la primera vez que escribe.
    /// Si llega un nombre o teléfono, se actualiza; si llega vacío, se conserva el que había.
    /// </summary>
    Task<Contact> GetOrCreateAsync(
        Guid tenantId,
        Guid channelId,
        string externalUserId,
        string? fullName,
        string? phone,
        CancellationToken cancellationToken);
}
