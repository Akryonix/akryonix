namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Resultado de ubicar la conversación de un mensaje entrante.
/// </summary>
/// <param name="Conversation">La conversación ya actualizada con el mensaje.</param>
/// <param name="IsNew">Si se creó una conversación nueva (hay que insertarla en lugar de actualizarla).</param>
public sealed record InboundConversationResult(Conversation Conversation, bool IsNew);
