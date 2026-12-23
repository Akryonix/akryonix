using System.Text.Json;
using Akryonix.BotIa.Core.Catalog;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Producto expuesto por la API.</summary>
public sealed record ProductResponse(
    Guid Id,
    Guid TenantId,
    string? Sku,
    string Name,
    string? Description,
    int PriceCents,
    string Currency,
    int StockQuantity,
    string ItemType,
    JsonElement Attributes,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>Crea la respuesta desde el modelo de Core.</summary>
    public static ProductResponse From(Product product)
    {
        using var document = JsonDocument.Parse(product.AttributesJson);
        return new ProductResponse(
            product.Id,
            product.TenantId,
            product.Sku,
            product.Name,
            product.Description,
            product.PriceCents,
            product.Currency,
            product.StockQuantity,
            product.ItemType,
            document.RootElement.Clone(),
            product.IsActive,
            product.CreatedAt,
            product.UpdatedAt);
    }
}
