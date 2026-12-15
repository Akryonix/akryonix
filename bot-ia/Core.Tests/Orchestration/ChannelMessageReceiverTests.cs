using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class ChannelMessageReceiverTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ChannelId = Guid.NewGuid();
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeContactRepository _contacts = new();
    private readonly FakeBotConfigRepository _bots = new();
    private readonly FakeConversationRepository _conversations = new();
    private readonly FakeMessageRepository _messages = new();
    private readonly FakeMessageSender _sender = new();
    private readonly FakeProductCatalogReader _products = new();

    public ChannelMessageReceiverTests()
    {
        _bots.Bots.Add(new BotConfig
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ChannelId = ChannelId,
            SystemPrompt = "Eres el asistente de prueba.",
        });
    }

    private ChannelMessageReceiver CreateReceiver() =>
        new(_contacts, new InboundMessageProcessor(
            _bots,
            _conversations,
            _messages,
            _sender,
            new BotReplyGenerator(_products, new FakeLlmProvider()),
            new FixedTimeProvider(MondayInHours)));

    private static IncomingChannelTextMessage Message(
        string externalUserId = "593991234567",
        string? profileName = "Ana",
        string? externalMessageId = null) =>
        new(TenantId, ChannelId, externalUserId, profileName, Phone: null, "Hola", externalMessageId, MondayInHours);

    [Fact]
    public async Task ReceiveAsync_NewCustomer_CreatesContactAndReplies()
    {
        var result = await CreateReceiver().ReceiveAsync(Message());

        var contact = Assert.Single(_contacts.Contacts);
        Assert.Equal("593991234567", contact.ExternalUserId);
        Assert.Equal("Ana", contact.FullName);
        Assert.Equal(contact.Id, result.Conversation.ContactId);
        Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
    }

    [Fact]
    public async Task ReceiveAsync_SameCustomerTwice_ReusesContactAndConversation()
    {
        var receiver = CreateReceiver();

        var first = await receiver.ReceiveAsync(Message());
        var second = await receiver.ReceiveAsync(Message());

        Assert.Single(_contacts.Contacts);
        Assert.Equal(first.Conversation.Id, second.Conversation.Id);
    }

    [Fact]
    public async Task ReceiveAsync_DifferentCustomers_CreatesOneContactEach()
    {
        var receiver = CreateReceiver();

        await receiver.ReceiveAsync(Message("593991111111"));
        await receiver.ReceiveAsync(Message("584121111111"));

        Assert.Equal(2, _contacts.Contacts.Count);
    }

    [Fact]
    public async Task ReceiveAsync_BlankProfileName_KeepsThePreviousName()
    {
        var receiver = CreateReceiver();

        await receiver.ReceiveAsync(Message(profileName: "Ana"));
        await receiver.ReceiveAsync(Message(profileName: "   "));

        Assert.Equal("Ana", Assert.Single(_contacts.Contacts).FullName);
    }

    [Fact]
    public async Task ReceiveAsync_VeryLongProfileName_IsTrimmedToColumnLength()
    {
        await CreateReceiver().ReceiveAsync(Message(profileName: new string('a', 300)));

        Assert.Equal(ChannelMessageReceiver.MaxFullNameLength, Assert.Single(_contacts.Contacts).FullName!.Length);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ReceiveAsync_WithoutExternalUserId_Throws(string externalUserId)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => CreateReceiver().ReceiveAsync(Message(externalUserId)));
    }

    [Fact]
    public async Task ReceiveAsync_PassesTheExternalMessageIdForDuplicates()
    {
        var receiver = CreateReceiver();

        await receiver.ReceiveAsync(Message(externalMessageId: "wamid.1"));
        var second = await receiver.ReceiveAsync(Message(externalMessageId: "wamid.1"));

        Assert.Equal(InboundProcessingOutcome.Duplicate, second.Outcome);
        Assert.Single(_sender.Sent);
    }
}
