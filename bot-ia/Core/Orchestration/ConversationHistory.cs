using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Convierte los mensajes guardados de una conversación en el historial que se envía a la IA,
/// para que el bot recuerde lo que se habló antes (AGENTS.md §6.13).
/// </summary>
public static class ConversationHistory
{
    /// <summary>
    /// Cantidad máxima de mensajes anteriores (del cliente y del negocio) que se envían a la IA.
    /// Limita el costo en tokens: 20 mensajes equivalen a unas 10 preguntas con su respuesta.
    /// </summary>
    public const int MaxMessages = 20;

    /// <summary>
    /// Convierte los mensajes en turnos de historial, del más antiguo al más reciente.
    /// Los mensajes del cliente quedan como <see cref="LlmChatRole.User"/>; los del bot, de un asesor
    /// o del sistema, como <see cref="LlmChatRole.Assistant"/>. Se omiten los mensajes sin texto
    /// (por ejemplo, imágenes) y se conservan solo los últimos <see cref="MaxMessages"/>.
    /// </summary>
    public static IReadOnlyList<LlmChatTurn> ToTurns(IEnumerable<Message> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var turns = messages
            .Where(message => !string.IsNullOrWhiteSpace(message.Content))
            .OrderBy(message => message.CreatedAt)
            .Select(message => new LlmChatTurn(
                message.Direction == MessageDirection.Inbound ? LlmChatRole.User : LlmChatRole.Assistant,
                message.Content!.Trim()))
            .ToList();

        return turns.Count <= MaxMessages ? turns : turns.GetRange(turns.Count - MaxMessages, MaxMessages);
    }

    /// <summary>
    /// Historial para responder a <paramref name="current"/> en un procesamiento diferido: excluye el
    /// propio mensaje, los posteriores a él y las respuestas salientes en cola o fallidas, porque el
    /// cliente nunca las recibió. Luego aplica el mismo límite de <see cref="MaxMessages"/>.
    /// </summary>
    public static IReadOnlyList<LlmChatTurn> ToTurnsBefore(IEnumerable<Message> messages, Message current)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(current);

        return ToTurns(messages.Where(message =>
            message.Id != current.Id &&
            message.CreatedAt <= current.CreatedAt &&
            !(message.Direction == MessageDirection.Outbound &&
              message.Status is MessageStatus.Queued or MessageStatus.Failed)));
    }
}
