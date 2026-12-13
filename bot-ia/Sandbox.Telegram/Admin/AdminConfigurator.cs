using System.Text;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Infrastructure.BotConfigs;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Convierte instrucciones naturales en cambios estructurados y validados.</summary>
public sealed class AdminConfigurator(
    ConfigurationApiClient apiClient,
    ILlmProvider llmProvider)
{
    private const string SystemPrompt = """
        Convierte la solicitud del dueño en un plan JSON para configurar un bot de ventas.
        Responde solamente JSON, sin markdown, con esta forma exacta:
        {
          "bot": null o {
            "channel_id": "uuid o null",
            "name": "texto",
            "system_prompt": "texto",
            "tone": "texto",
            "llm_provider": "gemini",
            "llm_model": "gemini-3.5-flash-lite",
            "enabled_tools": {"catalog":true,"leads":true,"faq":true,"handoff":true},
            "business_hours": {},
            "is_active": true
          },
          "products": [{
            "sku": "texto estable y unico",
            "name": "texto",
            "description": "texto o null",
            "price_cents": 350,
            "currency": "USD",
            "stock_quantity": 10,
            "attributes": {},
            "is_active": true
          }]
        }
        Si cambia el bot, devuelve su configuracion COMPLETA combinando el estado actual con la solicitud.
        Si no cambia el bot, usa null. En products incluye solo productos que se deben crear o actualizar.
        Convierte precios a centavos enteros. No inventes cambios no solicitados.
        Mantén llm_provider en gemini. business_hours debe cumplir el formato indicado en el estado actual.
        """;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Obtiene el estado por API, pide el plan a Gemini y lo valida localmente.</summary>
    public async Task<ConfigurationChangePlan> ProposeAsync(
        string instruction,
        CancellationToken cancellationToken)
    {
        var bot = await apiClient.GetBotAsync(cancellationToken);
        var products = await apiClient.GetProductsAsync(cancellationToken);
        var currentState = JsonSerializer.Serialize(new { bot, products }, JsonOptions);
        var response = await llmProvider.GenerateAsync(
            new LlmRequest(
                "gemini",
                bot.LlmModel,
                SystemPrompt,
                "precise",
                $"Estado actual:\n{currentState}\n\nSolicitud del dueño:\n{instruction}"),
            cancellationToken);

        var plan = ParsePlan(response.Text);
        Validate(plan, bot);
        return plan;
    }

    /// <summary>Aplica el plan exclusivamente mediante la API.</summary>
    public Task ApplyAsync(ConfigurationChangePlan plan, CancellationToken cancellationToken) =>
        apiClient.ApplyAsync(plan, cancellationToken);

    /// <summary>Devuelve un resumen del estado actual consultado por API.</summary>
    public async Task<string> DescribeCurrentAsync(CancellationToken cancellationToken)
    {
        var bot = await apiClient.GetBotAsync(cancellationToken);
        var products = await apiClient.GetProductsAsync(cancellationToken);
        var text = new StringBuilder()
            .AppendLine($"Bot: {bot.Name}")
            .AppendLine($"Tono: {bot.Tone}")
            .AppendLine($"Modelo: {bot.LlmProvider}/{bot.LlmModel}")
            .AppendLine($"Activo: {(bot.IsActive ? "sí" : "no")}")
            .AppendLine($"Herramientas: {bot.EnabledTools.GetRawText()}")
            .AppendLine($"Horario: {bot.BusinessHours.GetRawText()}")
            .AppendLine("Productos:");

        foreach (var product in products)
        {
            text.Append("- ")
                .Append(product.Sku)
                .Append(" | ")
                .Append(product.Name)
                .Append(" | ")
                .Append(product.Currency)
                .Append(' ')
                .Append(product.PriceCents / 100)
                .Append('.')
                .Append((product.PriceCents % 100).ToString("00"))
                .Append(" | stock ")
                .AppendLine(product.StockQuantity.ToString());
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Resume un plan antes de pedir confirmación.</summary>
    public static string DescribePlan(ConfigurationChangePlan plan)
    {
        var text = new StringBuilder("Cambios propuestos:");
        if (plan.Bot is not null)
        {
            text.AppendLine()
                .Append("- Bot: ")
                .Append(plan.Bot.Name)
                .Append(", tono ")
                .Append(plan.Bot.Tone)
                .Append(", modelo ")
                .Append(plan.Bot.LlmModel);
        }

        foreach (var product in plan.Products)
        {
            text.AppendLine()
                .Append("- Producto ")
                .Append(product.Sku)
                .Append(": ")
                .Append(product.Name)
                .Append(", ")
                .Append(product.Currency)
                .Append(' ')
                .Append(product.PriceCents / 100)
                .Append('.')
                .Append((product.PriceCents % 100).ToString("00"))
                .Append(", stock ")
                .Append(product.StockQuantity);
        }

        return text.ToString();
    }

    private static ConfigurationChangePlan ParsePlan(string json)
    {
        var cleanJson = StripCodeFence(json);

        try
        {
            var plan = JsonSerializer.Deserialize<ConfigurationChangePlan>(cleanJson, JsonOptions)
                ?? throw new BotConfigValidationException("Gemini devolvió un plan vacío.");
            return plan.Products is null ? plan with { Products = [] } : plan;
        }
        catch (JsonException exception)
        {
            throw new BotConfigValidationException(
                $"Gemini no devolvió el JSON estructurado esperado: {exception.Message}");
        }
    }

    private static void Validate(ConfigurationChangePlan plan, BotApiModel currentBot)
    {
        if (plan.Bot is null && (plan.Products is null || plan.Products.Count == 0))
        {
            throw new BotConfigValidationException("La solicitud no produjo ningún cambio.");
        }

        if (plan.Bot is not null)
        {
            if (!string.Equals(plan.Bot.LlmProvider, "gemini", StringComparison.OrdinalIgnoreCase))
            {
                throw new BotConfigValidationException("El sandbox solo permite el proveedor Gemini.");
            }

            var tools = BotConfigJsonMapper.ParseEnabledTools(plan.Bot.EnabledTools.GetRawText());
            var hours = BotConfigJsonMapper.ParseBusinessHours(plan.Bot.BusinessHours.GetRawText());
            _ = BotConfig.Create(
                currentBot.Id,
                currentBot.TenantId,
                plan.Bot.ChannelId,
                plan.Bot.Name,
                plan.Bot.SystemPrompt,
                plan.Bot.Tone,
                plan.Bot.LlmProvider,
                plan.Bot.LlmModel,
                tools,
                hours,
                plan.Bot.IsActive);
        }

        foreach (var product in plan.Products ?? [])
        {
            _ = Product.Create(
                Guid.CreateVersion7(),
                currentBot.TenantId,
                product.Sku,
                product.Name,
                product.Description,
                product.PriceCents,
                product.Currency,
                product.StockQuantity,
                product.Attributes.GetRawText(),
                product.IsActive);
        }
    }

    private static string StripCodeFence(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstLineEnd = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);
        return firstLineEnd >= 0 && lastFence > firstLineEnd
            ? trimmed[(firstLineEnd + 1)..lastFence].Trim()
            : trimmed;
    }
}
