using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Registra los mensajes "enviados" en lugar de enviarlos.</summary>
public sealed class FakeMessageSender : IMessageSender
{
    public List<OutboundTextMessage> Sent { get; } = [];

    public Exception? ExceptionToThrow { get; set; }

    public Task SendTextAsync(OutboundTextMessage message, CancellationToken cancellationToken)
    {
        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }

        Sent.Add(message);
        return Task.CompletedTask;
    }
}
