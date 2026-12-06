namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Se lanza cuando se intenta un cambio de estado no permitido en una conversación,
/// por ejemplo devolver al bot una conversación cerrada.
/// </summary>
public sealed class InvalidConversationTransitionException(string message) : Exception(message);
