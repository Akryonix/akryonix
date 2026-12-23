using System.Text.Json;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>Clasificación de un update de Telegram persistido.</summary>
internal enum TelegramUpdateKind
{
    /// <summary>Mensaje de texto de un chat privado.</summary>
    Supported,

    /// <summary>Update válido pero fuera del alcance (otro tipo de update, chat no privado, sin texto).</summary>
    Ignored,

    /// <summary>Update que debería ser un mensaje de texto pero tiene estructura inválida.</summary>
    Malformed,
}

/// <summary>Datos de un mensaje de texto privado de Telegram. El texto no debe escribirse en logs.</summary>
internal sealed record TelegramPrivateTextMessage(long ChatId, long MessageId, string Text, string? FullName);

/// <summary>
/// Clasifica y extrae el mensaje de un update de Telegram. Es la única fuente de esta regla: la usan el
/// handler de eventos y el de mensajes entrantes. Nunca lee tenant ni canal del JSON.
/// </summary>
internal static class TelegramInboundMessageParser
{
    private const int MaxFullNameLength = 160;

    public static TelegramUpdateKind Parse(
        string eventType,
        string payloadJson,
        out TelegramPrivateTextMessage? message)
    {
        message = null;

        if (eventType != PostgresTelegramWebhookIngestor.EventType)
        {
            return TelegramUpdateKind.Ignored;
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return TelegramUpdateKind.Malformed;
            }

            if (!root.TryGetProperty("message", out var element))
            {
                return TelegramUpdateKind.Ignored;
            }

            if (element.ValueKind != JsonValueKind.Object)
            {
                return TelegramUpdateKind.Malformed;
            }

            if (!element.TryGetProperty("text", out var text))
            {
                return TelegramUpdateKind.Ignored;
            }

            if (text.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(text.GetString()) ||
                !element.TryGetProperty("message_id", out var messageId) ||
                messageId.ValueKind != JsonValueKind.Number ||
                !messageId.TryGetInt64(out var parsedMessageId) ||
                parsedMessageId < 0 ||
                !element.TryGetProperty("chat", out var chat) ||
                chat.ValueKind != JsonValueKind.Object ||
                !chat.TryGetProperty("type", out var chatType) ||
                chatType.ValueKind != JsonValueKind.String ||
                !chat.TryGetProperty("id", out var chatId) ||
                chatId.ValueKind != JsonValueKind.Number ||
                !chatId.TryGetInt64(out var parsedChatId))
            {
                return TelegramUpdateKind.Malformed;
            }

            if (chatType.GetString() != "private")
            {
                return TelegramUpdateKind.Ignored;
            }

            message = new TelegramPrivateTextMessage(
                parsedChatId,
                parsedMessageId,
                text.GetString()!,
                ReadFullName(element));
            return TelegramUpdateKind.Supported;
        }
        catch (JsonException)
        {
            return TelegramUpdateKind.Malformed;
        }
    }

    private static string? ReadFullName(JsonElement message)
    {
        if (!message.TryGetProperty("from", out var from) || from.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var parts = new[] { "first_name", "last_name" }
            .Select(name => from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()?.Trim()
                : null)
            .Where(part => !string.IsNullOrEmpty(part));
        var fullName = string.Join(' ', parts);

        if (fullName.Length == 0)
        {
            return null;
        }

        return fullName.Length <= MaxFullNameLength ? fullName : fullName[..MaxFullNameLength];
    }
}
