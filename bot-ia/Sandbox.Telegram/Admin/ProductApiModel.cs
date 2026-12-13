using System.Text.Json;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Producto leído desde la API.</summary>
public sealed record ProductApiModel(
    Guid Id,
    Guid TenantId,
    string? Sku,
    string Name,
    string? Description,
    int PriceCents,
    string Currency,
    int StockQuantity,
    JsonElement Attributes,
    bool IsActive);
