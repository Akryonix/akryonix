using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Messages;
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
    private readonly FakeMessageRepository _messages = new();
    private readonly FakeLlmProvider _llm = new();
    private readonly FakeProductCatalogReader _products = new();
    private readonly FixedTimeProvider _clock = new(MondayInHours);

    private const string FallbackModel = "modelo-alternativo";

    private static LlmProviderException TransientFailure() => new("No disponible.") { IsTransient = true };

    private InboundMessageProcessor CreateProcessor(
        string? fallbackModel = null,
        LlmGenerationOptions? generationOptions = null,
        ILlmGenerationObserver? generationObserver = null,
        TimeProvider? generationTimeProvider = null) =>
        new(
            _bots,
            _conversations,
            _messages,
            _sender,
            new BotReplyGenerator(
                _products,
                _llm,
                fallbackModel,
                generationOptions,
                generationObserver,
                generationTimeProvider ?? TimeProvider.System),
            _clock,
            generationObserver);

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
            EnabledTools = new EnabledTools(Catalog: false, Leads: true, Faq: true, Handoff: true),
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
    public async Task ProcessAsync_LlmProviderFails_SendsAndStoresExactlyOneFallbackWithoutTokens()
    {
        const string fallback =
            "Lo sentimos, en este momento tenemos una dificultad técnica. Por favor, inténtalo nuevamente en unos minutos.";
        AddChannelBot();
        _llm.ExceptionToThrow = new LlmProviderException("Gemini no está disponible.");
        _clock.Now = MondayInHours.AddSeconds(2);

        var result = await CreateProcessor().ProcessAsync(Message(MondayInHours));

        Assert.Equal(InboundProcessingOutcome.Replied, result.Outcome);
        Assert.Equal(fallback, result.ReplyText);
        Assert.Null(result.LlmResponse);
        Assert.Single(_llm.Requests);
        Assert.Equal(fallback, Assert.Single(_sender.Sent).Text);

        var reply = Assert.Single(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
        Assert.Equal(MessageSenderType.System, reply.SenderType);
        Assert.Equal(fallback, reply.Content);
        Assert.Equal(0, reply.InputTokens);
        Assert.Equal(0, reply.OutputTokens);
    }

    [Fact]
    public async Task ProcessAsync_CallerCancelsDuringLlmGeneration_PropagatesCancellationWithoutFallback()
    {
        AddChannelBot();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        _llm.ExceptionToThrow = new OperationCanceledException(cancellation.Token);

        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateProcessor().ProcessAsync(Message(MondayInHours), cancellation.Token));

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Single(_llm.Requests);
        Assert.Empty(_sender.Sent);
        Assert.DoesNotContain(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
    }

    [Fact]
    public async Task ProcessAsync_TelegramDeliveryFails_PropagatesFailureWithoutPersistingSuccessfulDelivery()
    {
        AddChannelBot();
        _sender.ExceptionToThrow = new InvalidOperationException("Telegram no pudo entregar el mensaje.");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateProcessor().ProcessAsync(Message(MondayInHours)));

        Assert.Contains("Telegram", exception.Message);
        Assert.Single(_llm.Requests);
        Assert.Empty(_sender.Sent);
        Assert.DoesNotContain(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
    }

    [Fact]
    public async Task ProcessAsync_FallbackModelSucceeds_SendsAndStoresOneBotReplyWithItsTokens()
    {
        AddChannelBot();
        _llm.FailuresInOrder.Enqueue(TransientFailure());

        var result = await CreateProcessor(FallbackModel).ProcessAsync(Message(MondayInHours));

        Assert.Equal(2, _llm.Requests.Count);
        Assert.Equal(FakeLlmProvider.ReplyText, Assert.Single(_sender.Sent).Text);
        Assert.NotNull(result.LlmResponse);

        var reply = Assert.Single(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
        Assert.Equal(MessageSenderType.Bot, reply.SenderType);
        Assert.Equal(120, reply.InputTokens);
        Assert.Equal(30, reply.OutputTokens);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task ProcessAsync_BothModelsFail_SendsPredefinedResponseOnce(
        bool primaryIsTransient, bool fallbackIsTransient)
    {
        AddChannelBot();
        _llm.FailuresInOrder.Enqueue(new LlmProviderException("Primero") { IsTransient = primaryIsTransient });
        _llm.FailuresInOrder.Enqueue(new LlmProviderException("Segundo") { IsTransient = fallbackIsTransient });

        var result = await CreateProcessor(FallbackModel).ProcessAsync(Message(MondayInHours));

        Assert.Equal(2, _llm.Requests.Count);
        Assert.Null(result.LlmResponse);
        Assert.Equal(result.ReplyText, Assert.Single(_sender.Sent).Text);
        Assert.StartsWith("Lo sentimos", result.ReplyText);

        var reply = Assert.Single(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
        Assert.Equal(MessageSenderType.System, reply.SenderType);
        Assert.Equal(0, reply.InputTokens);
        Assert.Equal(0, reply.OutputTokens);
    }

    [Fact]
    public async Task ProcessAsync_NonTransientFailure_SendsPredefinedResponseWithoutCallingFallback()
    {
        AddChannelBot();
        _llm.ExceptionToThrow = new LlmProviderException("Solicitud inválida.");

        var result = await CreateProcessor(FallbackModel).ProcessAsync(Message(MondayInHours));

        Assert.Single(_llm.Requests);
        Assert.StartsWith("Lo sentimos", result.ReplyText);
        Assert.Single(_sender.Sent);
    }

    [Fact]
    public async Task ProcessAsync_CallerCancelsDuringFallbackAttempt_PropagatesCancellationWithoutReply()
    {
        AddChannelBot();
        using var cancellation = new CancellationTokenSource();
        _llm.FailuresInOrder.Enqueue(TransientFailure());
        _llm.FailuresInOrder.Enqueue(new OperationCanceledException(cancellation.Token));
        _llm.OnRequest = request =>
        {
            if (request.Model == FallbackModel)
            {
                cancellation.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateProcessor(FallbackModel).ProcessAsync(Message(MondayInHours), cancellation.Token));

        Assert.Equal(2, _llm.Requests.Count);
        Assert.Empty(_sender.Sent);
        Assert.DoesNotContain(_messages.Messages, stored => stored.Direction == MessageDirection.Outbound);
    }

    [Fact]
    public async Task ProcessAsync_DeliveryFailsWithFallbackConfigured_DoesNotCallLlmAgain()
    {
        AddChannelBot();
        _sender.ExceptionToThrow = new InvalidOperationException("Telegram no pudo entregar el mensaje.");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateProcessor(FallbackModel).ProcessAsync(Message(MondayInHours)));

        Assert.Single(_llm.Requests);
    }

    [Fact]
    public async Task ProcessAsync_GenerationBudgetExhausted_SendsFallbackAndRecordsActivationOnce()
    {
        AddChannelBot();
        var timeProvider = new ManualTimeProvider();
        var attempt = 0;
        _llm.GenerateAsyncHandler = async (_, cancellationToken) =>
        {
            attempt++;
            timeProvider.Advance(TimeSpan.FromMilliseconds(attempt == 1 ? 35 : 20));
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new LlmResponse("No se alcanza", 0, 0);
        };
        var observer = new FakeLlmGenerationObserver();
        var options = LlmGenerationOptions.Create(
            TimeSpan.FromMilliseconds(35),
            TimeSpan.FromMilliseconds(55));

        var result = await CreateProcessor(FallbackModel, options, observer, timeProvider)
            .ProcessAsync(Message(MondayInHours));

        Assert.Equal(2, _llm.Requests.Count);
        Assert.StartsWith("Lo sentimos", result.ReplyText);
        Assert.Single(_sender.Sent);
        Assert.Single(observer.Events, item => item.EventType == "generation_budget_exhausted");
        Assert.Single(observer.Events, item => item.EventType == "predefined_response_activated");
        Assert.Equal(
            observer.Events[0].CorrelationId,
            observer.Events.Single(item => item.EventType == "predefined_response_activated").CorrelationId);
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

    // ---------- Mensajes guardados ----------

    [Fact]
    public async Task ProcessAsync_Replied_StoresInboundAndBotReplyWithTokens()
    {
        AddChannelBot();
        _clock.Now = MondayInHours.AddSeconds(2);

        var result = await CreateProcessor().ProcessAsync(
            Message(MondayInHours, "¿Tienen pan integral?") with { ExternalMessageId = "wamid.1" });

        Assert.Equal(2, _messages.Messages.Count);

        var inbound = _messages.Messages[0];
        Assert.Equal(MessageDirection.Inbound, inbound.Direction);
        Assert.Equal(MessageSenderType.Contact, inbound.SenderType);
        Assert.Equal("¿Tienen pan integral?", inbound.Content);
        Assert.Equal("wamid.1", inbound.ExternalMessageId);
        Assert.Equal(MessageStatus.Received, inbound.Status);
        Assert.Equal(MondayInHours, inbound.CreatedAt);
        Assert.Equal(result.Conversation.Id, inbound.ConversationId);

        var reply = _messages.Messages[1];
        Assert.Equal(MessageDirection.Outbound, reply.Direction);
        Assert.Equal(MessageSenderType.Bot, reply.SenderType);
        Assert.Equal(FakeLlmProvider.ReplyText, reply.Content);
        Assert.Equal(MessageStatus.Sent, reply.Status);
        Assert.Equal(120, reply.InputTokens);
        Assert.Equal(30, reply.OutputTokens);
        Assert.Equal(MondayInHours.AddSeconds(2), reply.CreatedAt);
    }

    [Fact]
    public async Task ProcessAsync_OutOfHoursFullMode_StoresSystemMessage()
    {
        AddChannelBot(WeekdaysInQuito(BusinessHoursMode.Full));
        _clock.Now = SundayOutOfHours;

        await CreateProcessor().ProcessAsync(Message(SundayOutOfHours));

        var reply = Assert.Single(_messages.Messages, m => m.Direction == MessageDirection.Outbound);
        Assert.Equal(MessageSenderType.System, reply.SenderType);
        Assert.Equal(0, reply.InputTokens);
    }

    [Fact]
    public async Task ProcessAsync_HumanAttending_StoresOnlyTheInboundMessage()
    {
        AddChannelBot();
        var processor = CreateProcessor();
        var first = await processor.ProcessAsync(Message(MondayInHours));
        await _conversations.UpdateAsync(first.Conversation.HandOffToHuman(Guid.NewGuid()), CancellationToken.None);
        _messages.Messages.Clear();

        await processor.ProcessAsync(Message(MondayInHours.AddMinutes(1), "Necesito ayuda"));

        var stored = Assert.Single(_messages.Messages);
        Assert.Equal(MessageDirection.Inbound, stored.Direction);
        Assert.Equal("Necesito ayuda", stored.Content);
    }

    [Fact]
    public async Task ProcessAsync_NoActiveBot_StillStoresTheInboundMessage()
    {
        await CreateProcessor().ProcessAsync(Message(MondayInHours));

        var stored = Assert.Single(_messages.Messages);
        Assert.Equal(MessageDirection.Inbound, stored.Direction);
    }

    [Fact]
    public async Task ProcessAsync_SameExternalIdTwice_SecondIsDuplicateAndIgnored()
    {
        AddChannelBot();
        var processor = CreateProcessor();
        var message = Message(MondayInHours) with { ExternalMessageId = "wamid.repetido" };

        var first = await processor.ProcessAsync(message);
        var second = await processor.ProcessAsync(message);

        Assert.Equal(InboundProcessingOutcome.Replied, first.Outcome);
        Assert.Equal(InboundProcessingOutcome.Duplicate, second.Outcome);
        Assert.Equal(first.Conversation.Id, second.Conversation.Id);
        Assert.Single(_sender.Sent);
        Assert.Equal(2, _messages.Messages.Count); // entrante + respuesta, una sola vez
    }

    [Fact]
    public async Task ProcessAsync_WithoutExternalId_DoesNotTreatMessagesAsDuplicates()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        await processor.ProcessAsync(Message(MondayInHours, "Hola"));
        var second = await processor.ProcessAsync(Message(MondayInHours.AddMinutes(1), "Hola"));

        Assert.Equal(InboundProcessingOutcome.Replied, second.Outcome);
        Assert.Equal(4, _messages.Messages.Count);
    }

    // ---------- Memoria de conversación ----------

    [Fact]
    public async Task ProcessAsync_FirstMessage_SendsEmptyHistory()
    {
        AddChannelBot();

        await CreateProcessor().ProcessAsync(Message(MondayInHours, "Hola"));

        Assert.Empty(Assert.Single(_llm.Requests).History);
    }

    [Fact]
    public async Task ProcessAsync_SecondMessage_SendsPreviousTurnsWithoutTheCurrentMessage()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        _clock.Now = MondayInHours.AddSeconds(2);
        await processor.ProcessAsync(Message(MondayInHours, "¿Tienen pan integral?"));

        _clock.Now = MondayInHours.AddMinutes(1).AddSeconds(2);
        await processor.ProcessAsync(Message(MondayInHours.AddMinutes(1), "¿Y cuánto cuesta?"));

        var request = _llm.Requests[^1];
        Assert.Equal("¿Y cuánto cuesta?", request.UserMessage);
        Assert.Equal(
            new[]
            {
                new LlmChatTurn(LlmChatRole.User, "¿Tienen pan integral?"),
                new LlmChatTurn(LlmChatRole.Assistant, FakeLlmProvider.ReplyText),
            },
            request.History);
    }

    [Fact]
    public async Task ProcessAsync_NewConversationAfterClosing_DoesNotCarryOldHistory()
    {
        AddChannelBot();
        var processor = CreateProcessor();
        var first = await processor.ProcessAsync(Message(MondayInHours, "Mensaje viejo"));
        await _conversations.UpdateAsync(first.Conversation.Close(), CancellationToken.None);

        await processor.ProcessAsync(Message(MondayInHours.AddHours(1), "Mensaje nuevo"));

        Assert.Empty(_llm.Requests[^1].History);
    }

    [Fact]
    public async Task ProcessAsync_LongConversation_SendsOnlyTheLastMessagesAsHistory()
    {
        AddChannelBot();
        var processor = CreateProcessor();

        for (var i = 1; i <= 15; i++)
        {
            var receivedAt = MondayInHours.AddMinutes(i);
            _clock.Now = receivedAt.AddSeconds(2);
            await processor.ProcessAsync(Message(receivedAt, $"Pregunta {i}"));
        }

        var request = _llm.Requests[^1];
        Assert.Equal("Pregunta 15", request.UserMessage);
        Assert.Equal(ConversationHistory.MaxMessages, request.History.Count);
        Assert.Equal(new LlmChatTurn(LlmChatRole.User, "Pregunta 5"), request.History[0]);
        Assert.Equal(new LlmChatTurn(LlmChatRole.Assistant, FakeLlmProvider.ReplyText), request.History[^1]);
    }
}
