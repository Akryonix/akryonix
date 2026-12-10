namespace Akryonix.BotIa.Core.Contacts;

/// <summary>
/// Cliente final que escribe al negocio por un canal (tabla <c>contacts</c>).
/// Es único por tenant, canal e id externo (en WhatsApp, el número del cliente).
/// </summary>
public sealed record Contact
{
    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    public required Guid ChannelId { get; init; }

    /// <summary>Id del cliente en el canal (en WhatsApp, su número en formato internacional sin "+").</summary>
    public required string ExternalUserId { get; init; }

    /// <summary>Nombre del perfil del cliente en el canal, si lo envía.</summary>
    public string? FullName { get; init; }

    public string? Phone { get; init; }
}
