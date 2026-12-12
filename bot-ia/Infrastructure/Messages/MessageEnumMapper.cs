using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Infrastructure.Messages;

/// <summary>
/// Convierte los enums de mensajes a los valores de texto de la tabla <c>messages</c>
/// (CHECK <c>ck_messages_*</c>) y viceversa. Los valores de la base son el nombre del enum en
/// minúsculas, por ejemplo <c>MessageSenderType.Bot</c> ↔ 'bot'.
/// </summary>
public static class MessageEnumMapper
{
    public static string ToDatabase<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), value, $"Valor desconocido de {typeof(TEnum).Name}.");
        }

        return value.ToString().ToLowerInvariant();
    }

    public static TEnum FromDatabase<TEnum>(string value)
        where TEnum : struct, Enum
    {
        foreach (var candidate in Enum.GetValues<TEnum>())
        {
            if (candidate.ToString().ToLowerInvariant() == value)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"Valor desconocido de {typeof(TEnum).Name} en la base: '{value}'.");
    }
}
