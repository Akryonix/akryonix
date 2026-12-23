namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Resuelve el token del bot para una cuenta específica de Telegram sin recurrir a tokens globales
/// ni a otros canales.
/// </summary>
public interface ITelegramBotTokenResolver
{
    /// <summary>
    /// Devuelve el token de la cuenta indicada o <c>null</c> cuando no existen credenciales válidas.
    /// </summary>
    Task<string?> ResolveBotTokenAsync(TelegramChannelAccount account, CancellationToken cancellationToken);
}
