namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Decide en qué conversación queda un mensaje entrante.
/// Regla: si el contacto tiene una conversación abierta en el canal, el mensaje se agrega a
/// ella; si no tiene ninguna o la última está cerrada, se crea una conversación nueva en estado
/// <c>bot</c>. Una conversación cerrada nunca se reabre.
/// </summary>
public static class InboundConversationResolver
{
    /// <param name="message">Mensaje entrante.</param>
    /// <param name="latestConversation">
    /// Última conversación del contacto en ese canal, o <c>null</c> si no tiene.
    /// </param>
    /// <param name="newConversationId">Id a usar si hay que crear una conversación nueva.</param>
    /// <param name="botConfigId">Bot que atenderá una conversación nueva.</param>
    /// <param name="isTest">Si una conversación nueva es de prueba.</param>
    public static InboundConversationResult Resolve(
        InboundMessage message,
        Conversation? latestConversation,
        Guid newConversationId,
        Guid? botConfigId,
        bool isTest = false)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (latestConversation is not null)
        {
            EnsureSameContact(message, latestConversation);

            if (latestConversation.IsOpen)
            {
                return new InboundConversationResult(
                    latestConversation.RegisterInbound(message.ReceivedAt), IsNew: false);
            }
        }

        var conversation = Conversation.StartFromInbound(
            newConversationId,
            message.TenantId,
            message.ChannelId,
            message.ContactId,
            botConfigId,
            isTest,
            message.ReceivedAt);

        return new InboundConversationResult(conversation, IsNew: true);
    }

    private static void EnsureSameContact(InboundMessage message, Conversation conversation)
    {
        if (conversation.TenantId != message.TenantId ||
            conversation.ChannelId != message.ChannelId ||
            conversation.ContactId != message.ContactId)
        {
            throw new ArgumentException(
                "La conversación no pertenece al mismo tenant, canal y contacto que el mensaje.",
                "latestConversation");
        }
    }
}
