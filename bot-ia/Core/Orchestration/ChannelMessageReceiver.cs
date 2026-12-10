using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Punto de entrada de un mensaje que llega del canal: ubica (o crea) al contacto por su id externo
/// y pasa el mensaje al <see cref="InboundMessageProcessor"/>.
/// </summary>
public sealed class ChannelMessageReceiver(
    IContactRepository contactRepository,
    InboundMessageProcessor processor)
{
    /// <summary>Largo máximo de <c>contacts.external_user_id</c>.</summary>
    public const int MaxExternalUserIdLength = 150;

    /// <summary>Largo máximo de <c>contacts.full_name</c>.</summary>
    public const int MaxFullNameLength = 160;

    /// <summary>Largo máximo de <c>contacts.phone</c>.</summary>
    public const int MaxPhoneLength = 40;

    public async Task<InboundProcessingResult> ReceiveAsync(
        IncomingChannelTextMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var externalUserId = message.ExternalUserId?.Trim();

        if (string.IsNullOrEmpty(externalUserId) || externalUserId.Length > MaxExternalUserIdLength)
        {
            throw new ArgumentException(
                $"El id externo del cliente es obligatorio y no puede superar {MaxExternalUserIdLength} caracteres.",
                nameof(message));
        }

        var contact = await contactRepository.GetOrCreateAsync(
            message.TenantId,
            message.ChannelId,
            externalUserId,
            Normalize(message.ProfileName, MaxFullNameLength),
            Normalize(message.Phone, MaxPhoneLength),
            cancellationToken);

        return await processor.ProcessAsync(
            new IncomingTextMessage(
                message.TenantId,
                message.ChannelId,
                contact.Id,
                message.Text,
                message.ReceivedAt,
                IsTest: false,
                ExternalMessageId: message.ExternalMessageId),
            cancellationToken);
    }

    /// <summary>Quita espacios, convierte el texto vacío en null y recorta al largo de la columna.</summary>
    private static string? Normalize(string? value, int maxLength)
    {
        var trimmed = value?.Trim();

        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }
}
