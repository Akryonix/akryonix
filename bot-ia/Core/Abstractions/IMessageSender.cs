namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Envío de mensajes por el canal (WhatsApp Cloud API en el piloto). Lo implementa Infrastructure.
/// </summary>
public interface IMessageSender
{
    /// <summary>Envía un mensaje de texto libre.</summary>
    Task SendTextAsync(OutboundTextMessage message, CancellationToken cancellationToken);
}
