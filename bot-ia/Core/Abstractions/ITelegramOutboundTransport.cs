using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Transporte tipado de envío saliente por Telegram capaz de distinguir confirmación, rechazo
/// reintentable, rechazo definitivo y resultado ambiguo.
/// </summary>
public interface ITelegramOutboundTransport
{
    /// <summary>Envía el mensaje de texto y clasifica el resultado del proveedor.</summary>
    Task<OutboundDeliveryResult> SendTextAsync(TelegramSendRequest request, CancellationToken cancellationToken);
}
