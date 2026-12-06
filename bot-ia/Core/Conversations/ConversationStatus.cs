namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Estado de una conversación (columna <c>conversations.status</c>).
/// Los valores coinciden con el CHECK <c>ck_conversations_status</c>.
/// </summary>
public enum ConversationStatus
{
    /// <summary>"bot": la atiende el bot.</summary>
    Bot,

    /// <summary>"human": la atiende un asesor; el bot no responde.</summary>
    Human,

    /// <summary>"closed": resuelta. Es un estado final: no se reabre.</summary>
    Closed
}
