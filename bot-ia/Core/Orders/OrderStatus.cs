namespace Akryonix.BotIa.Core.Orders;

/// <summary>Estado de un pedido. La verificación de pago es manual y posterior (<c>ACR-DEC-004</c>).</summary>
public enum OrderStatus
{
    /// <summary>Selección persistente del cliente; no reserva inventario.</summary>
    Draft,

    /// <summary>Pedido confirmado con inventario reservado, pendiente de verificación manual de pago.</summary>
    PendingPayment,

    /// <summary>Pedido cancelado antes del pago; el inventario reservado fue devuelto.</summary>
    Cancelled,
}
