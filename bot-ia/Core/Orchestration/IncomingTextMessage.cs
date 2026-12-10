namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Mensaje de texto entrante ya validado y asociado a su tenant, canal y contacto.
/// </summary>
/// <param name="IsTest">Si proviene de una conversación de prueba del panel.</param>
/// <param name="ExternalMessageId">
/// Id del mensaje en el canal (WhatsApp). Si llega dos veces el mismo, el segundo se descarta.
/// </param>
public sealed record IncomingTextMessage(
    Guid TenantId,
    Guid ChannelId,
    Guid ContactId,
    string Text,
    DateTimeOffset ReceivedAt,
    bool IsTest = false,
    string? ExternalMessageId = null);
