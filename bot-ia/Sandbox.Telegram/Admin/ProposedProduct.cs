using System.Text.Json;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Producto completo que se creará o actualizará por SKU.</summary>
public sealed record ProposedProduct(
    string Sku,
    string Name,
    string? Description,
    int PriceCents,
    string Currency,
    int StockQuantity,
    JsonElement Attributes,
    bool IsActive);
