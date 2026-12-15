using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Acceso a los mensajes (tabla <c>messages</c>). Lo implementa Infrastructure.
/// </summary>
public interface IMessageRepository
{
    /// <summary>
    /// Guarda un mensaje. Devuelve <c>false</c> si ya existía uno con el mismo
    /// <see cref="Message.ExternalMessageId"/> en el tenant (reintento del canal) y no lo guarda.
    /// </summary>
    Task<bool> AddAsync(Message message, CancellationToken cancellationToken);

    /// <summary>Indica si ya se guardó un mensaje con ese id externo en el tenant.</summary>
    Task<bool> ExistsByExternalIdAsync(Guid tenantId, string externalMessageId, CancellationToken cancellationToken);

    /// <summary>Mensajes de una conversación, del más antiguo al más reciente.</summary>
    Task<IReadOnlyList<Message>> ListByConversationAsync(
        Guid tenantId, Guid conversationId, CancellationToken cancellationToken);

    /// <summary>
    /// Devuelve los últimos <paramref name="limit"/> mensajes de la conversación, ordenados del más
    /// antiguo al más reciente. Se usa para armar el historial que se envía a la IA.
    /// </summary>
    Task<IReadOnlyList<Message>> ListRecentByConversationAsync(
        Guid tenantId, Guid conversationId, int limit, CancellationToken cancellationToken);
}
