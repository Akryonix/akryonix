namespace Akryonix.BotIa.Core.Commands;

/// <summary>Artículo publicable del catálogo leído de la base (datos autoritativos).</summary>
public sealed record CatalogEntry(string Name, string Currency, int PriceCents, string ItemType, int Stock);

/// <summary>Resumen de solo lectura para administradores del piloto.</summary>
public sealed record AdminSummary(
    int PendingOrders,
    long PendingTotalCents,
    string? PendingCurrency,
    int OrdersToday,
    int Drafts,
    IReadOnlyList<CatalogEntry> LowStock);
