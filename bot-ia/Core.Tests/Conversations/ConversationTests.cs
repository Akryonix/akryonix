using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Tests.Conversations;

public class ConversationTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static Conversation NewConversation(bool isTest = false) =>
        Conversation.StartFromInbound(
            id: Guid.NewGuid(),
            tenantId: Guid.NewGuid(),
            channelId: Guid.NewGuid(),
            contactId: Guid.NewGuid(),
            botConfigId: Guid.NewGuid(),
            isTest: isTest,
            receivedAt: T0);

    // ---------- Inicio ----------

    [Fact]
    public void StartFromInbound_StartsInBotWithInboundDates()
    {
        var conversation = NewConversation();

        Assert.Equal(ConversationStatus.Bot, conversation.Status);
        Assert.True(conversation.IsOpen);
        Assert.True(conversation.BotCanRespond);
        Assert.Equal(T0, conversation.LastInboundAt);
        Assert.Equal(T0, conversation.LastMessageAt);
        Assert.Null(conversation.AssignedUserId);
    }

    // ---------- Transiciones permitidas ----------

    [Fact]
    public void HandOffToHuman_FromBot_MovesToHumanAndSilencesBot()
    {
        var advisorId = Guid.NewGuid();

        var conversation = NewConversation().HandOffToHuman(advisorId);

        Assert.Equal(ConversationStatus.Human, conversation.Status);
        Assert.Equal(advisorId, conversation.AssignedUserId);
        Assert.False(conversation.BotCanRespond);
        Assert.True(conversation.IsOpen);
    }

    [Fact]
    public void ReturnToBot_FromHuman_MovesToBotAndClearsAdvisor()
    {
        var conversation = NewConversation().HandOffToHuman(Guid.NewGuid()).ReturnToBot();

        Assert.Equal(ConversationStatus.Bot, conversation.Status);
        Assert.Null(conversation.AssignedUserId);
        Assert.True(conversation.BotCanRespond);
    }

    [Fact]
    public void Close_FromBot_IsClosed()
    {
        var conversation = NewConversation().Close();

        Assert.Equal(ConversationStatus.Closed, conversation.Status);
        Assert.False(conversation.IsOpen);
        Assert.False(conversation.BotCanRespond);
    }

    [Fact]
    public void Close_FromHuman_IsClosed()
    {
        var conversation = NewConversation().HandOffToHuman(Guid.NewGuid()).Close();

        Assert.Equal(ConversationStatus.Closed, conversation.Status);
    }

    [Fact]
    public void Transitions_DoNotModifyTheOriginalInstance()
    {
        var original = NewConversation();

        _ = original.HandOffToHuman(Guid.NewGuid());

        Assert.Equal(ConversationStatus.Bot, original.Status);
    }

    // ---------- Transiciones no permitidas ----------

    [Fact]
    public void HandOffToHuman_WhenAlreadyHuman_Throws()
    {
        var conversation = NewConversation().HandOffToHuman(Guid.NewGuid());

        Assert.Throws<InvalidConversationTransitionException>(() => conversation.HandOffToHuman(Guid.NewGuid()));
    }

    [Fact]
    public void ReturnToBot_WhenInBot_Throws()
    {
        Assert.Throws<InvalidConversationTransitionException>(() => NewConversation().ReturnToBot());
    }

    [Fact]
    public void ClosedConversation_CannotChangeState()
    {
        var closed = NewConversation().Close();

        Assert.Throws<InvalidConversationTransitionException>(() => closed.HandOffToHuman(Guid.NewGuid()));
        Assert.Throws<InvalidConversationTransitionException>(() => closed.ReturnToBot());
        Assert.Throws<InvalidConversationTransitionException>(() => closed.Close());
    }

    [Fact]
    public void ClosedConversation_CannotRegisterMessages()
    {
        var closed = NewConversation().Close();

        Assert.Throws<InvalidConversationTransitionException>(() => closed.RegisterInbound(T0.AddHours(1)));
        Assert.Throws<InvalidConversationTransitionException>(() => closed.RegisterOutbound(T0.AddHours(1)));
    }

    // ---------- Fechas de mensajes ----------

    [Fact]
    public void RegisterInbound_UpdatesInboundAndLastMessage()
    {
        var conversation = NewConversation().RegisterInbound(T0.AddMinutes(10));

        Assert.Equal(T0.AddMinutes(10), conversation.LastInboundAt);
        Assert.Equal(T0.AddMinutes(10), conversation.LastMessageAt);
    }

    [Fact]
    public void RegisterOutbound_UpdatesOnlyLastMessage()
    {
        var conversation = NewConversation().RegisterOutbound(T0.AddMinutes(5));

        Assert.Equal(T0, conversation.LastInboundAt);
        Assert.Equal(T0.AddMinutes(5), conversation.LastMessageAt);
    }

    [Fact]
    public void RegisterInbound_OutOfOrder_DoesNotMoveDatesBackwards()
    {
        var conversation = NewConversation()
            .RegisterInbound(T0.AddMinutes(10))
            .RegisterInbound(T0.AddMinutes(3)); // llega tarde un mensaje anterior

        Assert.Equal(T0.AddMinutes(10), conversation.LastInboundAt);
        Assert.Equal(T0.AddMinutes(10), conversation.LastMessageAt);
    }

    // ---------- Conversaciones de prueba ----------

    [Fact]
    public void TestConversation_DoesNotGenerateLeadsNorCountUsage()
    {
        var conversation = NewConversation(isTest: true);

        Assert.False(conversation.GeneratesLeads);
        Assert.False(conversation.CountsTowardUsage);
    }

    [Fact]
    public void RealConversation_GeneratesLeadsAndCountsUsage()
    {
        var conversation = NewConversation(isTest: false);

        Assert.True(conversation.GeneratesLeads);
        Assert.True(conversation.CountsTowardUsage);
    }

    // ---------- Ventana de 24 horas ----------

    [Fact]
    public void GetCustomerServiceWindow_UsesLastInbound()
    {
        var conversation = NewConversation();

        Assert.True(conversation.GetCustomerServiceWindow(T0.AddHours(23)).IsOpen);
        Assert.False(conversation.GetCustomerServiceWindow(T0.AddHours(24)).IsOpen);
    }
}
