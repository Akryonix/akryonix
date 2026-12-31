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
    /// <summary>
    /// Genera la respuesta comercial interpretando el mensaje: devuelve una respuesta final o una intención de
    /// pedido para que el backend la ejecute y redacte el resultado real. Ante fallas del modelo conserva la
    /// respuesta predefinida técnica (sin intención).
    /// </summary>
    public async Task<ComposedCommercial> ComposeCommercialIntentAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        DraftPromptState draftState,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ArgumentNullException.ThrowIfNull(userMessage);
        ArgumentNullException.ThrowIfNull(history);

        try
        {
            var (response, outcome) = await replyGenerator.GenerateCommercialOutcomeAsync(
                bot, userMessage, history, draftState, cancellationToken);
            return outcome.Intent is null
                ? new ComposedCommercial(new ComposedReply(response.Text, MessageSenderType.Bot, response), null, response)
                : new ComposedCommercial(null, outcome.Intent, response);
        }
        catch (LlmProviderException exception)
        {
            ObserveFallback(exception);
            return new ComposedCommercial(
                new ComposedReply(PredefinedReplies.LlmFailure, MessageSenderType.System, null), null, null);
        }
    }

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
            ObserveFallback(exception);
            return new ComposedReply(PredefinedReplies.LlmFailure, MessageSenderType.System, null);
        }
    }

    private void ObserveFallback(LlmProviderException exception) =>
        Observe(new LlmGenerationEvent(
            exception.CorrelationId ?? Guid.NewGuid().ToString("N"),
            "predefined_response_activated",
            null,
            null,
            exception.FailureCategory ?? "provider_failure",
            0));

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
