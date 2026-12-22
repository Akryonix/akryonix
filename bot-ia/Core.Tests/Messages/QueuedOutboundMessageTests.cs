using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Tests.Messages;

public class QueuedOutboundMessageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void QueuedOutboundText_FromBot_IsQueuedWithTokens()
    {
        var message = Message.QueuedOutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Bot, "Hola", T0,
            new LlmResponse("Hola", InputTokens: 150, OutputTokens: 12));

        Assert.Equal(MessageStatus.Queued, message.Status);
        Assert.Equal(MessageDirection.Outbound, message.Direction);
        Assert.Equal(150, message.InputTokens);
        Assert.Equal(12, message.OutputTokens);
        Assert.Equal(0, message.EstimatedCostMicros);
        Assert.Null(message.ExternalMessageId);
    }

    [Fact]
    public void QueuedOutboundText_WithoutLlm_HasNoTokens()
    {
        var message = Message.QueuedOutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.System, "Fuera de horario", T0);

        Assert.Equal(MessageStatus.Queued, message.Status);
        Assert.Equal(0, message.InputTokens);
        Assert.Equal(0, message.OutputTokens);
    }

    [Fact]
    public void QueuedOutboundText_FromContact_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => Message.QueuedOutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Contact, "Hola", T0));
    }

    [Fact]
    public void QueuedOutboundText_NegativeTokens_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => Message.QueuedOutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Bot, "Hola", T0,
            new LlmResponse("Hola", InputTokens: -1, OutputTokens: 0)));
    }

    [Fact]
    public void OutboundText_StaysSent()
    {
        var message = Message.OutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Bot, "Hola", T0);

        Assert.Equal(MessageStatus.Sent, message.Status);
    }
}
