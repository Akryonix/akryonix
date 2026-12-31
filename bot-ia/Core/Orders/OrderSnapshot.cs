namespace Akryonix.BotIa.Core.Orders;

/// <summary>Lectura de un pedido (borrador o confirmado) calculada por el backend.</summary>
public sealed record OrderSnapshot(
    Guid Id,
    long Number,
    OrderStatus Status,
    string? Currency,
    IReadOnlyList<OrderLineSnapshot> Lines,
    DateTimeOffset CreatedAt)
{
    /// <summary>Total del pedido en centavos.</summary>
    public long TotalCents => Lines.Sum(line => line.LineTotalCents);
}
