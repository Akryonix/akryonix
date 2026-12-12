namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Mensaje de texto tal como llega del canal: identifica al cliente por su id externo
/// (en WhatsApp, su número), todavía sin contacto interno.
/// </summary>
/// <param name="ExternalUserId">Id del cliente en el canal.</param>
/// <param name="ProfileName">Nombre del perfil del cliente, si el canal lo envía.</param>
/// <param name="Phone">Teléfono del cliente, si el canal lo conoce.</param>
/// <param name="ExternalMessageId">Id del mensaje en el canal, para descartar duplicados.</param>
public sealed record IncomingChannelTextMessage(
    Guid TenantId,
    Guid ChannelId,
    string ExternalUserId,
    string? ProfileName,
    string? Phone,
    string Text,
    string? ExternalMessageId,
    DateTimeOffset ReceivedAt);
