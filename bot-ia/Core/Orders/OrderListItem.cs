namespace Akryonix.BotIa.Core.Orders;

/// <summary>Fila resumida de un pedido para listados.</summary>
public sealed record OrderListItem(
    long Number,
    OrderStatus Status,
    string? Currency,
    long TotalCents,
    int ItemCount,
    DateTimeOffset CreatedAt);
