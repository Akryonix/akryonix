using System.Text;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Prepara el contexto habilitado para el bot y solicita una respuesta al proveedor LLM.
/// </summary>
public sealed class BotReplyGenerator(
    IProductCatalogReader productCatalog,
    ILlmProvider llmProvider)
{
    /// <summary>Genera una respuesta sin persistir mensajes ni conversaciones.</summary>
    public async Task<LlmResponse> GenerateAsync(
        BotConfig bot,
        string userMessage,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bot);

        var systemPrompt = bot.SystemPrompt;
        if (bot.EnabledTools.Catalog)
        {
            var products = await productCatalog.GetActiveByTenantAsync(bot.TenantId, cancellationToken);
            systemPrompt = AppendCatalog(systemPrompt, products);
        }

        return await llmProvider.GenerateAsync(
            new LlmRequest(bot.LlmProvider, bot.LlmModel, systemPrompt, bot.Tone, userMessage),
            cancellationToken);
    }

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
