namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Quién escribió un turno del historial que se envía a la IA.</summary>
public enum LlmChatRole
{
    /// <summary>El cliente.</summary>
    User,

    /// <summary>El negocio: respuestas del bot, de un asesor o mensajes del sistema.</summary>
    Assistant,
}
