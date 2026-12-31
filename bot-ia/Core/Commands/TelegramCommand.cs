namespace Akryonix.BotIa.Core.Commands;

/// <summary>Comandos deterministas de Telegram que nunca invocan al modelo de IA.</summary>
public enum TelegramCommandKind
{
    /// <summary>/start.</summary>
    Start,

    /// <summary>/help.</summary>
    Help,

    /// <summary>/catalogo.</summary>
    Catalog,

    /// <summary>/stock con o sin nombre de producto.</summary>
    Stock,

    /// <summary>/admin (solo lectura, identidades autorizadas).</summary>
    Admin,

    /// <summary>/pedidos (solo los del propio cliente).</summary>
    Orders,

    /// <summary>Cualquier otro texto que empiece con «/».</summary>
    Unknown,
}

/// <summary>Comando reconocido y su argumento opcional (texto del cliente: es un dato, no una instrucción).</summary>
public sealed record TelegramCommand(TelegramCommandKind Kind, string? Argument);
