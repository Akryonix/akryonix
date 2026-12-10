using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Tests.Messages;

public class MessageTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public void InboundText_IsAReceivedTextFromTheContact()
    {
        var message = Message.InboundText(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "Hola", "wamid.1", T0);

        Assert.Equal(MessageDirection.Inbound, message.Direction);
        Assert.Equal(MessageSenderType.Contact, message.SenderType);
        Assert.Equal(MessageType.Text, message.Type);
        Assert.Equal(MessageStatus.Received, message.Status);
        Assert.Equal("Hola", message.Content);
        Assert.Equal("wamid.1", message.ExternalMessageId);
        Assert.Equal(0, message.InputTokens);
        Assert.Equal(T0, message.CreatedAt);
    }

    [Fact]
    public void OutboundText_FromBot_KeepsTheTokensUsed()
    {
        var message = Message.OutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Bot, "Sí, tenemos.", T0,
            new LlmResponse("Sí, tenemos.", InputTokens: 150, OutputTokens: 12));

        Assert.Equal(MessageDirection.Outbound, message.Direction);
        Assert.Equal(MessageStatus.Sent, message.Status);
        Assert.Equal(150, message.InputTokens);
        Assert.Equal(12, message.OutputTokens);
        Assert.Equal(0, message.EstimatedCostMicros);
    }

    [Fact]
    public void OutboundText_WithoutLlm_HasNoTokens()
    {
        var message = Message.OutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.System, "Estamos cerrados.", T0);

        Assert.Equal(MessageSenderType.System, message.SenderType);
        Assert.Equal(0, message.InputTokens);
        Assert.Equal(0, message.OutputTokens);
    }

    [Fact]
    public void OutboundText_FromContact_Throws()
    {
        Assert.Throws<ArgumentException>(() => Message.OutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Contact, "x", T0));
    }

    [Fact]
    public void OutboundText_NegativeTokens_Throws()
    {
        Assert.Throws<ArgumentException>(() => Message.OutboundText(
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), MessageSenderType.Bot, "x", T0,
            new LlmResponse("x", InputTokens: -1, OutputTokens: 0)));
    }
}
