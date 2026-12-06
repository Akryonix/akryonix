using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

namespace Akryonix.BotIa.Core.Tests.Orchestration;

public class InboundMessageProcessorTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid ChannelId = Guid.NewGuid();
    private static readonly Guid ContactId = Guid.NewGuid();

    // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (dentro de horario).
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    // Domingo 13 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (domingo no configurado).
    private static readonly DateTimeOffset SundayOutOfHours = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private readonly FakeBotConfigRepository _bots = new();
    private readonly FakeConversationRepository _conversations = new();
    private readonly FakeMessageSender _sender = new();
    private readonly FakeLlmProvider _llm = new();
    private readonly FixedTimeProvider _clock = new(MondayInHours);

    private InboundMessageProcessor CreateProcessor() =>
        new(_bots, _conversations, _sender, _llm, _clock);

    private static IncomingTextMessage Message(DateTimeOffset receivedAt, string text = "Hola") =>
        new(TenantId, ChannelId, ContactId, text, receivedAt);

    private static BusinessHours WeekdaysInQuito(BusinessHoursMode mode)
    {
        var range = new[] { TimeRange.Parse("08:00", "18:00") };
        var days = new Dictionary<DayOfWeek, IReadOnlyList<TimeRange>>
        {
            [DayOfWeek.Monday] = range,
            [DayOfWeek.Tuesday] = range,
            [DayOfWeek.Wednesday] = range,
            [DayOfWeek.Thursday] = range,
            [DayOfWeek.Friday] = range,
        };

        return BusinessHours.Create("America/Guayaquil", mode, days, "Atendemos de lunes a viernes de 8:00 a 18:00.");
    }

    private BotConfig AddChannelBot(BusinessHours? hours = null)
    {
        var bot = new BotConfig
        {
            Id = Guid.NewGuid(),
            TenantId = TenantId,
            ChannelId = ChannelId,
            SystemPrompt = "Eres el asistente de Demo Quito.",
            BusinessHours = hours ?? BusinessHours.AlwaysOpen,
        };

        _bots.Bots.Add(bot);
        return bot;
    }

    // ---------- Sin bot ----------

    [Fact]
    public async Task ProcessAsync_NoActiveBot_DoesNotReplyButRecordsConversation()
    {
        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours));

        Assert.Equal(InboundProcessingOutcome.NoActiveBot, result.Outcome);
        Assert.Empty(_sender.Sent);
        Assert.Empty(_llm.Requests);
        Assert.Single(_conversations.Conversations);
        Assert.Null(result.Conversation.BotConfigId);
    }

    // ---------- Respuesta normal ----------

    [Fact]
    public async Task ProcessAsync_InHours_RepliesWithLlmAndAllowsHandoff()
    {
        var bot = AddChannelBot(WeekdaysInQuito(BusinessHoursMode.HandoffOnly));

        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours, "¿Tienen pan integral?"));

        Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
        Assert.True(result.HandoffAllowed);
        Assert.Equal(FakeLlmProvider.ReplyText, result.ReplyText);

        var sent = Assert.Single(_sender.Sent);
        Assert.Equal(FakeLlmProvider.ReplyText, sent.Text);
        Assert.Equal(ContactId, sent.ContactId);

        var request = Assert.Single(_llm.Requests);
        Assert.Equal("¿Tienen pan integral?", request.UserMessage);
        Assert.Equal(bot.SystemPrompt, request.SystemPrompt);
        Assert.Equal(bot.LlmModel, request.Model);

        Assert.Equal(bot.Id, result.Conversation.BotConfigId);
        Assert.NotNull(result.LlmResponse);
    }

    [Fact]
    public async Task ProcessAsync_Replied_RegistersOutboundInConversation()
    {
        AddChannelBot();
        _clock.Now = MondayInHours.AddSeconds(2);

        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours));

        var stored = Assert.Single(_conversations.Conversations);
        Assert.Equal(MondayInHours, stored.LastInboundAt);
        Assert.Equal(MondayInHours.AddSeconds(2), stored.LastMessageAt);
        Assert.Equal(result.Conversation, stored);
    }

    [Fact]
    public async Task ProcessAsync_ExistingOpenConversation_ReusesIt()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        var first = await processor.ProcessAsync(Message(MondayInHours));
        var second = await processor.ProcessAsync(Message(MondayInHours.AddMinutes(5)));

        Assert.Equal(first.Conversation.Id, second.Conversation.Id);
        Assert.Equal(1, _conversations.AddCount);
        Assert.Equal(2, _sender.Sent.Count);
    }

    [Fact]
    public async Task ProcessAsync_AfterClosedConversation_CreatesNewOne()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        var first = await processor.ProcessAsync(Message(MondayInHours));
        await _conversations.UpdateAsync(first.Conversation.Close(), CancellationToken.None);

        var second = await processor.ProcessAsync(Message(MondayInHours.AddHours(1)));

        Assert.NotEqual(first.Conversation.Id, second.Conversation.Id);
        Assert.Equal(2, _conversations.AddCount);
    }

    // ---------- Humano atendiendo ----------

    [Fact]
    public async Task ProcessAsync_ConversationInHuman_BotStaysSilent()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        var first = await processor.ProcessAsync(Message(MondayInHours));
        await _conversations.UpdateAsync(first.Conversation.HandOffToHuman(Guid.NewGuid()), CancellationToken.None);
        _sender.Sent.Clear();

        var result = await processor.ProcessAsync(Message(MondayInHours.AddMinutes(1)));

        Assert.Equal(InboundProcessingOutcome.HumanAttending, result.Outcome);
        Assert.Empty(_sender.Sent);
        Assert.Equal(ConversationStatus.Human, result.Conversation.Status);
        Assert.Equal(MondayInHours.AddMinutes(1), result.Conversation.LastInboundAt);
    }

    // ---------- Fuera de horario ----------

    [Fact]
    public async Task ProcessAsync_OutOfHours_FullMode_SendsOnlyOutOfHoursMessage()
    {
        var hours = WeekdaysInQuito(BusinessHoursMode.Full);
        AddChannelBot(hours);
        _clock.Now = SundayOutOfHours;

        var result = await CreateProcessor().ProcessAsync(Message(SundayOutOfHours));

        Assert.Equal(InboundProcessingOutcome.OutOfHoursMessageSent, result.Outcome);
        Assert.Equal(hours.OutOfHoursMessage, result.ReplyText);
        Assert.Equal(hours.OutOfHoursMessage, Assert.Single(_sender.Sent).Text);
        Assert.Empty(_llm.Requests);
    }

    [Fact]
    public async Task ProcessAsync_OutOfHours_HandoffOnlyMode_RepliesWithoutHandoff()
    {
        AddChannelBot(WeekdaysInQuito(BusinessHoursMode.HandoffOnly));
        _clock.Now = SundayOutOfHours;

        var result = await CreateProcessor().ProcessAsync(Message(SundayOutOfHours));

        Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
        Assert.False(result.HandoffAllowed);
        Assert.Single(_llm.Requests);
    }

    // ---------- Ventana de 24 horas ----------

    [Fact]
    public async Task ProcessAsync_MessageProcessedAfterTwentyFourHours_DoesNotSendFreeForm()
    {
        AddChannelBot();
        _clock.Now = MondayInHours.AddHours(25); // el job se procesó con mucho retraso

        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours));

        Assert.Equal(InboundProcessingOutcome.WindowClosed, result.Outcome);
        Assert.Empty(_sender.Sent);
        Assert.Empty(_llm.Requests);
    }

    // ---------- Conversaciones de prueba ----------

    [Fact]
    public async Task ProcessAsync_TestMessage_CreatesTestConversation()
    {
        AddChannelBot();

        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours) with { IsTest = true });

        Assert.True(result.Conversation.IsTest);
        Assert.False(result.Conversation.CountsTowardUsage);
    }
}
