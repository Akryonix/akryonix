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
    /// <summary>Compone una respuesta del piloto sin exponer texto libre del proveedor.</summary>
    public Task<ComposedReply> ComposeCommercialAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken) =>
        ComposeAsync(bot, userMessage, history, cancellationToken, replyGenerator.GenerateCommercialAsync);

    /// <summary>Conserva el diálogo libre del simulador legado.</summary>
    public Task<ComposedReply> ComposeAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken) =>
        ComposeAsync(bot, userMessage, history, cancellationToken, replyGenerator.GenerateAsync);

    private async Task<ComposedReply> ComposeAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken,
        Func<BotConfig, string, IReadOnlyList<LlmChatTurn>, CancellationToken, Task<LlmResponse>> generate)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ArgumentNullException.ThrowIfNull(userMessage);
        ArgumentNullException.ThrowIfNull(history);

        try
        {
            var response = await generate(bot, userMessage, history, cancellationToken);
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
