namespace Akryonix.BotIa.Infrastructure.Telegram;

/// <summary>Credenciales del bot de Telegram cargadas fuera del repositorio.</summary>
public sealed class TelegramOptions
{
    /// <summary>Token secreto asignado por BotFather.</summary>
    public string BotToken { get; init; } = string.Empty;
}
