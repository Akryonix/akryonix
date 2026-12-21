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
public sealed class BotReplyGenerator(
    IProductCatalogReader productCatalog,
    ILlmProvider llmProvider,
    string? fallbackModel = null)
{
    private readonly string? _fallbackModel =
        string.IsNullOrWhiteSpace(fallbackModel) ? null : fallbackModel.Trim();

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
            .AppendLine("Catalogo activo del negocio (precios y stock actuales):");

        foreach (var product in products)
        {
            context.Append("- ")
                .Append(product.Name)
                .Append(" | precio: ")
                .Append(product.Currency)
                .Append(' ')
                .Append(FormatCents(product.PriceCents))
                .Append(" | stock: ")
                .AppendLine(product.StockQuantity.ToString());
        }

        return context.ToString().TrimEnd();
    }

    private static string FormatCents(int cents) => $"{cents / 100}.{cents % 100:00}";
}
