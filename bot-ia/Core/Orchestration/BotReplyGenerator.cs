using System.Text;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Prepara el contexto habilitado para el bot y solicita una respuesta al proveedor LLM.
/// </summary>
/// <param name="productCatalog">Catálogo activo del negocio.</param>
/// <param name="llmProvider">Proveedor de IA.</param>
/// <param name="fallbackModel">
/// Modelo alternativo del mismo proveedor, o vacío para no usar ninguno. No se guarda en el bot.
/// </param>
/// <param name="generationOptions">Límites temporales opcionales; nulo conserva el flujo sin presupuesto.</param>
/// <param name="generationObserver">Observador diagnóstico opcional.</param>
/// <param name="timeProvider">Fuente de tiempo monotónico.</param>
public sealed class BotReplyGenerator(
    IProductCatalogReader productCatalog,
    ILlmProvider llmProvider,
    string? fallbackModel = null,
    LlmGenerationOptions? generationOptions = null,
    ILlmGenerationObserver? generationObserver = null,
    TimeProvider? timeProvider = null)
{
    private readonly string? _fallbackModel =
        string.IsNullOrWhiteSpace(fallbackModel) ? null : fallbackModel.Trim();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <summary>Genera una respuesta sin historial y sin persistir mensajes ni conversaciones.</summary>
    public Task<LlmResponse> GenerateAsync(
        BotConfig bot,
        string userMessage,
        CancellationToken cancellationToken) =>
        GenerateAsync(bot, userMessage, history: [], cancellationToken);

    /// <summary>
    /// Genera una respuesta teniendo en cuenta los mensajes anteriores de la conversación.
    /// No persiste mensajes ni conversaciones.
    /// Ante un fallo temporal del modelo principal intenta una sola vez con el modelo alternativo,
    /// si hay uno configurado y es distinto.
    /// </summary>
    /// <param name="bot">Bot que responde.</param>
    /// <param name="userMessage">Mensaje actual del cliente.</param>
    /// <param name="history">Mensajes anteriores, del más antiguo al más reciente (sin el actual).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    public async Task<LlmResponse> GenerateAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bot);
        ArgumentNullException.ThrowIfNull(history);

        var systemPrompt = bot.SystemPrompt;
        if (bot.EnabledTools.Catalog)
        {
            var products = await productCatalog.GetActiveByTenantAsync(bot.TenantId, cancellationToken);
            systemPrompt = AppendCatalog(systemPrompt, products);
        }

        var request = new LlmRequest(bot.LlmProvider, bot.LlmModel, systemPrompt, bot.Tone, userMessage)
        {
            History = history,
        };

        return await GenerateRequestAsync(request, cancellationToken);
    }

    internal async Task<LlmResponse> GenerateCommercialAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        CancellationToken cancellationToken)
    {
        var (response, outcome) = await GenerateCommercialOutcomeAsync(
            bot, userMessage, history, DraftPromptState.None, cancellationToken);

        // Esta vía no ejecuta pedidos: una intención de pedido se reemplaza por la aclaración segura.
        return outcome.Intent is null ? response with { Text = outcome.Text! } : response with { Text = CommercialReplyPolicy.ClarificationText };
    }

    internal async Task<(LlmResponse Response, CommercialOutcome Outcome)> GenerateCommercialOutcomeAsync(
        BotConfig bot,
        string userMessage,
        IReadOnlyList<LlmChatTurn> history,
        DraftPromptState draftState,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        IReadOnlyList<Product> products = bot.EnabledTools.Catalog
            ? await productCatalog.GetActiveByTenantAsync(bot.TenantId, cancellationToken)
            : [];
        var policy = new CommercialReplyPolicy(bot.TenantId, products, draftState);
        var request = new LlmRequest(bot.LlmProvider, bot.LlmModel, policy.Instructions, "Neutral", userMessage)
        {
            History = history,
        };

        var response = await GenerateRequestAsync(request, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = policy.Interpret(response.Text);
        return (outcome.Text is null ? response : response with { Text = outcome.Text }, outcome);
    }

    private async Task<LlmResponse> GenerateRequestAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        if (generationOptions is null)
        {
            return await GenerateWithoutBudgetAsync(request, cancellationToken);
        }

        return await GenerateWithinBudgetAsync(request, cancellationToken);
    }

    private async Task<LlmResponse> GenerateWithoutBudgetAsync(
        LlmRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            return await llmProvider.GenerateAsync(request, cancellationToken);
        }
        catch (LlmProviderException exception) when (exception.IsTransient && CanFallBackFrom(request.Model))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await llmProvider.GenerateAsync(request with { Model = _fallbackModel! }, cancellationToken);
        }
    }

    private async Task<LlmResponse> GenerateWithinBudgetAsync(
        LlmRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var correlationId = Guid.NewGuid().ToString("N");
        var generationStartedAt = _timeProvider.GetTimestamp();

        try
        {
            return await InvokeAttemptAsync(
                request, "primary", correlationId, generationStartedAt, cancellationToken);
        }
        catch (LlmProviderException exception) when (exception.IsTransient && CanFallBackFrom(request.Model))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (RemainingBudget(generationStartedAt) <= TimeSpan.Zero)
            {
                Observe(new LlmGenerationEvent(
                    correlationId, "generation_budget_exhausted", null, null,
                    "budget_exhausted", ElapsedMilliseconds(generationStartedAt)));
                throw BudgetExhausted(correlationId, exception);
            }

            return await InvokeAttemptAsync(
                request with { Model = _fallbackModel! },
                "alternative",
                correlationId,
                generationStartedAt,
                cancellationToken);
        }
    }

    private async Task<LlmResponse> InvokeAttemptAsync(
        LlmRequest request,
        string attempt,
        string correlationId,
        long generationStartedAt,
        CancellationToken callerCancellationToken)
    {
        var remainingBudget = RemainingBudget(generationStartedAt);
        if (remainingBudget <= TimeSpan.Zero)
        {
            Observe(new LlmGenerationEvent(
                correlationId, "generation_budget_exhausted", attempt, request.Model,
                "budget_exhausted", ElapsedMilliseconds(generationStartedAt)));
            throw BudgetExhausted(correlationId);
        }

        var timeout = generationOptions!.AttemptTimeout <= remainingBudget
            ? generationOptions.AttemptTimeout
            : remainingBudget;
        var limitedByBudget = timeout == remainingBudget;
        var attemptStartedAt = _timeProvider.GetTimestamp();

        Observe(new LlmGenerationEvent(
            correlationId, "attempt_started", attempt, request.Model, null, 0));

        using var timeoutCancellation = new CancellationTokenSource(timeout, _timeProvider);
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            callerCancellationToken, timeoutCancellation.Token);

        try
        {
            var response = await llmProvider.GenerateAsync(request, linkedCancellation.Token);
            Observe(new LlmGenerationEvent(
                correlationId, "attempt_succeeded", attempt, request.Model, null,
                ElapsedMilliseconds(attemptStartedAt)));
            return response;
        }
        catch (OperationCanceledException) when (callerCancellationToken.IsCancellationRequested)
        {
            Observe(new LlmGenerationEvent(
                correlationId, "attempt_failed", attempt, request.Model,
                "caller_cancellation", ElapsedMilliseconds(attemptStartedAt)));
            throw;
        }
        catch (OperationCanceledException exception)
        {
            var budgetExhausted = limitedByBudget || RemainingBudget(generationStartedAt) <= TimeSpan.Zero;
            Observe(new LlmGenerationEvent(
                correlationId, "attempt_failed", attempt, request.Model,
                "timeout", ElapsedMilliseconds(attemptStartedAt)));

            if (budgetExhausted)
            {
                Observe(new LlmGenerationEvent(
                    correlationId, "generation_budget_exhausted", attempt, request.Model,
                    "budget_exhausted", ElapsedMilliseconds(generationStartedAt)));
            }

            throw new LlmProviderException("El intento de generación agotó el tiempo disponible.", exception)
            {
                IsTransient = true,
                CorrelationId = correlationId,
                FailureCategory = budgetExhausted ? "budget_exhausted" : "timeout",
            };
        }
        catch (LlmProviderException exception)
        {
            var category = exception.IsTransient ? "transient_provider_failure" : "non_transient_provider_failure";
            exception.CorrelationId = correlationId;
            exception.FailureCategory = category;
            Observe(new LlmGenerationEvent(
                correlationId, "attempt_failed", attempt, request.Model,
                category, ElapsedMilliseconds(attemptStartedAt)));
            throw;
        }
    }

    private TimeSpan RemainingBudget(long generationStartedAt) =>
        generationOptions!.GenerationBudget - _timeProvider.GetElapsedTime(generationStartedAt);

    private long ElapsedMilliseconds(long startedAt) =>
        Math.Max(0, (long)_timeProvider.GetElapsedTime(startedAt).TotalMilliseconds);

    private static LlmProviderException BudgetExhausted(
        string correlationId,
        Exception? innerException = null) =>
        new("Se agotó el presupuesto total de generación.", innerException)
        {
            IsTransient = true,
            CorrelationId = correlationId,
            FailureCategory = "budget_exhausted",
        };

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

    private bool CanFallBackFrom(string primaryModel) =>
        _fallbackModel is not null &&
        !string.Equals(_fallbackModel, primaryModel.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string AppendCatalog(string systemPrompt, IReadOnlyList<Product> products)
    {
        if (products.Count == 0)
        {
            return systemPrompt + "\n\nEl catalogo activo no tiene productos disponibles.";
        }

        var context = new StringBuilder(systemPrompt)
            .AppendLine()
            .AppendLine()
            .AppendLine("Catalogo activo del negocio (precios y disponibilidad actuales):");

        foreach (var product in products)
        {
            context.Append("- ")
                .Append(product.Name)
                .Append(" | precio: ")
                .Append(product.Currency)
                .Append(' ')
                .Append(FormatCents(product.PriceCents));

            if (product.ItemType == ProductItemTypes.Service)
            {
                context.AppendLine(" | tipo: servicio");
            }
            else
            {
                context.Append(" | stock: ")
                    .AppendLine(product.StockQuantity.ToString());
            }
        }

        return context.ToString().TrimEnd();
    }

    private static string FormatCents(int cents) => $"{cents / 100}.{cents % 100:00}";
}
