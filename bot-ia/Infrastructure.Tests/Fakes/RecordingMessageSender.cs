using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Infrastructure.Tests.Fakes;

/// <summary>Registra los mensajes en lugar de enviarlos por WhatsApp.</summary>
public sealed class RecordingMessageSender : IMessageSender
{
    public List<OutboundTextMessage> Sent { get; } = [];

    public Task SendTextAsync(OutboundTextMessage message, CancellationToken cancellationToken)
    {
        Sent.Add(message);
        return Task.CompletedTask;
    }
}
