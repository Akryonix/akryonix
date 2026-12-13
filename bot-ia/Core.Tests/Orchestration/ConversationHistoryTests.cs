using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class ConversationHistoryTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ConversationId = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static Message Inbound(string text, int second) =>
        Message.InboundText(Guid.NewGuid(), TenantId, ConversationId, text, null, T0.AddSeconds(second));

    private static Message Outbound(string text, int second, MessageSenderType sender = MessageSenderType.Bot) =>
        Message.OutboundText(Guid.NewGuid(), TenantId, ConversationId, sender, text, T0.AddSeconds(second));

    [Fact]
    public void ToTurns_InboundAndOutbound_MapsRolesInChronologicalOrder()
    {
        var turns = ConversationHistory.ToTurns(
        [
            Outbound("Tenemos pan integral.", 2),
            Inbound("¿Tienen pan integral?", 1),
            Outbound("Lo atiende un asesor.", 3, MessageSenderType.Human),
            Outbound("Atendemos de 8:00 a 18:00.", 4, MessageSenderType.System),
        ]);

        Assert.Equal(
            new[]
            {
                new LlmChatTurn(LlmChatRole.User, "¿Tienen pan integral?"),
                new LlmChatTurn(LlmChatRole.Assistant, "Tenemos pan integral."),
                new LlmChatTurn(LlmChatRole.Assistant, "Lo atiende un asesor."),
                new LlmChatTurn(LlmChatRole.Assistant, "Atendemos de 8:00 a 18:00."),
            },
            turns);
    }

    [Fact]
    public void ToTurns_MessageWithoutText_IsSkipped()
    {
        var withoutText = Inbound("x", 1) with { Content = "   " };

        var turns = ConversationHistory.ToTurns([withoutText, Inbound("Hola", 2)]);

        Assert.Equal(new LlmChatTurn(LlmChatRole.User, "Hola"), Assert.Single(turns));
    }

    [Fact]
    public void ToTurns_MoreThanTheMaximum_KeepsOnlyTheMostRecent()
    {
        var messages = Enumerable.Range(1, ConversationHistory.MaxMessages + 5)
            .Select(i => Inbound($"Mensaje {i}", i))
            .ToList();

        var turns = ConversationHistory.ToTurns(messages);

        Assert.Equal(ConversationHistory.MaxMessages, turns.Count);
        Assert.Equal("Mensaje 6", turns[0].Text);
        Assert.Equal($"Mensaje {ConversationHistory.MaxMessages + 5}", turns[^1].Text);
    }

    [Fact]
    public void ToTurns_NoMessages_ReturnsEmpty()
    {
        Assert.Empty(ConversationHistory.ToTurns([]));
    }
}
