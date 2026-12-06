using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Tests.Conversations;

public class InboundConversationResolverTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ChannelId = Guid.NewGuid();
    private static readonly Guid ContactId = Guid.NewGuid();
    private static readonly Guid BotConfigId = Guid.NewGuid();
    private static readonly DateTimeOffset T0 = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private static InboundMessage Message(DateTimeOffset receivedAt) =>
        new(TenantId, ChannelId, ContactId, receivedAt);

    private static Conversation Existing() =>
        Conversation.StartFromInbound(Guid.NewGuid(), TenantId, ChannelId, ContactId, BotConfigId, isTest: false, T0);

    [Fact]
    public void Resolve_WithoutPreviousConversation_CreatesNewInBot()
    {
        var newId = Guid.NewGuid();

        var result = InboundConversationResolver.Resolve(Message(T0), latestConversation: null, newId, BotConfigId);

        Assert.True(result.IsNew);
        Assert.Equal(newId, result.Conversation.Id);
        Assert.Equal(ConversationStatus.Bot, result.Conversation.Status);
        Assert.Equal(BotConfigId, result.Conversation.BotConfigId);
        Assert.Equal(T0, result.Conversation.LastInboundAt);
    }

    [Fact]
    public void Resolve_WithOpenConversation_AppendsToIt()
    {
        var existing = Existing();

        var result = InboundConversationResolver.Resolve(Message(T0.AddMinutes(5)), existing, Guid.NewGuid(), BotConfigId);

        Assert.False(result.IsNew);
        Assert.Equal(existing.Id, result.Conversation.Id);
        Assert.Equal(T0.AddMinutes(5), result.Conversation.LastInboundAt);
    }

    [Fact]
    public void Resolve_WithConversationInHuman_KeepsItInHuman()
    {
        var existing = Existing().HandOffToHuman(Guid.NewGuid());

        var result = InboundConversationResolver.Resolve(Message(T0.AddMinutes(5)), existing, Guid.NewGuid(), BotConfigId);

        Assert.False(result.IsNew);
        Assert.Equal(ConversationStatus.Human, result.Conversation.Status);
        Assert.False(result.Conversation.BotCanRespond);
    }

    [Fact]
    public void Resolve_WithClosedConversation_CreatesNewOneAndDoesNotReopen()
    {
        var closed = Existing().Close();
        var newId = Guid.NewGuid();

        var result = InboundConversationResolver.Resolve(Message(T0.AddDays(1)), closed, newId, BotConfigId);

        Assert.True(result.IsNew);
        Assert.Equal(newId, result.Conversation.Id);
        Assert.NotEqual(closed.Id, result.Conversation.Id);
        Assert.Equal(ConversationStatus.Bot, result.Conversation.Status);
    }

    [Fact]
    public void Resolve_NewTestConversation_IsMarkedAsTest()
    {
        var result = InboundConversationResolver.Resolve(Message(T0), null, Guid.NewGuid(), BotConfigId, isTest: true);

        Assert.True(result.Conversation.IsTest);
        Assert.False(result.Conversation.GeneratesLeads);
    }

    [Fact]
    public void Resolve_ConversationFromAnotherContact_Throws()
    {
        var otherContact = Conversation.StartFromInbound(
            Guid.NewGuid(), TenantId, ChannelId, Guid.NewGuid(), BotConfigId, isTest: false, T0);

        Assert.Throws<ArgumentException>(
            () => InboundConversationResolver.Resolve(Message(T0), otherContact, Guid.NewGuid(), BotConfigId));
    }

    [Fact]
    public void Resolve_ConversationFromAnotherTenant_Throws()
    {
        var otherTenant = Conversation.StartFromInbound(
            Guid.NewGuid(), Guid.NewGuid(), ChannelId, ContactId, BotConfigId, isTest: false, T0);

        Assert.Throws<ArgumentException>(
            () => InboundConversationResolver.Resolve(Message(T0), otherTenant, Guid.NewGuid(), BotConfigId));
    }
}
