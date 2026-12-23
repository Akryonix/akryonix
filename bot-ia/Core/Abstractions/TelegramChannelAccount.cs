namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Identidad persistida y exacta de una cuenta de canal de Telegram dentro de un tenant.</summary>
public sealed record TelegramChannelAccount
{
    public TelegramChannelAccount(Guid tenantId, Guid channelId, string externalAccountId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("El tenant es obligatorio.", nameof(tenantId));
        }

        if (channelId == Guid.Empty)
        {
            throw new ArgumentException("El canal es obligatorio.", nameof(channelId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(externalAccountId);

        TenantId = tenantId;
        ChannelId = channelId;
        ExternalAccountId = externalAccountId;
    }

    public Guid TenantId { get; }

    public Guid ChannelId { get; }

    public string ExternalAccountId { get; }
}
