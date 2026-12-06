namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Mensaje de texto libre a enviar a un contacto. Solo se puede enviar dentro de la ventana
/// de 24 horas (<see cref="Conversations.CustomerServiceWindow"/>).
/// </summary>
public sealed record OutboundTextMessage(
    Guid TenantId,
    Guid ChannelId,
    Guid ConversationId,
    Guid ContactId,
    string Text);
