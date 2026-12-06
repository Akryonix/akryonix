using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Orquesta el procesamiento de un mensaje de texto entrante:
/// <list type="number">
///   <item>Elige el bot (del canal o por defecto del tenant).</item>
///   <item>Ubica la conversación (la abierta o una nueva) y la guarda.</item>
///   <item>Si la atiende un humano, el bot no responde.</item>
///   <item>Aplica el horario: responder, responder sin traspaso o enviar el mensaje de fuera de horario.</item>
///   <item>Verifica la ventana de 24 horas antes de enviar un mensaje libre.</item>
///   <item>Consulta a la IA, envía la respuesta y la registra en la conversación.</item>
/// </list>
/// <para>
/// Pendiente (AGENTS.md §7): reglas de traspaso a humano y detección de leads.
/// Todavía no usa <see cref="EnabledTools"/> (catálogo y FAQ) para armar el contexto de la IA.
/// </para>
/// </summary>
public sealed class InboundMessageProcessor(
    IBotConfigRepository botConfigRepository,
    IConversationRepository conversationRepository,
    IMessageSender messageSender,
    ILlmProvider llmProvider,
    TimeProvider timeProvider)
{
    public async Task<InboundProcessingResult> ProcessAsync(
        IncomingTextMessage message,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        // 1. Elegir el bot.
        var bots = await botConfigRepository.GetActiveByTenantAsync(message.TenantId, cancellationToken);
        var bot = BotConfigSelector.Select(bots, message.TenantId, message.ChannelId);

        // 2. Ubicar la conversación y guardarla con el mensaje entrante.
        var conversation = await ResolveConversationAsync(message, bot, cancellationToken);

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
            conversation = await SendAndRegisterAsync(conversation, outOfHoursMessage, cancellationToken);

            return new InboundProcessingResult(
                InboundProcessingOutcome.OutOfHoursMessageSent, conversation, ReplyText: outOfHoursMessage);
        }

        // 6. Responder con IA.
        var llmResponse = await llmProvider.GenerateAsync(
            new LlmRequest(bot.LlmProvider, bot.LlmModel, bot.SystemPrompt, bot.Tone, message.Text),
            cancellationToken);

        conversation = await SendAndRegisterAsync(conversation, llmResponse.Text, cancellationToken);

        return new InboundProcessingResult(
            InboundProcessingOutcome.Replied,
            conversation,
            ReplyText: llmResponse.Text,
            HandoffAllowed: action == AvailabilityAction.RespondNormally,
            LlmResponse: llmResponse);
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

    private async Task<Conversation> SendAndRegisterAsync(
        Conversation conversation,
        string text,
        CancellationToken cancellationToken)
    {
        await messageSender.SendTextAsync(
            new OutboundTextMessage(
                conversation.TenantId, conversation.ChannelId, conversation.Id, conversation.ContactId, text),
            cancellationToken);

        var updated = conversation.RegisterOutbound(timeProvider.GetUtcNow());
        await conversationRepository.UpdateAsync(updated, cancellationToken);

        return updated;
    }
}
