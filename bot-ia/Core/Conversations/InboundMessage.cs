namespace Akryonix.BotIa.Core.Conversations;

/// <summary>
/// Datos mínimos de un mensaje entrante necesarios para ubicar su conversación.
/// </summary>
public sealed record InboundMessage(
    Guid TenantId,
    Guid ChannelId,
    Guid ContactId,
    DateTimeOffset ReceivedAt);
