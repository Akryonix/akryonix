using System.Text.Json;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Datos aceptados al crear o actualizar un producto.</summary>
public sealed record ProductWriteRequest(
    string? Sku,
    string Name,
    string? Description,
    int PriceCents,
    string Currency,
    int StockQuantity,
    JsonElement Attributes,
    bool IsActive,
    string? ItemType);
