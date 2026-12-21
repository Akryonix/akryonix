using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Orquesta el procesamiento de un mensaje de texto entrante:
/// <list type="number">
///   <item>Descarta duplicados (mismo id externo ya guardado).</item>
///   <item>Elige el bot (del canal o por defecto del tenant).</item>
///   <item>Ubica la conversación (la abierta o una nueva), la guarda y guarda el mensaje del cliente.</item>
///   <item>Si la atiende un humano, el bot no responde.</item>
///   <item>Verifica la ventana de 24 horas antes de enviar un mensaje libre.</item>
///   <item>Aplica el horario: responder, responder sin traspaso o enviar el mensaje de fuera de horario.</item>
///   <item>Consulta a la IA con los últimos mensajes de la conversación como historial, envía la
///   respuesta y la guarda con sus tokens.</item>
/// </list>
/// <para>
/// Pendiente (AGENTS.md §7): reglas de traspaso a humano y detección de leads.
/// Todavía no usa FAQ para armar el contexto ni calcula el costo de la IA
/// (<c>estimated_cost_micros</c> queda en 0).
/// </para>
/// </summary>
public sealed class InboundMessageProcessor(
    IBotConfigRepository botConfigRepository,
    IConversationRepository conversationRepository,
    IMessageRepository messageRepository,
    IMessageSender messageSender,
    BotReplyGenerator replyGenerator,
    TimeProvider timeProvider,
    ILlmGenerationObserver? generationObserver = null)
{
    private const string LlmFailureFallbackMessage =
        "Lo sentimos, en este momento tenemos una dificultad técnica. Por favor, inténtalo nuevamente en unos minutos.";

    public async Task<InboundProcessingResult> ProcessAsync(
        IncomingTextMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // 0. Duplicados: el canal puede reenviar el mismo mensaje.
        if (message.ExternalMessageId is { } externalId &&
            await messageRepository.ExistsByExternalIdAsync(message.TenantId, externalId, cancellationToken))
        {
            return await DuplicateAsync(message, cancellationToken);
        }

        // 1. Elegir el bot.
        var bots = await botConfigRepository.GetActiveByTenantAsync(message.TenantId, cancellationToken);
        var bot = BotConfigSelector.Select(bots, message.TenantId, message.ChannelId);

        // 2. Ubicar la conversación, guardarla y guardar el mensaje del cliente.
        var conversation = await ResolveConversationAsync(message, bot, cancellationToken);

        var inbound = Message.InboundText(
            Guid.CreateVersion7(),
            conversation.TenantId,
            conversation.Id,
            message.Text,
            message.ExternalMessageId,
            message.ReceivedAt);

        var inboundStored = await messageRepository.AddAsync(inbound, cancellationToken);

        if (!inboundStored)
        {
            // Otro proceso guardó el mismo mensaje entre la verificación y este punto.
            return new InboundProcessingResult(InboundProcessingOutcome.Duplicate, conversation);
        }

        if (bot is null)
        {
            return new InboundProcessingResult(InboundProcessingOutcome.NoActiveBot, conversation);
        }

        // 3. Si la atiende un humano, el bot no responde.
        if (!conversation.BotCanRespond)
        {
            return new InboundProcessingResult(InboundProcessingOutcome.HumanAttending, conversation);
        }

        var now = timeProvider.GetUtcNow();

        // 4. Ventana de 24 horas: sin ella no se puede enviar un mensaje libre.
        if (!conversation.GetCustomerServiceWindow(now).IsOpen)
        {
            return new InboundProcessingResult(InboundProcessingOutcome.WindowClosed, conversation);
        }

        // 5. Horario del negocio.
        var action = bot.BusinessHours.GetActionAt(now);

        if (action == AvailabilityAction.SendOutOfHoursMessage)
        {
            var outOfHoursMessage = bot.BusinessHours.OutOfHoursMessage!;
            conversation = await SendAndStoreAsync(
                conversation, outOfHoursMessage, MessageSenderType.System, llmResponse: null, cancellationToken);

            return new InboundProcessingResult(
                InboundProcessingOutcome.OutOfHoursMessageSent, conversation, ReplyText: outOfHoursMessage);
        }

        // 6. Responder con IA, con los mensajes anteriores de la conversación como historial.
        var history = await LoadHistoryAsync(conversation, inbound.Id, cancellationToken);
        LlmResponse? llmResponse;
        string replyText;
        MessageSenderType senderType;

        try
        {
            llmResponse = await replyGenerator.GenerateAsync(bot, message.Text, history, cancellationToken);
            replyText = llmResponse.Text;
            senderType = MessageSenderType.Bot;
        }
        catch (LlmProviderException exception)
        {
            Observe(new LlmGenerationEvent(
                exception.CorrelationId ?? Guid.NewGuid().ToString("N"),
                "predefined_response_activated",
                null,
                null,
                exception.FailureCategory ?? "provider_failure",
                0));
            llmResponse = null;
            replyText = LlmFailureFallbackMessage;
            senderType = MessageSenderType.System;
        }

        conversation = await SendAndStoreAsync(
            conversation, replyText, senderType, llmResponse, cancellationToken);

        return new InboundProcessingResult(
            InboundProcessingOutcome.Replied,
            conversation,
            ReplyText: replyText,
            HandoffAllowed: action == AvailabilityAction.RespondNormally,
            LlmResponse: llmResponse);
    }

    private void Observe(LlmGenerationEvent generationEvent)
    {
        try
        {
            generationObserver?.Observe(generationEvent);
        }
        catch (Exception)
        {
            // La observabilidad nunca altera el resultado para el cliente.
        }
    }

    /// <summary>
    /// Lee los últimos mensajes de la conversación, sin el mensaje que se está respondiendo.
    /// Se pide uno más del máximo porque el mensaje actual ya está guardado.
    /// </summary>
    private async Task<IReadOnlyList<LlmChatTurn>> LoadHistoryAsync(
        Conversation conversation,
        Guid currentMessageId,
        CancellationToken cancellationToken)
    {
        var recent = await messageRepository.ListRecentByConversationAsync(
            conversation.TenantId, conversation.Id, ConversationHistory.MaxMessages + 1, cancellationToken);

        return ConversationHistory.ToTurns(recent.Where(stored => stored.Id != currentMessageId));
    }

    private async Task<InboundProcessingResult> DuplicateAsync(
        IncomingTextMessage message,
        CancellationToken cancellationToken)
    {
        var conversation = await conversationRepository.GetLatestAsync(
                message.TenantId, message.ChannelId, message.ContactId, cancellationToken)
            ?? throw new InvalidOperationException(
                "Hay un mensaje guardado con ese id externo pero el contacto no tiene conversaciones.");

        return new InboundProcessingResult(InboundProcessingOutcome.Duplicate, conversation);
    }

    private async Task<Conversation> ResolveConversationAsync(
        IncomingTextMessage message,
        BotConfig? bot,
        CancellationToken cancellationToken)
    {
        var latest = await conversationRepository.GetLatestAsync(
            message.TenantId, message.ChannelId, message.ContactId, cancellationToken);

        var result = InboundConversationResolver.Resolve(
            new InboundMessage(message.TenantId, message.ChannelId, message.ContactId, message.ReceivedAt),
            latest,
            newConversationId: Guid.CreateVersion7(),
            botConfigId: bot?.Id,
            isTest: message.IsTest);

        if (result.IsNew)
        {
            await conversationRepository.AddAsync(result.Conversation, cancellationToken);
        }
        else
        {
            await conversationRepository.UpdateAsync(result.Conversation, cancellationToken);
        }

        return result.Conversation;
    }

    private async Task<Conversation> SendAndStoreAsync(
        Conversation conversation,
        string text,
        MessageSenderType senderType,
        LlmResponse? llmResponse,
        CancellationToken cancellationToken)
    {
        await messageSender.SendTextAsync(
            new OutboundTextMessage(
                conversation.TenantId, conversation.ChannelId, conversation.Id, conversation.ContactId, text),
            cancellationToken);

        var sentAt = timeProvider.GetUtcNow();

        await messageRepository.AddAsync(
            Message.OutboundText(
                Guid.CreateVersion7(), conversation.TenantId, conversation.Id, senderType, text, sentAt, llmResponse),
            cancellationToken);

        var updated = conversation.RegisterOutbound(sentAt);
        await conversationRepository.UpdateAsync(updated, cancellationToken);

        return updated;
    }
}
