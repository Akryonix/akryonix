namespace Akryonix.BotIa.Core.Orders;

/// <summary>Línea de un pedido con la instantánea de nombre y precio del backend.</summary>
public sealed record OrderLineSnapshot(
    Guid ProductId,
    string Name,
    string ItemType,
    int UnitPriceCents,
    int Quantity)
{
    /// <summary>Total de la línea en centavos.</summary>
    public long LineTotalCents => (long)UnitPriceCents * Quantity;
}
