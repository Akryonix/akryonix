using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Infrastructure.Conversations;

/// <summary>
/// Convierte <see cref="ConversationStatus"/> a los valores de la columna <c>conversations.status</c>
/// (CHECK <c>ck_conversations_status</c>: 'bot', 'human', 'closed') y viceversa.
/// </summary>
public static class ConversationStatusMapper
{
    public static string ToDatabase(ConversationStatus status) => status switch
    {
        ConversationStatus.Bot => "bot",
        ConversationStatus.Human => "human",
        ConversationStatus.Closed => "closed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Estado de conversación desconocido."),
    };

    public static ConversationStatus FromDatabase(string value) => value switch
    {
        "bot" => ConversationStatus.Bot,
        "human" => ConversationStatus.Human,
        "closed" => ConversationStatus.Closed,
        _ => throw new InvalidOperationException($"Estado de conversación desconocido en la base: '{value}'."),
    };
}
