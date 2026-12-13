namespace Akryonix.BotIa.Sandbox.Telegram.Telegram;

/// <summary>Mensaje de texto recibido desde una actualización de Telegram.</summary>
public sealed record TelegramIncomingMessage(
    long ChatId,
    int MessageId,
    string Text,
    string? ProfileName,
    DateTimeOffset ReceivedAt);
