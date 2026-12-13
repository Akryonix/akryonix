namespace Akryonix.BotIa.Sandbox.Telegram.Telegram;

/// <summary>Actualización relevante para el sandbox.</summary>
public sealed record TelegramUpdate(long UpdateId, TelegramIncomingMessage? Message);
