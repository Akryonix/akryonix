using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class ConversationHistoryBeforeTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ConversationId = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static Message Inbound(string text, int minute) =>
        Message.InboundText(Guid.NewGuid(), TenantId, ConversationId, text, null, T0.AddMinutes(minute));

    private static Message Outbound(string text, int minute, MessageStatus status) =>
        Message.OutboundText(
            Guid.NewGuid(), TenantId, ConversationId, MessageSenderType.Bot, text, T0.AddMinutes(minute)) with
        {
            Status = status,
        };

    [Fact]
    public void ToTurnsBefore_ExcludesCurrentAndLaterMessages()
    {
        var current = Inbound("actual", 10);
        var turns = ConversationHistory.ToTurnsBefore(
            [Inbound("antes", 5), current, Inbound("despues", 20)], current);

        var turn = Assert.Single(turns);
        Assert.Equal("antes", turn.Text);
        Assert.Equal(LlmChatRole.User, turn.Role);
    }

    [Fact]
    public void ToTurnsBefore_ExcludesQueuedAndFailedReplies()
    {
        var current = Inbound("actual", 10);
        var turns = ConversationHistory.ToTurnsBefore(
            [
                Outbound("enviada", 1, MessageStatus.Sent),
                Outbound("entregada", 2, MessageStatus.Delivered),
                Outbound("en cola", 3, MessageStatus.Queued),
                Outbound("fallida", 4, MessageStatus.Failed),
                current,
            ],
            current);

        Assert.Equal(["enviada", "entregada"], turns.Select(turn => turn.Text));
    }

    [Fact]
    public void ToTurnsBefore_KeepsInboundWhoseReplyIsStillQueued()
    {
        var current = Inbound("actual", 10);
        var turns = ConversationHistory.ToTurnsBefore(
            [Inbound("pregunta previa", 1), Outbound("en cola", 2, MessageStatus.Queued), current], current);

        Assert.Equal(["pregunta previa"], turns.Select(turn => turn.Text));
    }

    [Fact]
    public void ToTurnsBefore_LimitsToMaximumMessages()
    {
        var older = Enumerable.Range(0, 30).Select(index => Inbound($"m{index}", index)).ToList();
        var current = Inbound("actual", 100);

        var turns = ConversationHistory.ToTurnsBefore(older.Append(current), current);

        Assert.Equal(ConversationHistory.MaxMessages, turns.Count);
        Assert.Equal("m29", turns[^1].Text);
        Assert.Equal("m10", turns[0].Text);
    }

    [Fact]
    public void ToTurnsBefore_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ConversationHistory.ToTurnsBefore(null!, Inbound("x", 0)));
        Assert.Throws<ArgumentNullException>(() => ConversationHistory.ToTurnsBefore([], null!));
    }
}
