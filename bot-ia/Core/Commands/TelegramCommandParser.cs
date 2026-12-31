namespace Akryonix.BotIa.Core.Commands;

/// <summary>Reconoce comandos de Telegram antes de cualquier generación con IA.</summary>
public static class TelegramCommandParser
{
    /// <summary>Longitud máxima del argumento; el resto se descarta.</summary>
    public const int MaxArgumentLength = 100;

    /// <summary>
    /// Todo texto que empiece con «/» es un comando (los desconocidos se responden sin IA). Se admite el sufijo
    /// <c>@bot</c> de Telegram. Devuelve <c>null</c> si el texto no es un comando.
    /// </summary>
    public static TelegramCommand? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart()[0] != '/')
        {
            return null;
        }

        var trimmed = text.Trim();
        var separator = trimmed.IndexOfAny([' ', '\t', '\n', '\r']);
        var token = separator < 0 ? trimmed : trimmed[..separator];
        var argument = separator < 0 ? null : trimmed[(separator + 1)..].Trim();
        if (argument is { Length: > MaxArgumentLength })
        {
            argument = argument[..MaxArgumentLength].Trim();
        }

        if (string.IsNullOrEmpty(argument))
        {
            argument = null;
        }

        var at = token.IndexOf('@', StringComparison.Ordinal);
        var name = (at < 0 ? token[1..] : token[1..at]).ToLowerInvariant();
        var kind = name switch
        {
            "start" => TelegramCommandKind.Start,
            "help" or "ayuda" => TelegramCommandKind.Help,
            "catalogo" or "catálogo" => TelegramCommandKind.Catalog,
            "stock" => TelegramCommandKind.Stock,
            "admin" => TelegramCommandKind.Admin,
            "pedidos" => TelegramCommandKind.Orders,
            _ => TelegramCommandKind.Unknown,
        };

        // Solo /stock admite argumento; en los demás se ignora para que no cambie el comportamiento.
        return new TelegramCommand(kind, kind == TelegramCommandKind.Stock ? argument : null);
    }
}
