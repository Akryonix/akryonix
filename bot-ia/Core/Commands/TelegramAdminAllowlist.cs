namespace Akryonix.BotIa.Core.Commands;

/// <summary>Identidad administrativa del piloto: tenant, canal y remitente de Telegram.</summary>
public sealed record TelegramAdminEntry(Guid TenantId, Guid ChannelId, long SenderId);

/// <summary>
/// Lista explícita de administradores del piloto. Falla cerrado: vacía no autoriza a nadie y la autorización
/// exige coincidencia exacta de tenant, canal y remitente (un admin de un negocio nunca lo es de otro).
/// </summary>
public sealed class TelegramAdminAllowlist
{
    private readonly HashSet<TelegramAdminEntry> entries;

    /// <summary>Crea la lista; ignora entradas inválidas (identificadores vacíos o remitente no positivo).</summary>
    public TelegramAdminAllowlist(IEnumerable<TelegramAdminEntry>? entries = null) =>
        this.entries = (entries ?? [])
            .Where(entry => entry.TenantId != Guid.Empty && entry.ChannelId != Guid.Empty && entry.SenderId > 0)
            .ToHashSet();

    /// <summary>Lista vacía: nadie es administrador.</summary>
    public static TelegramAdminAllowlist Empty { get; } = new();

    /// <summary>Indica si el remitente está autorizado en ese tenant y canal.</summary>
    public bool IsAuthorized(Guid tenantId, Guid channelId, long senderId) =>
        entries.Contains(new TelegramAdminEntry(tenantId, channelId, senderId));
}
