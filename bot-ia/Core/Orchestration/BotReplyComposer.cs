using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Genera la respuesta del bot con <see cref="BotReplyGenerator"/> y, si ningún modelo pudo responder,
/// devuelve la respuesta predefinida (<see cref="PredefinedReplies.LlmFailure"/>). La cancelación y los
/// errores que no son del proveedor se propagan sin convertirse en respuesta.
/// </summary>
public sealed class BotReplyComposer(
    BotReplyGenerator replyGenerator,
    ILlmGenerationObserver? generationObserver = null)
{
    public async Task<ComposedReply> ComposeAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ArgumentNullException.ThrowIfNull(userMessage);
        ArgumentNullException.ThrowIfNull(history);

        try
        {
            var response = await replyGenerator.GenerateAsync(bot, userMessage, history, cancellationToken);
            return new ComposedReply(response.Text, MessageSenderType.Bot, response);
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
            return new ComposedReply(PredefinedReplies.LlmFailure, MessageSenderType.System, null);
        }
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
}
