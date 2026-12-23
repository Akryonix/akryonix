using System.Text.Json;
using System.Text.Json.Nodes;

namespace Akryonix.BotIa.Core.Catalog;

/// <summary>Producto del catálogo de un tenant.</summary>
public sealed class Product
{
    /// <summary>Límite de la columna <c>sku</c>.</summary>
    public const int MaxSkuLength = 80;

    /// <summary>Límite de la columna <c>name</c>.</summary>
    public const int MaxNameLength = 200;

    /// <summary>Límite de la columna <c>currency</c>.</summary>
    public const int MaxCurrencyLength = 10;

    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    public string? Sku { get; init; }

    public required string Name { get; init; }

    public string? Description { get; init; }

    public int PriceCents { get; init; }

    public required string Currency { get; init; }

    public int StockQuantity { get; init; }

    public required string ItemType { get; init; }

    public required string AttributesJson { get; init; }

    public bool IsActive { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Crea un producto validado antes de persistirlo.</summary>
    public static Product Create(
        Guid id,
        Guid tenantId,
        string? sku,
        string name,
        string? description,
        int priceCents,
        string currency,
        int stockQuantity,
        string attributesJson,
        bool isActive,
        string? itemType = null)
    {
        if (id == Guid.Empty)
        {
            throw new ProductValidationException("El id del producto es obligatorio.");
        }

        if (tenantId == Guid.Empty)
        {
            throw new ProductValidationException("El tenant es obligatorio.");
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ProductValidationException("El nombre del producto es obligatorio.");
        }

        var normalizedName = name.Trim();
        if (normalizedName.Length > MaxNameLength)
        {
            throw new ProductValidationException(
                $"El nombre del producto no puede superar {MaxNameLength} caracteres.");
        }

        if (priceCents < 0)
        {
            throw new ProductValidationException("El precio en centavos no puede ser negativo.");
        }

        if (stockQuantity < 0)
        {
            throw new ProductValidationException("El stock no puede ser negativo.");
        }

        if (string.IsNullOrWhiteSpace(currency))
        {
            throw new ProductValidationException("La moneda es obligatoria.");
        }

        var normalizedSku = string.IsNullOrWhiteSpace(sku) ? null : sku.Trim();
        if (normalizedSku?.Length > MaxSkuLength)
        {
            throw new ProductValidationException(
                $"El SKU no puede superar {MaxSkuLength} caracteres.");
        }

        var normalizedCurrency = currency.Trim().ToUpperInvariant();
        if (normalizedCurrency.Length > MaxCurrencyLength)
        {
            throw new ProductValidationException(
                $"La moneda no puede superar {MaxCurrencyLength} caracteres.");
        }

        var (normalizedItemType, normalizedAttributes) = NormalizeClassification(itemType, attributesJson);

        return new Product
        {
            Id = id,
            TenantId = tenantId,
            Sku = normalizedSku,
            Name = normalizedName,
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
            PriceCents = priceCents,
            Currency = normalizedCurrency,
            StockQuantity = normalizedItemType == ProductItemTypes.Service ? 0 : stockQuantity,
            ItemType = normalizedItemType,
            AttributesJson = normalizedAttributes,
            IsActive = isActive,
        };
    }

    private static (string ItemType, string AttributesJson) NormalizeClassification(
        string? explicitItemType,
        string json)
    {
        try
        {
            var attributes = JsonNode.Parse(json) as JsonObject;
            if (attributes is null)
            {
                throw new ProductValidationException("Los atributos deben ser un objeto JSON.");
            }

            string? legacyItemType = null;
            if (attributes.TryGetPropertyValue("item_type", out var legacyNode))
            {
                if (legacyNode is not JsonValue legacyValue ||
                    !legacyValue.TryGetValue<string>(out legacyItemType) ||
                    !ProductItemTypes.IsValid(legacyItemType))
                {
                    throw new ProductValidationException("El attributes.item_type no es válido.");
                }
            }

            if (explicitItemType is not null && !ProductItemTypes.IsValid(explicitItemType))
            {
                throw new ProductValidationException("El item_type no es válido.");
            }

            if (explicitItemType is not null && legacyItemType is not null &&
                !string.Equals(explicitItemType, legacyItemType, StringComparison.Ordinal))
            {
                throw new ProductValidationException("El item_type contradice attributes.item_type.");
            }

            var canonicalItemType = explicitItemType ?? legacyItemType ?? ProductItemTypes.Product;
            attributes["item_type"] = canonicalItemType;
            return (canonicalItemType, attributes.ToJsonString());
        }
        catch (JsonException exception)
        {
            throw new ProductValidationException($"Los atributos no son JSON válido: {exception.Message}");
        }
    }

}
