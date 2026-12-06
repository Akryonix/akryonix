using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Acceso a las conversaciones (tabla <c>conversations</c>). Lo implementa Infrastructure.
/// </summary>
public interface IConversationRepository
{
    /// <summary>
    /// Devuelve la conversación más reciente del contacto en el canal (abierta o cerrada),
    /// o <c>null</c> si no tiene ninguna.
    /// </summary>
    Task<Conversation?> GetLatestAsync(
        Guid tenantId, Guid channelId, Guid contactId, CancellationToken cancellationToken);

    /// <summary>Inserta una conversación nueva.</summary>
    Task AddAsync(Conversation conversation, CancellationToken cancellationToken);

    /// <summary>Guarda los cambios de una conversación existente.</summary>
    Task UpdateAsync(Conversation conversation, CancellationToken cancellationToken);
}
